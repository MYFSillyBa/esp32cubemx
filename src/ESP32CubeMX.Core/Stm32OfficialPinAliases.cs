using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

/// <summary>Exact installed-device aliases only. The CLI receives a regular, unique GPIO token.
/// All comparisons against the official result use the entire descriptor/IOC name, never a prefix.</summary>
public static class Stm32OfficialPinAliases
{
    private static readonly Regex Head = new(@"^(P[A-Z]{1,2}\d{1,2})(?![A-Za-z0-9])",RegexOptions.CultureInvariant);
    private static readonly Regex ProvenShape = new(@"^P[A-Z]{1,2}\d{1,2}(?:[-_A-Za-z0-9/]* (?:\([A-Za-z0-9_/-]+\)|\[P[A-Z]{1,2}\d{1,2}\])| +[-/] +[A-Za-z0-9_]+)$",RegexOptions.CultureInvariant);
    private static readonly ConditionalWeakTable<Stm32OfficialDevice, Dictionary<string,string>> Indices=new();

    // CubeMX also accepts these exact vendor spellings for GPIO parameter commands.
    // The quotes are fixed constants, not derived from user text. The installed package
    // must still contain the exact pad with a unique physical GPIO below.
    private static string? QuotedTarget(string name) => name switch
    {
        "PH0 - OSC_IN" => "\"PH0 - OSC_IN\"",
        "PI8- ANTI TAMP2" => "\"PI8- ANTI TAMP2\"",
        _ => null
    };

    public static bool TryToken(Stm32OfficialDevice? device,string? name,out string token)
    {
        token="";
        if(device is null||string.IsNullOrEmpty(name)||Stm32ActionRules.CanAddressPinToken(name))return false;
        if(!Indices.GetValue(device,BuildIndex).TryGetValue(name,out var value))return false;
        token=value;return true;
    }

    private static Dictionary<string,string> BuildIndex(Stm32OfficialDevice device)
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var group in device.Pins.Where(p=>p.IsIo&&!p.IsVirtual)
            .Select(p=>(Pin:p,Base:Head.Match(p.Name).Groups[1].Value)).Where(x=>x.Base.Length>0)
            .GroupBy(x=>x.Base,StringComparer.Ordinal))
        {
            if(group.Count()!=1)continue;
            var p=group.First().Pin;
            if((ProvenShape.IsMatch(p.Name)||QuotedTarget(p.Name) is not null)&&Stm32ActionRules.CanAddressPinToken(group.Key))result.Add(p.Name,group.Key);
        }
        return result;
    }

    /// <summary>The independent editor addresses the exact package pin name. The old
    /// CLI token-truncation restriction is not used for native editing. Shared signals
    /// still require separately validated IOC group records.</summary>
    public static bool Addressable(Stm32OfficialDevice? device,string name,string signal="")
    {
        if(device is null)return Stm32ActionRules.CanAddressPinToken(name)&&
            (signal.Length==0||Stm32ActionRules.CanAddressPinToken(signal));
        var pins=device.Pins.Where(p=>p.IsIo&&!p.IsVirtual&&string.Equals(p.Name,name,StringComparison.Ordinal)).ToArray();
        if(pins.Length!=1)return false;
        return signal.Length==0||Stm32ActionRules.CanAddressPinToken(signal)||
            Stm32OfficialPinEditing.Choices(pins[0]).Any(c=>c.Value==signal);
    }
}
