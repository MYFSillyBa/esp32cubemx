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

    public async Task<Stm32PeripheralModeChange> ChangePeripheralModeAsync(Stm32OfficialProject project,string instance,string? mode,
        Action<string>? progress=null,CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(project);
        Stm32PeripheralModeChange Error(string message,string log="")=>new(false,null,log,[message]);
        var candidate=Stm32OfficialProjectStore.Clone(project);
        var device=ResolveDevice(candidate);
        var ip=device.Peripherals.FirstOrDefault(p=>string.Equals(p.Instance,instance,StringComparison.OrdinalIgnoreCase));
        if(ip is null || !CanAddressPinToken(ip.Instance))return Error($"Peripheral '{instance}' is not present or safely addressable in the official device database.");
        instance=ip.Instance;
        var modes=Stm32OfficialPeripheralEditing.Modes(_db,ip);
        if(!string.IsNullOrEmpty(mode))
        {
            mode=modes.FirstOrDefault(m=>string.Equals(m,mode,StringComparison.OrdinalIgnoreCase));
            if(mode is null)return Error("The requested mode is not present in the official mode tree.");
        }
        // Previously confirmed instances may include internal/virtual modes with no physical pins.
        // Read them back along with the changed instance to guard against losing their state.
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
        if(Stm32OfficialPeripheralEditing.IsVerified(candidate) && candidate.Actions.Count==0 && !string.IsNullOrEmpty(mode))
        {
            baseline=candidate.VerifiedIoc;
            foreach(var name in protectedInstances)otherActive[name]=candidate.ConfirmedPeripheralModes![name];
        }
        else
        {
            // Include pending edits in the first official result; do not discard them on failed mode change.
            var prior=await ValidateCoreAsync(candidate,queries,progress,cancellationToken).ConfigureAwait(false);
            log=prior.Log;
            if(!prior.Succeeded)return new(false,null,log,prior.Errors);
            baseline=prior.Ioc;
            if(string.IsNullOrEmpty(mode) && !TryActiveModeResponse(prior.QueryLines,instance,modes,out activeBefore))
                return Error("CubeMX did not return a verifiable active-mode response. No changes were applied.",log);
            foreach(var name in protectedInstances)
            {
                if(!TryActiveModeResponse(prior.QueryLines,name,[],out var confirmed))
                    return Error($"CubeMX did not confirm the original mode state of {name}. No changes were applied.",log);
                otherActive[name]=confirmed.ToArray();
            }
        }

        var auto=Stm32OfficialPeripheralEditing.ExistingAutoPins(candidate,baseline);
        // Rebase the verified baseline on an isolated IOC. This prevents the GUI projecting old
        // pin actions on top of the new official auto-routing result and avoids replaying stale edits.
        candidate.InitialIoc=baseline;
        candidate.Actions.Clear();
        candidate.VerifiedIoc="";
        candidate.VerifiedFingerprint="";
        candidate.ConfirmedPeripheralModes=new(StringComparer.OrdinalIgnoreCase);
        Stm32OfficialRun result;
        IReadOnlyList<string> activeAfter;
        if(string.IsNullOrEmpty(mode))
        {
            var remaining=activeBefore??[];
            if(remaining.Count>64)return Error("Too many active modes for a safe automatic disable.",log);
            // A reset may turn off a dependent mode as well. Reset a currently active mode
            // from the end of the official list, re-read, and never replay already-removed modes.
            // Each nonempty iteration must strictly shrink the same target's active-mode set.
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
                result=await ValidateCoreAsync(candidate,queries,progress,cancellationToken).ConfigureAwait(false);
                log+="\n"+result.Log;
                if(!result.Succeeded)return new(false,null,log,result.Errors);
                if(!TryActiveModeResponse(result.QueryLines,instance,modes,out activeAfter))
                    return Error("CubeMX did not return a verifiable active-mode response. No changes were applied.",log);
                if(remaining.Count>0 && (activeAfter.Count>=remaining.Count ||
                    !activeAfter.All(a=>remaining.Contains(a,StringComparer.OrdinalIgnoreCase))))
                    return Error($"CubeMX failed to safely reduce the active modes of {instance}. No changes were applied.",log);
                if(remaining.Count==0 && activeAfter.Count>0)
                    return Error($"CubeMX reports new active modes of {instance}. No changes were applied.",log);
                remaining=activeAfter;
                candidate.InitialIoc=result.Ioc;
            }while(remaining.Count>0);
        }
        else
        {
            candidate.Actions.Add(new(Stm32OfficialActionKind.Mode,instance,mode));
            result=await ValidateCoreAsync(candidate,queries,progress,cancellationToken).ConfigureAwait(false);
            log+="\n"+result.Log;
            if(!result.Succeeded)return new(false,null,log,result.Errors);
            if(!TryActiveModeResponse(result.QueryLines,instance,modes,out activeAfter) ||
                !activeAfter.Contains(mode,StringComparer.OrdinalIgnoreCase))
                return Error($"CubeMX did not confirm the requested peripheral mode change ({instance}: {mode}). No changes were applied.",log);
        }

        foreach(var (name, expected) in otherActive)
        {
            if(!TryActiveModeResponse(result.QueryLines,name,[],out var confirmed) ||
                !expected.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(confirmed))
                return Error($"The requested mode change would alter an existing mode of {name}. No changes were applied.",log);
            candidate.ConfirmedPeripheralModes[name]=confirmed.ToArray();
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
