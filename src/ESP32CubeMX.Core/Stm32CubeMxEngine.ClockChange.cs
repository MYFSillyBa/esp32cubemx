namespace ESP32CubeMX.Core;

public sealed partial class Stm32CubeMxEngine
{
    /// <summary>Execute one clock change against an isolated official baseline. Adopt the entire
    /// official IOC only after the requested input and unrelated device settings are verified.</summary>
    public async Task<Stm32ClockChange> ChangeClockAsync(Stm32OfficialProject project,Stm32OfficialAction action,
        Action<string>? progress=null,CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(action);
        Stm32ClockChange Error(string error,string log="")=>new(false,null,log,[error]);
        var candidate=Stm32OfficialProjectStore.Clone(project);
        var device=ResolveDevice(candidate);
        var rcc=device.Peripherals.FirstOrDefault(p=>p.Name.Equals("RCC",StringComparison.OrdinalIgnoreCase));
        if(rcc is null || !rcc.Instance.Equals("RCC",StringComparison.OrdinalIgnoreCase))
            return Error("No safely addressable RCC instance exists in this device.");
        string currentIoc=string.IsNullOrWhiteSpace(candidate.VerifiedIoc)?candidate.InitialIoc:candidate.VerifiedIoc;
        if(Stm32LpbamClockSnapshot.Read(currentIoc,device.Entry.ReferenceName).IsMultiConfiguration)
            return Error("This multi-configuration clock tree is read-only; an explicit per-application official writer is required.");
        var profile=_db.LoadProfile(rcc);
        if(action.Kind==Stm32OfficialActionKind.Mode && action.Target.Equals("RCC",StringComparison.OrdinalIgnoreCase))
        {
            if(string.IsNullOrWhiteSpace(action.Name))return Error("An exact official RCC mode must be selected; use the grouped system controls to disable a mode.");
            // Use the same official mode transaction and validated pin routing as the system panel.
            var mode=await ChangePeripheralModeAsync(project,rcc.Instance,action.Name,progress,cancellationToken).ConfigureAwait(false);
            return new(mode.Succeeded,mode.Project,mode.Log,mode.Errors);
        }
        if(action.Kind is not (Stm32OfficialActionKind.Clock or Stm32OfficialActionKind.IpParameter or Stm32OfficialActionKind.ClockResolve))
            return Error("Unsupported clock edit.");
        if(action.Kind!=Stm32OfficialActionKind.ClockResolve)
        {
            if(!Stm32ClockReadback.TryExpected(action,out var field,out var expected) ||
               !Stm32ClockReadback.IsDeclaredValue(profile.Parameters,field,expected))
                return Error("The requested value is not declared for this device's RCC field.");
            if(action.Kind==Stm32OfficialActionKind.Clock && !CanAddressPinToken(action.Target))
                return Error("The clock command has no safe official target.");
        }

        var protectedInstances=(candidate.ConfirmedPeripheralModes?.Keys??Enumerable.Empty<string>())
            .Where(name=>CanAddressPinToken(name)&&device.Peripherals.Any(p=>p.Instance==name))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string? queries=protectedInstances.Length==0?null:string.Join('\n',protectedInstances.Select(i=>"get mode active "+i));
        var protectedModes=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
        var log="";
        bool current=Stm32OfficialPeripheralEditing.IsVerified(candidate);
        string baseline;
        if(current && (candidate.Actions.Count==0||protectedInstances.Length==0))
        {
            baseline=candidate.VerifiedIoc;
            foreach(var name in protectedInstances)protectedModes[name]=candidate.ConfirmedPeripheralModes![name];
        }
        else
        {
            var before=await ValidateCoreAsync(candidate,queries,progress,cancellationToken).ConfigureAwait(false);
            log=before.Log;
            if(!before.Succeeded)return new(false,null,log,before.Errors);
            baseline=before.Ioc;
            foreach(var name in protectedInstances)
            {
                if(!TryActiveModeResponse(before.QueryLines,name,[],out var confirmed))
                    return Error($"CubeMX did not confirm the baseline mode state of {name}. No changes were applied.",log);
                protectedModes[name]=confirmed.ToArray();
            }
        }
        if(Stm32LpbamClockSnapshot.Read(baseline,device.Entry.ReferenceName).IsMultiConfiguration)
            return Error("This clock snapshot requires context-specific read-only handling.",log);
        // Pending legacy clock actions must really have applied before the log is rebased.
        var beforeFields=Stm32ClockReadback.Fields(baseline);
        if(Stm32ClockReadback.TryExpected(action,out var oscillatorField,out var oscillatorValue)&&
           !Stm32ClockReadback.IsDeclaredValue(Stm32ClockReadback.ActiveOscillatorDefinitions(profile.Parameters,oscillatorField,beforeFields),oscillatorField,oscillatorValue))
            return Error("数值不符合当前器件已经确认的振荡器模式参数范围，工程未修改。",log);
        var lockContext=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase){{"S_LPBAM_CONF",false}};
        if(Stm32OfficialTrustZone.ReadChoice(baseline) is {} choice)lockContext["S_SECURE"]=choice==Stm32TrustZoneProjectMode.WithTrustZone;
        var lockGraph=_db.LoadClock(device,lockContext);
        if(Stm32ClockReadback.TryExpected(action,out var targetField,out _)&&lockGraph.Nodes.Any(n=>Stm32ClockReadback.HasUnverifiedCompositeWrite(n,targetField)))
            return Error("该原厂复合分数字段的完整写入规则尚未确认，保留真实读回并只读展示。",log);
        if(Stm32ClockReadback.CheckActionLocks(lockGraph,action,beforeFields,profile.Parameters) is string lockError)return Error(lockError,log);
        var pending=new Dictionary<string,Stm32OfficialAction>(StringComparer.OrdinalIgnoreCase);
        foreach(var prior in candidate.Actions)
            if(Stm32ClockReadback.TryExpected(prior,out var key,out _))pending[key]=prior;
        Stm32ClockReadback.TryExpected(action,out var replacementField,out _);
        foreach(var (field,prior) in pending)
            if(!field.Equals(replacementField,StringComparison.OrdinalIgnoreCase) &&
                Stm32ClockReadback.Verify(prior,beforeFields) is string error)return Error(error,log);

        var auto=Stm32OfficialPeripheralEditing.ExistingAutoPins(candidate,baseline);
        candidate.InitialIoc=baseline;
        candidate.VerifiedIoc="";
        candidate.VerifiedFingerprint="";
        candidate.Actions.Clear();
        candidate.Actions.Add(action);
        // An enabled RTC's unique schema default may be intentionally omitted by
        // regular config save. Query its effective selector in the same official JVM
        // AFTER the isolated canonical reload; an absent or contradictory reply is not success.
        bool queryRtcDefault=Stm32ClockReadback.CanQueryOmittedRtcDefault(action,profile.Parameters)&&
            Stm32ClockReadback.RtcClockEnabled(beforeFields)&&device.Peripherals.Any(p=>p.Instance=="RTC");
        var resultQueries=queries;
        if(queryRtcDefault)
        {
            var extra=string.IsNullOrWhiteSpace(queries)?new List<string>():queries.Split('\n').ToList();
            if(!extra.Contains("get mode active RTC",StringComparer.OrdinalIgnoreCase))extra.Add("get mode active RTC");
            extra.Add("get ip parameters RCC RTCClockSelection");
            resultQueries=string.Join('\n',extra);
        }
        var result=await ValidateCoreAsync(candidate,resultQueries,progress,cancellationToken,reloadClock:true).ConfigureAwait(false);
        log+="\n"+result.Log;
        if(!result.Succeeded)return new(false,null,log,result.Errors);
        var afterFields=Stm32ClockReadback.Fields(result.Ioc);
        if(Stm32ClockReadback.VerifyLockedFields(lockGraph,beforeFields,afterFields,profile.Parameters) is string lockChange)return Error(lockChange,log);
        if(Stm32ClockReadback.Verify(action,afterFields) is string readbackError&&
           !(queryRtcDefault&&Stm32ClockReadback.AcceptOmittedRtcDefault(action,profile.Parameters,afterFields,result.QueryLines)&&
             TryActiveModeResponse(result.QueryLines,"RTC",[],out var finalRtcModes)&&finalRtcModes.Count>0))
            return Error(readbackError,log);
        foreach(var (name,expected) in protectedModes.ToArray())
        {
            if(!TryActiveModeResponse(result.QueryLines,name,[],out var confirmed) ||
                !expected.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(confirmed))
                return Error($"This clock change would alter an existing peripheral mode of {name}. No changes were applied.",log);
            protectedModes[name]=confirmed.ToArray();
        }
        // The requested clock may legitimately change dependent clock values, but never alter
        // physical/virtual pin ownership or an explicitly configured unrelated peripheral.
        var protectedProject=Stm32OfficialProjectStore.Clone(project);
        protectedProject.Actions.RemoveAll(a=>a.Kind is Stm32OfficialActionKind.Clock or Stm32OfficialActionKind.ClockResolve ||
            a.Kind==Stm32OfficialActionKind.IpParameter&&a.Target.Equals("RCC",StringComparison.OrdinalIgnoreCase));
        var conflicts=Stm32OfficialPeripheralEditing.CheckTransition(protectedProject,device,"__clock_only__",baseline,result.Ioc,auto);
        if(conflicts.Count!=0)return new(false,null,log,conflicts);
        var beforePins=Stm32IocDocument.ActivePins(baseline);
        var afterPins=Stm32IocDocument.ActivePins(result.Ioc);
        if(beforePins.Count!=afterPins.Count || beforePins.Any(p=>!afterPins.TryGetValue(p.Key,out var s)||
            !string.Equals(s,p.Value,StringComparison.OrdinalIgnoreCase)))
            return Error("The clock operation unexpectedly changed a pin assignment. No changes were applied.",log);

        candidate.AutomaticPeripheralPins=Stm32OfficialPeripheralEditing.TrackTransition(device,"__clock_only__",baseline,result.Ioc,auto);
        candidate.ConfirmedPeripheralModes=protectedModes;
        candidate.InitialIoc=result.Ioc;
        candidate.Actions.Clear();
        candidate.VerifiedIoc=result.Ioc;
        candidate.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(candidate);
        return new(true,candidate,log,[]);
    }
}
