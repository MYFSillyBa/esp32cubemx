using System.Collections.Concurrent;
using System.Xml;
using System.Xml.Linq;

namespace ESP32CubeMX.Core;

public sealed record Stm32PinField(Stm32OfficialParameter Parameter, IReadOnlyList<Stm32OfficialChoice> Choices);

/// <summary>Per-mode GPIO options from the installed GPIO Modes XML, not generic ESP32 switches.</summary>
public static class Stm32PinGpioFields
{
    private static readonly StringComparer Eq=StringComparer.OrdinalIgnoreCase;
    private static readonly ConcurrentDictionary<string, Dictionary<string,Dictionary<string,HashSet<string>>>> Cache=new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<Stm32PinField> For(Stm32OfficialIpProfile gpio,Stm32PinChoice choice)
    {
        if(choice.Value.Length==0||gpio.MissingReason is not null)return [];
        string mode=choice.GpioMode;
        if(mode.Length==0)mode=choice.Value.StartsWith("ADC",StringComparison.OrdinalIgnoreCase)||choice.Value.StartsWith("DAC",StringComparison.OrdinalIgnoreCase)?"Analog":"GPIO";
        var modes=Cache.GetOrAdd(gpio.SourceFile,ReadModes);
        if(!modes.TryGetValue(mode,out var declarations)&&(!mode.StartsWith("EXTI",StringComparison.OrdinalIgnoreCase)||!modes.TryGetValue("EXTI",out declarations))) return [];
        var result=new List<Stm32PinField>();
        foreach(var (name,allowed) in declarations)
        {
            if(!(name.StartsWith("GPIO_Pu",StringComparison.Ordinal)||name.StartsWith("GPIO_Speed",StringComparison.Ordinal)||
                name.StartsWith("GPIO_Mode",StringComparison.Ordinal)||name=="PinState"))continue;
            if(choice.GpioMode.Length==0 && name.StartsWith("GPIO_Mode",StringComparison.Ordinal))continue;
            var p=gpio.Parameters.FirstOrDefault(x=>Eq.Equals(x.Name,name));
            if(p is null||!p.Visible)continue;
            var values=p.Choices.Where(c=>allowed.Count==0||allowed.Contains(c.Value)).ToArray();
            if(values.Length!=0)result.Add(new(p,values));
        }
        return result;
    }

    private static Dictionary<string,Dictionary<string,HashSet<string>>> ReadModes(string file)
    {
        var map=new Dictionary<string,Dictionary<string,HashSet<string>>>(Eq);
        if(string.IsNullOrWhiteSpace(file)||!File.Exists(file))return map;
        try
        {
            using var reader=XmlReader.Create(file,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null});
            var xml=XDocument.Load(reader);
            foreach(var item in xml.Descendants().Where(e=>e.Name.LocalName=="RefMode"))
            {
                var name=(string?)item.Attribute("Name"); if(string.IsNullOrWhiteSpace(name))continue;
                var fields=new Dictionary<string,HashSet<string>>(Eq);
                foreach(var p in item.Elements().Where(e=>e.Name.LocalName=="Parameter"))
                {
                    var key=(string?)p.Attribute("Name");if(string.IsNullOrWhiteSpace(key))continue;
                    fields[key]=p.Elements().Where(e=>e.Name.LocalName=="PossibleValue").Select(e=>(string?)e.Attribute("Value")??e.Value.Trim()).ToHashSet(Eq);
                }
                if(!map.TryGetValue(name,out var prior))map[name]=fields;
                else
                {
                    // Several variants of U5/MP2 reuse a mode name with pad-dependent constraints.
                    // Do not display a value that is valid only in a different conditional variant.
                    foreach(var key in prior.Keys.ToArray())
                    {
                        if(!fields.TryGetValue(key,out var other)){prior.Remove(key);continue;}
                        if(other.Count==0)continue;
                        if(prior[key].Count==0){prior[key]=new HashSet<string>(other,Eq);continue;}
                        prior[key].IntersectWith(other);
                        if(prior[key].Count==0)prior.Remove(key);
                    }
                }
            }
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or XmlException){ return map; }
        return map;
    }
}
