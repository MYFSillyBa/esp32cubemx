using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public sealed partial class Stm32CubeMxEngine
{
    // CubeMX's mode names can contain spaces and indexed bus signals. Quotes are generated here,
    // never received from the caller; disallow control chars and the CLI command delimiters.
    private static readonly Regex SafeModeNameRegex=new(@"^[A-Za-z0-9_.\-+/():,\[\] ]{1,256}$",RegexOptions.Compiled|RegexOptions.CultureInvariant);
    public static bool CanAddressModeName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name==name.Trim() && SafeModeNameRegex.IsMatch(name);
    private static string RenderModeName(string name)
    {
        if(!CanAddressModeName(name))throw new InvalidOperationException($"Invalid mode name '{name}'.");
        return SafeIdentifierRegex.IsMatch(name)?name:Quote(name);
    }

    public Task<Stm32PeripheralModeChange> ChangePeripheralModeAsync(Stm32OfficialProject project,string instance,string? mode,
        Action<string>? progress=null,CancellationToken cancellationToken=default) =>
        ChangePeripheralModeCoreAsync(project,instance,null,mode,progress,cancellationToken);

    /// <summary>Set or disable one named official system mode group, without disabling unrelated groups.</summary>
    public Task<Stm32PeripheralModeChange> ChangePeripheralGroupAsync(Stm32OfficialProject project,string instance,string group,string? mode,
        Action<string>? progress=null,CancellationToken cancellationToken=default) =>
        ChangePeripheralModeCoreAsync(project,instance,group,mode,progress,cancellationToken);

    public Task<Stm32PeripheralModeChange> ResetPeripheralGroupOptionAsync(Stm32OfficialProject project,string instance,string group,string option,
        Action<string>? progress=null,CancellationToken cancellationToken=default) =>
        ChangePeripheralModeCoreAsync(project,instance,group,null,progress,cancellationToken,option);

    private async Task<Stm32PeripheralModeChange> ChangePeripheralModeCoreAsync(Stm32OfficialProject project,string instance,string? group,string? mode,
        Action<string>? progress,CancellationToken cancellationToken,string? resetOnlyMode=null)
    {
        ArgumentNullException.ThrowIfNull(project);
        Stm32PeripheralModeChange Error(string message,string log="")=>new(false,null,log,[message]);
        var candidate=Stm32OfficialProjectStore.Clone(project);
        var device=ResolveDevice(candidate);
        var ip=device.Peripherals.FirstOrDefault(p=>string.Equals(p.Instance,instance,StringComparison.OrdinalIgnoreCase));
        if(ip is null || !CanAddressPinToken(ip.Instance))return Error($"Peripheral '{instance}' is not present or safely addressable in the official device database.");
        instance=ip.Instance;
        var modes=Stm32OfficialPeripheralEditing.Modes(_db,ip);
        bool rcc=ip.Instance.Equals("RCC",StringComparison.OrdinalIgnoreCase);
        // Clock-tree oscillator shortcuts address the same real RCC group as the System Core
        // panel, never implicitly reset another oscillator/clock-output mode.
        if(rcc&&group is null&&!string.IsNullOrWhiteSpace(mode))
        {
            var matchingGroups=Stm32OfficialSystemModes.Groups(device,_db.LoadProfile(ip))
                .Where(g=>g.Options.Any(o=>o.Name.Equals(mode,StringComparison.OrdinalIgnoreCase))).ToArray();
            if(matchingGroups.Length!=1)return Error("The official RCC mode group could not be identified unambiguously.");
            group=matchingGroups[0].Name;
        }
        Stm32OfficialModeGroup? selectedGroup=null;
        var scopedModes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(group is not null)
        {
            selectedGroup=Stm32OfficialSystemModes.Groups(device,_db.LoadProfile(ip))
                .FirstOrDefault(g=>string.Equals(g.Name,group,StringComparison.OrdinalIgnoreCase));
            if(selectedGroup is null)return Error("The requested system mode group is not available for this MCU.");
            scopedModes.UnionWith(selectedGroup.Options.Select(o=>o.Name));
            if(resetOnlyMode is not null)
            {
                if(selectedGroup.Exclusive||!scopedModes.Contains(resetOnlyMode))
                    return Error("The requested independent mode switch cannot be reset.");
                scopedModes.IntersectWith([resetOnlyMode]);
            }
            if(string.IsNullOrEmpty(mode)&&!selectedGroup.AllowDisable)
                return Error("This official group requires an active selection and cannot be disabled.");
        }
        if(!string.IsNullOrEmpty(mode))
        {
            mode=modes.FirstOrDefault(m=>string.Equals(m,mode,StringComparison.OrdinalIgnoreCase));
            if(mode is null||(selectedGroup is not null&&!scopedModes.Contains(mode)))
                return Error("The requested mode is not present in the selected official mode group.");
        }
        var protectedInstances=(candidate.ConfirmedPeripheralModes?.Keys??Enumerable.Empty<string>())
            .Where(name=>!string.Equals(name,instance,StringComparison.OrdinalIgnoreCase) &&
                CanAddressPinToken(name)&&device.Peripherals.Any(p=>p.Instance==name))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string Query(IEnumerable<string> targets)=>string.Join('\n',targets.Select(t=>"get mode active "+t));
        var queries=Query(protectedInstances.Prepend(instance));
        var otherActive=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
        var log="";
        string baseline;
        IReadOnlyList<string>? activeBefore=null;
        // An unchanged, already-validated snapshot can reuse its last actual active-mode
        // report. This avoids a redundant cold CubeMX start on ordinary/targeted disable;
        // the subsequent command still produces a new official IOC and active-mode query.
        var knownModes=candidate.ConfirmedPeripheralModes?.FirstOrDefault(k=>k.Key.Equals(instance,StringComparison.OrdinalIgnoreCase)).Value;
        bool needsBefore=string.IsNullOrEmpty(mode)||selectedGroup is not null;
        bool confirmedBaseline=Stm32OfficialPeripheralEditing.IsVerified(candidate)&&candidate.Actions.Count==0;
        // If the current IOC is already verified but a group has no cached official report,
        // ask for its active state BEFORE the write in the very same isolated script.
        // The second query after the write/reload is independently parsed and compared.
        bool queryGroupBeforeWrite=confirmedBaseline&&selectedGroup is not null&&
            !string.IsNullOrEmpty(mode)&&knownModes is null;
        if(confirmedBaseline&&(!needsBefore||knownModes is not null||queryGroupBeforeWrite))
        {
            baseline=candidate.VerifiedIoc;
            activeBefore=knownModes;
            foreach(var name in protectedInstances)otherActive[name]=candidate.ConfirmedPeripheralModes![name];
        }
        else
        {
            var prior=await ValidateCoreAsync(candidate,queries,progress,cancellationToken).ConfigureAwait(false);
            log=prior.Log;
            if(!prior.Succeeded)return new(false,null,log,prior.Errors);
            baseline=prior.Ioc;
            if(needsBefore && !TryActiveModeResponse(prior.QueryLines,instance,modes,out activeBefore))
                return Error("CubeMX did not return a verifiable active-mode response. No changes were applied.",log);
            foreach(var name in protectedInstances)
            {
                if(!TryActiveModeResponse(prior.QueryLines,name,[],out var confirmed))
                    return Error($"CubeMX did not confirm the original mode state of {name}. No changes were applied.",log);
                otherActive[name]=confirmed.ToArray();
            }
        }
        var originalOutside=selectedGroup is null?new HashSet<string>(StringComparer.OrdinalIgnoreCase):
            (activeBefore??[]).Where(a=>!scopedModes.Contains(a)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool GroupOutsideUnchanged(IEnumerable<string> after)=>selectedGroup is null||
            originalOutside.SetEquals(after.Where(a=>!scopedModes.Contains(a)));

        var auto=Stm32OfficialPeripheralEditing.ExistingAutoPins(candidate,baseline);
        candidate.InitialIoc=baseline;
        candidate.Actions.Clear();
        candidate.VerifiedIoc="";
        candidate.VerifiedFingerprint="";
        candidate.ConfirmedPeripheralModes=new(StringComparer.OrdinalIgnoreCase);
        Stm32OfficialRun result;
        IReadOnlyList<string> activeAfter;
        if(string.IsNullOrEmpty(mode))
        {
            IReadOnlyList<string> remaining=(activeBefore??[]).Where(a=>selectedGroup is null||scopedModes.Contains(a)).ToArray();
            if(remaining.Count>64)return Error("Too many active modes for a safe automatic disable.",log);
            do
            {
                candidate.Actions.Clear();
                if(remaining.Count>0)
                {
                    var active=remaining[^1];
                    if(!modes.Contains(active,StringComparer.OrdinalIgnoreCase))
                        return Error($"The active mode '{active}' cannot be safely reset.",log);
                    candidate.Actions.Add(new(Stm32OfficialActionKind.ModeReset,instance,active));
                }
                result=await ValidateCoreAsync(candidate,queries,progress,cancellationToken,reloadClock:rcc).ConfigureAwait(false);
                log+="\n"+result.Log;
                if(!result.Succeeded)return new(false,null,log,result.Errors);
                if(!TryActiveModeResponse(result.QueryLines,instance,modes,out activeAfter)||!GroupOutsideUnchanged(activeAfter))
                    return Error("CubeMX did not confirm the requested group without affecting other groups. No changes were applied.",log);
                var afterScoped=activeAfter.Where(a=>selectedGroup is null||scopedModes.Contains(a)).ToArray();
                if(remaining.Count>0 && (afterScoped.Length>=remaining.Count ||
                    !afterScoped.All(a=>remaining.Contains(a,StringComparer.OrdinalIgnoreCase))))
                    return Error($"CubeMX failed to safely reduce the active modes of {instance}. No changes were applied.",log);
                if(remaining.Count==0 && afterScoped.Length>0)
                    return Error($"CubeMX reports new active modes of {instance}. No changes were applied.",log);
                remaining=afterScoped;
                candidate.InitialIoc=result.Ioc;
            }while(remaining.Count>0);
        }
        else
        {
            candidate.Actions.Add(new(Stm32OfficialActionKind.Mode,instance,mode));
            result=await ValidateCoreAsync(candidate,queries,progress,cancellationToken,reloadClock:rcc,
                preQuery:queryGroupBeforeWrite?"get mode active "+instance:null).ConfigureAwait(false);
            log+="\n"+result.Log;
            if(!result.Succeeded)return new(false,null,log,result.Errors);
            if(queryGroupBeforeWrite)
            {
                if(!TryBeforeAfterModeResponse(result.QueryLines,instance,modes,out var beforeModes,out activeAfter))
                    return Error("CubeMX did not return two independently verifiable mode reports. No changes were applied.",log);
                originalOutside.Clear();
                originalOutside.UnionWith(beforeModes.Where(a=>!scopedModes.Contains(a)));
            }
            else if(!TryActiveModeResponse(result.QueryLines,instance,modes,out activeAfter))
                return Error("CubeMX did not return a verifiable resulting active-mode response.",log);
            if(!activeAfter.Contains(mode,StringComparer.OrdinalIgnoreCase) ||
                !GroupOutsideUnchanged(activeAfter) ||
                (selectedGroup?.Exclusive==true&&activeAfter.Count(a=>scopedModes.Contains(a))!=1))
                return Error($"CubeMX did not confirm the requested mode ({instance}: {mode}) without changing unrelated groups. No changes were applied.",log);
        }
        foreach(var (name, expected) in otherActive)
        {
            if(!TryActiveModeResponse(result.QueryLines,name,[],out var confirmed) ||
                !expected.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(confirmed))
                return Error($"The requested mode change would alter an existing mode of {name}. No changes were applied.",log);
            candidate.ConfirmedPeripheralModes[name]=confirmed.ToArray();
        }
        if(rcc)
        {
            var context=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase){{"S_LPBAM_CONF",false}};
            if(Stm32OfficialTrustZone.ReadChoice(baseline) is {} choice)context["S_SECURE"]=choice==Stm32TrustZoneProjectMode.WithTrustZone;
            var graph=_db.LoadClock(device,context);
            if(Stm32ClockReadback.VerifyLockedFields(graph,Stm32ClockReadback.Fields(baseline),Stm32ClockReadback.Fields(result.Ioc),_db.LoadProfile(ip).Parameters) is string lockChange)
                return Error(lockChange,log);
        }
        var conflicts=Stm32OfficialPeripheralEditing.CheckTransition(project,device,instance,baseline,result.Ioc,auto);
        if(conflicts.Count!=0)return new(false,null,log,conflicts);
        candidate.AutomaticPeripheralPins=Stm32OfficialPeripheralEditing.TrackTransition(device,instance,baseline,result.Ioc,auto);
        candidate.InitialIoc=result.Ioc;
        candidate.Actions.Clear();
        candidate.VerifiedIoc=result.Ioc;
        candidate.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(candidate);
        candidate.ConfirmedPeripheralModes[instance]=activeAfter.ToArray();
        return new(true,candidate,log,[]);
    }

    private static bool TryBeforeAfterModeResponse(IReadOnlyList<string>? lines,string instance,IReadOnlyList<string> offered,
        out IReadOnlyList<string> before,out IReadOnlyList<string> after)
    {
        before=[];after=[];
        if(lines is null)return false;
        string command="get mode active "+instance;
        var indices=lines.Select((line,index)=>(line,index)).Where(x=>x.line.Trim().Equals(command,StringComparison.OrdinalIgnoreCase))
            .Select(x=>x.index).ToArray();
        if(indices.Length!=2)return false;
        return TryActiveModeResponse(lines.Skip(indices[0]).Take(indices[1]-indices[0]).ToArray(),instance,offered,out before)&&
               TryActiveModeResponse(lines.Skip(indices[1]).ToArray(),instance,offered,out after);
    }

    // Mode response is parsed separately from general CLI status/log messages; an empty list is
    // only accepted if CubeMX actually produced an active-mode response for the requested instance.
    private static bool TryActiveModeResponse(IReadOnlyList<string>? lines,string instance,IReadOnlyList<string> offered,out IReadOnlyList<string> modes)
    {
        modes=[];
        if(lines is null)return false;
        string command="get mode active "+instance;
        var read=new List<string>();
        bool started=false;
        foreach(var raw in lines)
        {
            var line=raw.Trim();
            if(!started)
            {
                if(string.Equals(line,command,StringComparison.OrdinalIgnoreCase))started=true;
                continue;
            }
            if(string.Equals(line,"OK",StringComparison.OrdinalIgnoreCase))
            { modes=read.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();return true; }
            if(line.StartsWith("KO",StringComparison.OrdinalIgnoreCase) ||
               line.StartsWith("get ",StringComparison.OrdinalIgnoreCase) ||
               line.StartsWith("config ",StringComparison.OrdinalIgnoreCase) || line.StartsWith("set ",StringComparison.OrdinalIgnoreCase) ||
               line.StartsWith("reset ",StringComparison.OrdinalIgnoreCase) || line.Equals("exit",StringComparison.OrdinalIgnoreCase))return false;
            if(!line.StartsWith("Mode: active",StringComparison.OrdinalIgnoreCase))continue;
            var parts=line.Split('|',StringSplitOptions.TrimEntries);
            if(parts.Length<4 || !parts[0].Equals("Mode: active",StringComparison.OrdinalIgnoreCase) ||
               !parts[1].Equals(instance,StringComparison.OrdinalIgnoreCase) ||
               !CanAddressModeName(parts[2]))return false;
            // An unlisted (context-dependent) active mode may be shown, but the reset path
            // will explicitly reject it rather than guessing how to disable it.
            read.Add(parts[2]);
        }
        return false;
    }
}
