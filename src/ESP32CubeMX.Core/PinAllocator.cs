namespace ESP32CubeMX.Core;

public static class PinAllocator
{
    public static IReadOnlyList<int> Candidates(ProjectConfig project, string signal) => ChipCatalog.Get(project.Target).Pins
        .Where(p=>!p.Reserved && PackageCatalog.IsExposed(project,p.Number) && !ConfigValidator.IsMemoryReserved(project,p.Number) && p.Functions.Contains(signal))
        .OrderBy(p=>p.Note.Contains("启动") || p.Note.Contains("USB"))
        .ThenByDescending(p=>NativeRoute(project,p.Number,signal))
        .ThenBy(p=>p.Number).Select(p=>p.Number).ToArray();

    private static bool NativeRoute(ProjectConfig project,int gpio,string signal)
    {
        var match=System.Text.RegularExpressions.Regex.Match(signal,@"^(UART|I2C|I2S)(\d+)_(\w+)$");
        if(!match.Success)return false;
        string kind=match.Groups[1].Value,port=match.Groups[2].Value,name=match.Groups[3].Value;
        string[] aliases=kind switch
        {
            "UART"=>["U"+port+name+"D","UART"+port+"_"+name+"D","U"+port+name,"UART"+port+"_"+name],
            "I2C"=>["I2CEXT"+port+"_"+name,"I2C"+port+"_"+name],
            _=>["I2S"+port+"_"+name]
        };
        string[] padNames=PackageCatalog.ForProject(project).Pins.Where(p=>p.Gpio==gpio).Select(p=>p.Name).Append("GPIO"+gpio).ToArray();
        return HardwareDatabase.Get(project.Target).IoMux.Keys.Any(key=>padNames.Any(p=>key.StartsWith("FUNC_"+p+"_",StringComparison.Ordinal)&&aliases.Any(a=>key.EndsWith("_"+a,StringComparison.Ordinal)||key.EndsWith("_"+a+"_PAD",StringComparison.Ordinal))));
    }

    // Preserve existing assignments, including manually selected and locked pins. Solve all new signals together.
    public static bool TryAssign(ProjectConfig project, IEnumerable<string> requested, out string error)
    {
        var signals=requested.Distinct().Where(s=>project.Pins.All(p=>p.Function!=s)).ToArray();
        var used=project.Pins.Select(p=>p.Pin).ToHashSet();
        var choices=signals.ToDictionary(s=>s,s=>Candidates(project,s).Where(p=>!used.Contains(p)).ToArray());
        var ordered=signals.OrderBy(s=>choices[s].Length).ToArray();
        // A bipartite matching can find a full assignment even when several signals share limited pins.
        var matching=new Dictionary<int,string>();
        bool Match(string signal,HashSet<int> visited)
        {
            foreach(int gpio in choices[signal])
            {
                if(!visited.Add(gpio))continue;
                if(!matching.TryGetValue(gpio,out var previous) || Match(previous,visited))
                {
                    matching[gpio]=signal;
                    return true;
                }
            }
            return false;
        }
        foreach(string signal in ordered)
            if(!Match(signal,[])){error=$"无法同时满足 {signal} 和其他信号的引脚要求。请检查已占用引脚。";return false;}
        project.Pins.AddRange(matching.Select(p=>new PinAssignment{Pin=p.Key,Function=p.Value}));
        error="";
        return true;
    }

    public static bool TryReassign(ProjectConfig project,out string error)
    {
        var original=project.Pins.ToList();
        var movable=original.Where(p=>!p.Locked&&!p.Function.StartsWith("GPIO_")).ToArray();
        var required=ConfigValidator.EffectivePeripherals(project).SelectMany(PeripheralCatalog.RequiredSignals);
        var signals=movable.Select(p=>p.Function).Concat(required).Distinct().ToArray();
        project.Pins=original.Except(movable).ToList();
        if(!TryAssign(project,signals,out error)){project.Pins=original;return false;}
        foreach(var assignment in project.Pins.Where(p=>!original.Contains(p)))
        {
            var source=movable.FirstOrDefault(p=>p.Function==assignment.Function);
            if(source is null)continue;
            assignment.Label=source.Label;assignment.PullUp=source.PullUp;assignment.PullDown=source.PullDown;
        }
        return true;
    }
}
