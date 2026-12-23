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
        if(device is null||string.IsNullOrEmpty(name)||Stm32CubeMxEngine.CanAddressPinToken(name))return false;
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
            if((ProvenShape.IsMatch(p.Name)||QuotedTarget(p.Name) is not null)&&Stm32CubeMxEngine.CanAddressPinToken(group.Key))result.Add(p.Name,group.Key);
        }
        return result;
    }

    public static bool Addressable(Stm32OfficialDevice? device,string name,string signal="") =>
        (Stm32CubeMxEngine.CanAddressPinToken(name)||TryToken(device,name,out _))&&
        (signal.Length==0||Stm32CubeMxEngine.CanAddressPinToken(signal));

    internal static bool AliasParameter(Stm32OfficialAction a,Stm32OfficialDevice d) =>
        a.Kind==Stm32OfficialActionKind.GpioParameter&&TryToken(d,a.Target,out _);

    internal static bool DeferredParameter(Stm32OfficialAction a,Stm32OfficialDevice d) =>
        AliasParameter(a,d)&&QuotedTarget(a.Target) is null;

    internal static string Command(Stm32OfficialAction a,Stm32OfficialDevice d)
    {
        if(a.Kind==Stm32OfficialActionKind.Pin&&TryToken(d,a.Target,out var token))
        {
            var pin=d.Pins.Single(p=>p.Name==a.Target);
            if(a.Name.Length!=0&&!Stm32OfficialPinEditing.Choices(pin).Any(c=>c.Value==a.Name))
                throw new InvalidOperationException($"官方引脚 {pin.Name} 不支持信号 {a.Name}。");
            // A reset still uses the unique simple token and is checked against the entire original pad name.
            var safe=Stm32CubeMxEngine.RenderAction(a with {Target=token});
            return a.Name.Length>0&&QuotedTarget(a.Target) is {} pinName?"set pin "+pinName+" "+a.Name:safe;
        }
        if(a.Kind==Stm32OfficialActionKind.GpioParameter&&TryToken(d,a.Target,out var gpioToken)&&QuotedTarget(a.Target) is {} gpioName)
        {
            if(a.Name!="PinState"&&!a.Name.StartsWith("GPIO_",StringComparison.Ordinal) ||
               a.Name=="GPIO_Label"&&!Stm32OfficialPinEditing.ValidLabel(a.Value))
                throw new InvalidOperationException("Invalid GPIO attribute or label.");
            var safe=Stm32CubeMxEngine.RenderAction(a with {Target=gpioToken});
            var prefix="set gpio parameters "+gpioToken+" ";
            if(!safe.StartsWith(prefix,StringComparison.Ordinal))throw new InvalidOperationException("Unexpected GPIO command.");
            return "set gpio parameters "+gpioName+" "+safe[prefix.Length..];
        }
        return Stm32CubeMxEngine.RenderAction(a);
    }

    internal sealed record Overlay(string Text,Dictionary<string,(string Expected,string? Default)> Values);

    internal static Overlay Prepare(Stm32OfficialProject p,Stm32OfficialDevice device,Stm32OfficialDatabase db,string snapshot)
    {
        var desired=new Dictionary<string,Dictionary<string,string>>(StringComparer.Ordinal);
        foreach(var a in p.Actions)
        {
            if(a.Kind==Stm32OfficialActionKind.ClearPinout){desired.Clear();continue;}
            if(!TryToken(device,a.Target,out _))continue;
            if(a.Kind==Stm32OfficialActionKind.Pin&&a.Name.Length==0){desired.Remove(a.Target);continue;}
            if(!AliasParameter(a,device))continue;
            if(!desired.TryGetValue(a.Target,out var edits))desired[a.Target]=edits=new(StringComparer.Ordinal);
            edits[a.Name]=a.Value;
        }
        var verify=new Dictionary<string,(string Expected,string? Default)>(StringComparer.Ordinal);
        if(desired.Count==0)return new(snapshot,verify);
        var values=Stm32IocDocument.Parse(snapshot);
        var rawPins=Stm32IocDocument.ActivePins(snapshot);
        var gpio=device.Peripherals.FirstOrDefault(ip=>ip.Name=="GPIO");
        var profile=gpio is null?null:db.LoadProfile(gpio);
        var replacements=new Dictionary<string,string?>(StringComparer.Ordinal);
        foreach(var (full,edits) in desired)
        {
            // Even if a token was recognized, do NOT edit a similarly named physical pin.
            if(!rawPins.TryGetValue(full,out var active))throw new InvalidDataException($"官方快照没有保留完整引脚名 {full}，未修改其 GPIO 参数。");
            var pin=device.Pins.Single(x=>x.Name==full);
            var options=Stm32OfficialPinEditing.Choices(pin);
            var selected=options.FirstOrDefault(c=>Stm32OfficialPinEditing.MatchesSnapshotSignal(c.Value,active,values));
            var fields=selected is null||profile is null?Array.Empty<Stm32PinField>():Stm32PinGpioFields.For(profile,selected).ToArray();
            var listKey=full+".GPIOParameters";
            var keys=(Stm32IocDocument.GetValue(values,listKey)??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).ToList();
            foreach(var (name,value) in edits)
            {
                string key=full+"."+name;
                var spec=fields.FirstOrDefault(f=>f.Parameter.Name==name);
                if(name=="GPIO_Label")
                {
                    if(!Stm32OfficialPinEditing.ValidLabel(value))throw new InvalidDataException("引脚标签不是有效的 C 标识符。");
                }
                else if(spec is null||!spec.Choices.Any(v=>v.Value==value))
                    throw new InvalidDataException($"官方 {full} 的 {active} 模式未声明参数 {name} 的值 {value}。");
                verify[key]=(value,spec?.Parameter.DefaultValue);
                var before=Stm32IocDocument.GetValue(values,key)??"";
                if(string.Equals(before,value,StringComparison.Ordinal))continue;
                if(value.Length==0)
                {
                    replacements[key]=null;keys.RemoveAll(x=>x==name);
                }
                else
                {
                    replacements[key]=value;if(!keys.Contains(name,StringComparer.Ordinal))keys.Add(name);
                }
            }
            var joined=string.Join(',',keys);
            if(joined!=(Stm32IocDocument.GetValue(values,listKey)??""))replacements[listKey]=joined.Length>0?joined:null;
        }
        return new(replacements.Count==0?snapshot:ReplaceProperties(snapshot,replacements),verify);
    }

    // Keep every untouched physical/logical line (including comments and continued properties).
    // Rebuild only the explicitly whitelisted keys with Java-properties escaping.
    private static string ReplaceProperties(string text,Dictionary<string,string?> changes)
    {
        var output=new StringBuilder(text.Length+200);
        using var sr=new StringReader(text);var group=new StringBuilder();
        void Finish()
        {
            var physical=group.ToString();group.Clear();
            if(!Stm32IocDocument.Parse(physical).Any(k=>changes.ContainsKey(k.Key)))output.Append(physical);
        }
        while(sr.ReadLine() is {} line)
        {
            group.Append(line).Append('\n');int slash=0;
            for(int i=line.Length-1;i>=0&&line[i]=='\\';--i)++slash;
            if((slash&1)==0)Finish();
        }
        if(group.Length>0)Finish();
        string Escape(string value,bool key)
        {
            var b=new StringBuilder();for(int i=0;i<value.Length;++i){char ch=value[i];
                if(ch=='\\'||key&&" =:#!".Contains(ch)||!key&&i==0&&ch==' ')b.Append('\\');
                if(ch<' ')b.Append("\\u").Append(((int)ch).ToString("X4"));else b.Append(ch);
            }
            return b.ToString();
        }
        foreach(var (key,value) in changes)if(value is not null)output.Append(Escape(key,true)).Append('=').Append(Escape(value,false)).Append('\n');
        return output.ToString();
    }

    internal static void Verify(Overlay overlay,string before,string after,List<string> errors)
    {
        var first=Stm32IocDocument.ActivePins(before);var actual=Stm32IocDocument.ActivePins(after);
        if(first.Count!=actual.Count||first.Any(x=>!actual.TryGetValue(x.Key,out var second)||second!=x.Value))
            errors.Add("官方重新加载 GPIO 参数时改变了焊盘分配；已丢弃此次结果。");
        if(Stm32OfficialTrustZone.ReadContext(before)!=Stm32OfficialTrustZone.ReadContext(after))
            errors.Add("官方重新加载 GPIO 参数时改变了工程上下文；已丢弃此次结果。");
        var values=Stm32IocDocument.Parse(after);
        if(!string.Equals(before,after,StringComparison.Ordinal))
        {
            var original=Stm32IocDocument.Parse(before);
            var allKeys=original.Keys.Concat(values.Keys).Distinct(StringComparer.Ordinal).ToArray();
            foreach(var pin in first.Keys)
            {
                string prefix=pin+".";
                foreach(var key in allKeys.Where(k=>k.StartsWith(prefix,StringComparison.Ordinal)))
                {
                    var field=key[prefix.Length..];
                    if(field!="PinState"&&!field.StartsWith("GPIO_",StringComparison.Ordinal))continue;
                    if(overlay.Values.ContainsKey(key))continue;
                    var old=Stm32IocDocument.GetValue(original,key);var now=Stm32IocDocument.GetValue(values,key);
                    if(!string.Equals(old,now,StringComparison.Ordinal))errors.Add("Unrequested GPIO attribute changed during official reload: "+key);
                }
            }
        }
        foreach(var (key,data) in overlay.Values)
        {
            string? v=Stm32IocDocument.GetValue(values,key);
            if(!string.Equals(v??data.Default??"",data.Expected,StringComparison.Ordinal))
                errors.Add($"官方引脚参数 {key} 写入后读回不一致。");
        }
    }
}
