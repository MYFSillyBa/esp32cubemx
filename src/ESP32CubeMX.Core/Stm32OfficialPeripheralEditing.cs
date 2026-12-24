namespace ESP32CubeMX.Core;

/// <summary>Tracks only pin assignments made by an accepted peripheral-mode transaction.
/// Imported pin assignments and explicit pin/GPIO edits are never treated as disposable.</summary>
public sealed record Stm32PeripheralAutoPin(string Instance, string Pin, string Signal);
public sealed record Stm32PeripheralModeChange(bool Succeeded, Stm32OfficialProject? Project, string Log, IReadOnlyList<string> Errors);

public static class Stm32OfficialPeripheralEditing
{
    private static readonly StringComparer Eq = StringComparer.OrdinalIgnoreCase;

    public static IReadOnlyList<string> Modes(Stm32OfficialDatabase db, Stm32OfficialIp ip)
    {
        var profile = db.LoadProfile(ip);
        // RefMode also contains inheritance/templates; the official Mode tree expresses UI choices.
        return (profile.SelectableModes ?? profile.Modes.Where(m=>!m.Abstract).Select(m=>m.Name).ToArray())
            .Where(Stm32ActionRules.CanAddressModeName)
            .Distinct(Eq).ToArray();
    }

    public static IReadOnlyList<string> ActiveModes(Stm32OfficialProject project,string instance)=>
        ActiveModeMap(project,[instance]).GetValueOrDefault(instance)??[];

    public static IReadOnlyDictionary<string,IReadOnlyList<string>> ActiveModeMap(Stm32OfficialProject project,IEnumerable<string> instances)
    {
        var snapshot=string.IsNullOrEmpty(project.VerifiedIoc)?project.InitialIoc:project.VerifiedIoc;
        var values=Stm32IocDocument.Parse(snapshot);
        var pins=Stm32IocDocument.ActivePins(snapshot);
        var result=new Dictionary<string,IReadOnlyList<string>>(Eq);
        // A shared pad such as ADCx_INn may have a name independent of its actual owner.
        // Parse each active shared group once rather than rescanning the IOC per instance.
        var sharedNames=values.Keys.Where(k=>k.StartsWith("SH.",StringComparison.Ordinal)).Select(k=>k[..k.LastIndexOf('.')]).ToHashSet(Eq);
        var shared=pins.Values.Distinct(Eq).Where(s=>sharedNames.Contains("SH."+s)).ToDictionary(s=>s,s=>SharedEntries(s,values),Eq);
        IReadOnlyList<(string Signal,string? Mode)> Entries(string signal)=>shared.GetValueOrDefault(signal)??[];
        bool current=IsVerified(project) && project.Actions.Count==0;
        foreach(var instance in instances.Distinct(Eq))
        {
            // The confirmed query handles compound/pinless modes. Otherwise use only the actual
            // last official IOC, not queued/potentially unapplied actions.
            if(current && project.ConfirmedPeripheralModes?.TryGetValue(instance,out var known)==true)
            { result[instance]=known;continue; }
            result[instance]=pins.Where(p=>OwnedSignal(instance,p.Key,p.Value)||Entries(p.Value).Any(e=>OwnedSignal(instance,p.Key,e.Signal)))
                .SelectMany(p=>new[]{Stm32IocDocument.GetValue(values,p.Key+".Mode")}
                    .Concat(Entries(p.Value).Where(e=>OwnedSignal(instance,p.Key,e.Signal)).Select(e=>e.Mode)))
                .Where(m=>!string.IsNullOrWhiteSpace(m)).Select(m=>m!).Distinct(Eq).ToArray();
        }
        return result;
    }

    internal static bool IsVerified(Stm32OfficialProject project)=>
        !string.IsNullOrEmpty(project.VerifiedIoc) &&
        project.VerifiedFingerprint==Stm32OfficialProjectStore.Fingerprint(project);

    private static bool OwnedSignal(string instance,string pin,string signal) =>
        signal.StartsWith(instance+"_",StringComparison.OrdinalIgnoreCase) ||
        signal.StartsWith("S_"+instance+"_",StringComparison.OrdinalIgnoreCase) ||
        (pin.StartsWith("VP_"+instance+"_",StringComparison.OrdinalIgnoreCase) ||
         pin.Equals("VP_"+instance,StringComparison.OrdinalIgnoreCase));

    private static bool KnownSignal(Stm32OfficialPin pad,string signal,IReadOnlyDictionary<string,string> values)
    {
        var choices=Stm32OfficialPinEditing.Choices(pad);
        if(choices.Any(c=>Eq.Equals(c.Value,signal)))return true;
        // Timer/other shared signals are saved under an official SH.* group; only the actual
        // concrete signals in that saved group establish that the official pin is supported.
        var concrete=SharedEntries(signal,values);
        return concrete.Count>0 && concrete.All(s=>choices.Any(c=>Eq.Equals(c.Value,s.Signal)));
    }

    private static IReadOnlyList<(string Signal,string? Mode)> SharedEntries(string signal,IReadOnlyDictionary<string,string> values)
    {
        // Real IOC format: SH.S_TIM2_CH1_ETR.0=TIM2_CH1,PWM Generation1 CH1.
        // The second column is the mode name, not a second pin function. Ignore stale indices
        // above ConfNb exactly as the main Mcu.Pin[N] reader ignores stale pin entries.
        var prefix="SH."+signal+".";
        bool counted=int.TryParse(Stm32IocDocument.GetValue(values,prefix+"ConfNb"),out int count)&&count>=0;
        var entries = new List<(string Signal,string? Mode)>();
        foreach(var kv in values)
        {
            if(!kv.Key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) ||
              !int.TryParse(kv.Key.AsSpan(prefix.Length),out var i)||i<0||(counted&&i>=count))continue;
            var parts=kv.Value.Split(',',2,StringSplitOptions.TrimEntries);
            if(parts[0].Length>0)entries.Add((parts[0],parts.Length>1?parts[1]:null));
        }
        return entries;
    }

    internal static Dictionary<string,Stm32PeripheralAutoPin> ExistingAutoPins(Stm32OfficialProject project, string baseline)
    {
        var owned = new Dictionary<string,Stm32PeripheralAutoPin>(Eq);
        var map=Stm32OfficialPinEditing.Assignments(new Stm32OfficialProject { InitialIoc=baseline });
        foreach (var item in project.AutomaticPeripheralPins ?? [])
        {
            if (map.TryGetValue(item.Pin,out var sig) && Eq.Equals(sig,item.Signal))
                owned[item.Pin]=item;
        }
        // Actions are all edits performed after the preceding successful transaction was rebased.
        foreach(var action in project.Actions)
        {
            if(action.Kind==Stm32OfficialActionKind.ClearPinout)owned.Clear();
            else if(action.Kind is Stm32OfficialActionKind.Pin or Stm32OfficialActionKind.GpioParameter)
                owned.Remove(action.Target);
        }
        foreach(var pin in project.PinEditLocks??[])owned.Remove(pin);
        return owned;
    }

    internal static IReadOnlyList<string> CheckTransition(Stm32OfficialProject project,Stm32OfficialDevice device,
        string instance,string before,string after,IReadOnlyDictionary<string,Stm32PeripheralAutoPin> auto) =>
        CheckTransitions(project,device,new HashSet<string>(Eq){instance},before,after,auto,false);

    internal static IReadOnlyList<string> CheckBatchTransition(Stm32OfficialProject project,Stm32OfficialDevice device,
        IReadOnlySet<string> instances,string before,string after,IReadOnlyDictionary<string,Stm32PeripheralAutoPin> auto) =>
        CheckTransitions(project,device,instances,before,after,auto,true);

    private static IReadOnlyList<string> CheckTransitions(Stm32OfficialProject project,Stm32OfficialDevice device,
        IReadOnlySet<string> instances,string before,string after,IReadOnlyDictionary<string,Stm32PeripheralAutoPin> auto,bool batch)
    {
        var previous=Stm32OfficialPinEditing.Assignments(new Stm32OfficialProject{InitialIoc=before});
        var next=Stm32OfficialPinEditing.Assignments(new Stm32OfficialProject{InitialIoc=after});
        var priorValues=Stm32IocDocument.Parse(before);
        var nextValues=Stm32IocDocument.Parse(after);
        // Do not collapse ambiguous name/position aliases. The exact official pad name is the key.
        var pads=device.Pins.Where(p=>p.IsIo&&!p.IsVirtual).ToLookup(p=>p.Name,Eq);
        var errors=new List<string>();
        foreach(var pin in previous)
        {
            var changed=!next.TryGetValue(pin.Key,out var now)||!Eq.Equals(now,pin.Value);
            if(!changed)
            {
                var oldShared=SharedEntries(pin.Value,priorValues).Select(x=>x.Signal).ToHashSet(Eq);
                changed=!oldShared.SetEquals(SharedEntries(pin.Value,nextValues).Select(x=>x.Signal));
            }
            if(!pads.Contains(pin.Key))
            {
                // Existing virtual pins also carry real mode/clock/application state. The target
                // instance can change its own virtual mode, but never remove another IP's.
                if(changed && pin.Key.StartsWith("VP_",StringComparison.OrdinalIgnoreCase) &&
                    !instances.Any(instance=>OwnedSignal(instance,pin.Key,pin.Value)))
                    errors.Add($"Existing virtual pin {pin.Key} ({pin.Value}) would change.");
                continue;
            }
            bool disposable=auto.TryGetValue(pin.Key,out var route)&&instances.Any(instance=>Eq.Equals(route.Instance,instance))&&
                !Stm32OfficialPinEditing.Locked(project,pin.Key) && Stm32OfficialPinAliases.Addressable(device,pin.Key,pin.Value);
            // An explicitly saved lock/label on a formerly auto-routed pad makes it user-owned.
            if(batch&&disposable&&
               (!string.IsNullOrWhiteSpace(Stm32IocDocument.GetValue(priorValues,pin.Key+".GPIO_Label")) ||
                string.Equals(Stm32IocDocument.GetValue(priorValues,pin.Key+".Locked"),"true",StringComparison.OrdinalIgnoreCase)))
                disposable=false;
            if(changed&&!disposable)
            {
                errors.Add($"Previously configured or protected pin {pin.Key} ({pin.Value}) would change to {now??"unassigned"}.");
                continue;
            }
            // Preserve explicit user GPIO properties and labels even on pins with unchanged signals.
            if(changed)continue;
            string prefix=pin.Key+".";
            foreach(var kv in priorValues.Where(kv=>kv.Key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)))
            {
                var property=kv.Key[prefix.Length..];
                if(!property.StartsWith("GPIO_",StringComparison.OrdinalIgnoreCase) &&
                    !property.Equals("PinState",StringComparison.OrdinalIgnoreCase) &&
                    !property.Equals("Locked",StringComparison.OrdinalIgnoreCase))continue;
                if(!string.Equals(Stm32IocDocument.GetValue(nextValues,kv.Key),kv.Value,StringComparison.Ordinal))
                    errors.Add($"Existing pin attribute {kv.Key} would change.");
            }
        }

        foreach(var pin in next)
        {
            if(!pads.Contains(pin.Key) || previous.TryGetValue(pin.Key,out var old)&&Eq.Equals(old,pin.Value))continue;
            var exact=pads[pin.Key].ToArray();
            if(exact.Length!=1 || !Stm32OfficialPinAliases.Addressable(device,pin.Key,pin.Value) ||
               !KnownSignal(exact[0],pin.Value,nextValues))
                errors.Add($"Official mode would assign an unknown or read-only pad {pin.Key} ({pin.Value}).");
            if(batch&&instances.Count(instance=>OwnedSignal(instance,pin.Key,pin.Value)||SharedEntries(pin.Value,nextValues).Any(e=>OwnedSignal(instance,pin.Key,e.Signal)))!=1)
                errors.Add($"The batch would assign {pin.Key} ({pin.Value}) outside an unambiguous selected peripheral.");
            if(Stm32OfficialPinEditing.Locked(project,pin.Key))
                errors.Add($"Official mode would change locked pin {pin.Key}.");
        }
        // An explicit non-target field in pending edits was just validated into the baseline.
        // Do not commit a mode operation which silently discards that already-validated input.
        foreach(var action in project.Actions)
        {
            string? key=null;
            if(action.Kind==Stm32OfficialActionKind.IpParameter && !instances.Any(instance=>Eq.Equals(action.Target,instance)))
                key=action.Target+"."+action.Name;
            else if(action.Kind==Stm32OfficialActionKind.Clock && action.Name.Length!=0 && action.Extra.Length!=0)
                key="RCC."+action.Name;
            if(key is not null && Stm32IocDocument.GetValue(priorValues,key) is { } value &&
                !string.Equals(value,Stm32IocDocument.GetValue(nextValues,key),StringComparison.Ordinal))
                errors.Add($"Existing explicit setting {key} would change.");
        }
        if(batch)
        {
            // System pseudo-IP such as MEMORYMAP has no public mode-active query; its effective
            // IP presence, virtual pin and saved settings still must survive the batch.
            var afterInstances=ActiveInstances(nextValues).ToHashSet(Eq);
            foreach(var old in ActiveInstances(priorValues).Where(ip=>!instances.Any(t=>Eq.Equals(t,ip))))
                if(!afterInstances.Contains(old))errors.Add($"Existing non-target peripheral {old} would be removed.");
            // Preserve serialized non-target configuration after earlier transaction log rebases.
            foreach(var ip in ActiveInstances(priorValues).Where(ip=>!instances.Any(t=>Eq.Equals(t,ip))))
            {
                var declared=Stm32IocDocument.GetValue(priorValues,ip+".IPParameters");
                if(string.IsNullOrWhiteSpace(declared))continue;
                foreach(var name in declared.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
                {
                    if(Eq.Equals(ip,"RCC")&&(name.EndsWith("Freq_Value",StringComparison.OrdinalIgnoreCase) ||
                        name.EndsWith("Enable",StringComparison.OrdinalIgnoreCase) || name.StartsWith("Enable",StringComparison.OrdinalIgnoreCase)))continue;
                    var key=ip+"."+name;
                    if(Stm32IocDocument.GetValue(priorValues,key) is { } value &&
                        !string.Equals(value,Stm32IocDocument.GetValue(nextValues,key),StringComparison.Ordinal))
                        errors.Add($"Existing non-target setting {key} would change.");
                }
            }
        }
        return errors.Distinct().ToArray();
    }

    internal static IReadOnlyList<string> ActiveInstances(IReadOnlyDictionary<string,string> values)
    {
        var active=new HashSet<string>(Eq);
        bool counted=int.TryParse(Stm32IocDocument.GetValue(values,"Mcu.IPNb"),out var count)&&count>=0;
        const string prefix="Mcu.IP";
        foreach(var kv in values)
            if(kv.Key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) &&
               int.TryParse(kv.Key.AsSpan(prefix.Length),out var i)&&i>=0&&(!counted||i<count) &&
               !string.IsNullOrWhiteSpace(kv.Value))
                active.Add(kv.Value.Trim());
        return active.ToArray();
    }

    internal static List<Stm32PeripheralAutoPin> TrackTransition(Stm32OfficialDevice device,string instance,string before,string after,
        IReadOnlyDictionary<string,Stm32PeripheralAutoPin> auto) =>
        TrackBatchTransition(device,new HashSet<string>(Eq){instance},before,after,auto);

    internal static List<Stm32PeripheralAutoPin> TrackBatchTransition(Stm32OfficialDevice device,IReadOnlySet<string> instances,string before,string after,
        IReadOnlyDictionary<string,Stm32PeripheralAutoPin> auto)
    {
        var previous=Stm32OfficialPinEditing.Assignments(new Stm32OfficialProject{InitialIoc=before});
        var next=Stm32OfficialPinEditing.Assignments(new Stm32OfficialProject{InitialIoc=after});
        var result=new Dictionary<string,Stm32PeripheralAutoPin>(Eq);
        foreach(var old in auto.Values)
            if(next.TryGetValue(old.Pin,out var actual)&&Eq.Equals(actual,old.Signal))
                result[old.Pin]=old;
        foreach(var pin in device.Pins.Where(p=>p.IsIo&&!p.IsVirtual))
        {
            if(!next.TryGetValue(pin.Name,out var signal)||
              previous.TryGetValue(pin.Name,out var was)&&Eq.Equals(was,signal))continue;
            var owners=instances.Where(instance=>OwnedSignal(instance,pin.Name,signal)).Take(2).ToArray();
            if(owners.Length==1)result[pin.Name]=new(owners[0],pin.Name,signal);
        }
        return result.Values.ToList();
    }
}
