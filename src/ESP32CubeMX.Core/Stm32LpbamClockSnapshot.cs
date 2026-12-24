using System.Globalization;

namespace ESP32CubeMX.Core;

public sealed record Stm32LpbamClockScope(string Name, bool IsApplication, IReadOnlyDictionary<string,string> Fields)
{
    public override string ToString() => IsApplication ? "LPBAM · " + Name : "主工程";
}

// Only recognize the named-configuration shape used by the official STM32CubeU5 LPBAM IOC examples.
// Never infer an active application from TrustZone, MCU capability, or the presence of an LPBAM IP.
public sealed record Stm32LpbamClockSnapshot(bool IsMultiConfiguration, IReadOnlyList<Stm32LpbamClockScope> Scopes)
{
    public static Stm32LpbamClockSnapshot Read(string? ioc, string reference)
    {
        if(string.IsNullOrEmpty(ioc) || !ioc.Contains("MultiConf.NbConfig",StringComparison.Ordinal))
            return new(false,[]);
        var doc=Stm32IocDocument.Parse(ioc);
        if(!doc.TryGetValue("MultiConf.NbConfig",out var n)) return new(false,[]);
        if(!int.TryParse(n,NumberStyles.None,CultureInfo.InvariantCulture,out var count) || count<1) return new(true,[]);
        if(count==1) return new(false,[]);
        // Only numbered scopes proven to exist below are iterated. Never allocate from an untrusted count.
        if(count>doc.Count || !Stm32IocDocument.MatchesReference(doc,reference) ||
           !doc.TryGetValue("ProjectManager.LPBAM.generateCode",out var declared)) return new(true,[]);
        var appNames=declared.Split(';',StringSplitOptions.RemoveEmptyEntries)
            .Select(s=>s.Split(':',StringSplitOptions.TrimEntries))
            .Where(p=>p.Length==2 && bool.TryParse(p[1],out _))
            .Select(p=>p[0]).ToHashSet(StringComparer.Ordinal);
        var byConfig=new Dictionary<int, Dictionary<string,string>>();
        foreach(var pair in doc)
        {
            var k=pair.Key; if(!k.StartsWith("CONF",StringComparison.Ordinal))continue;
            int dot=k.IndexOf('.'); if(dot<=4 || dot==k.Length-1)continue;
            if(!int.TryParse(k.AsSpan(4,dot-4),NumberStyles.None,CultureInfo.InvariantCulture,out var id) || id<1 || id>count)continue;
            if(!byConfig.TryGetValue(id,out var fields))byConfig[id]=fields=new(StringComparer.Ordinal);
            fields[k[(dot+1)..]]=pair.Value;
        }
        if(byConfig.Count!=count)return new(true,[]);
        var scopes=new List<Stm32LpbamClockScope>();
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var fields in byConfig.OrderBy(k=>k.Key).Select(k=>k.Value))
        {
            if(!fields.TryGetValue("ConfName",out var name) || !names.Add(name) ||
               !Stm32IocDocument.MatchesReference(fields,reference) ||
               fields.GetValueOrDefault("Mcu.ContextProject")!="TrustZoneDisabled" ||
               (name.Length>0 && !appNames.Contains(name)))return new(true,[]);
            scopes.Add(new(name,name.Length>0,fields));
        }
        return names.Contains("") && scopes.Any(s=>s.IsApplication) ?
            new(true,scopes.OrderBy(s=>s.IsApplication).ToArray()) : new(true,[]);
    }
}
