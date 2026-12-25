using System.Globalization;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

// Display projection only. The project actions keep real CubeMX identifiers, never the translated labels.
public sealed record Stm32PeripheralField(Stm32OfficialParameter Parameter, string Value, bool Editable,
    bool Recorded, string Reason, IReadOnlyList<Stm32OfficialChoice> Choices);

public static class Stm32PeripheralParameters
{
    private static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    public static IReadOnlyList<Stm32PeripheralField> Project(Stm32OfficialDevice device, Stm32OfficialIpProfile profile,
            IReadOnlyList<string> modes, IReadOnlyDictionary<string,string> ioc, IEnumerable<Stm32OfficialAction> actions)
    {
        if(Stm32NativeAdc.Project(device,profile,modes,ioc) is {} adc)return adc;
        var fixedValues=new Dictionary<string,string>(CI);
        bool fixedKnown=true;
        try{
            foreach(var m in modes)foreach(var (name,value) in Stm32NativeModeRules.FixedSettings(profile,m))
            {
                if(fixedValues.TryGetValue(name,out var old)&&old!=value)fixedKnown=false;
                fixedValues[name]=value;
            }
        }catch(InvalidDataException){fixedKnown=false;}
        var prefix=profile.Ip.Instance+".";
        var recorded=new Dictionary<string,string>(CI);
        foreach(var item in ioc.Where(x=>x.Key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&!x.Key.EndsWith(".Ext",StringComparison.OrdinalIgnoreCase)))
            recorded[item.Key[prefix.Length..]]=item.Value;
        foreach(var item in ioc.Where(x=>x.Key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&x.Key.EndsWith(".Ext",StringComparison.OrdinalIgnoreCase)))
            recorded.TryAdd(item.Key[prefix.Length..^4],item.Value);
        foreach(var a in actions.Where(a=>a.Kind==Stm32OfficialActionKind.IpParameter&&CI.Equals(a.Target,profile.Ip.Instance)))
            recorded[a.Name]=a.Value;
        var names=new HashSet<string>(CI); var seen=new HashSet<string>(CI);
        var definitions=profile.Modes.GroupBy(x=>x.Name,CI).ToDictionary(g=>g.Key,g=>g.ToList(),CI);
        void Inherit(string? mode)
        {
            if(string.IsNullOrEmpty(mode)||!seen.Add(mode)||!definitions.TryGetValue(mode,out var defs))return;
            foreach(var m in defs){names.UnionWith(m.Parameters);Inherit(m.BaseMode);}
        }
        foreach(var mode in modes)Inherit(mode);
        var defaultValues=profile.Parameters.Where(p=>p.Conditions.Count==0&&!string.IsNullOrWhiteSpace(p.DefaultValue))
            .GroupBy(p=>p.Name,CI).Where(g=>g.Select(x=>x.DefaultValue).Distinct().Count()==1)
            .ToDictionary(g=>g.Key,g=>g.First().DefaultValue,CI);
        var index=Regex.Match(profile.Ip.Instance,@"\d+$").Value;
        string? Value(string key)=>key=="$Index" ? index.Length==0?null:index :
            recorded.GetValueOrDefault(key)??defaultValues.GetValueOrDefault(key)??device.Properties.GetValueOrDefault(key);
        // Confirm the single selected SPI mode contributes the master semaphore in every
        // corresponding XML leaf. Missing/mixed evidence does not prove a role false.
        bool? provedSpiMaster=null;
        bool IsSpiMaster()
        {
            if(provedSpiMaster.HasValue)return provedSpiMaster.Value;
            if(profile.Ip.Name!="SPI" || profile.Ip.Instance!="SPI1" || modes.Count!=1 || modes[0]!="Full_Duplex_Master" ||
                device.Entry.ReferenceName is not ("STM32G474RETx" or "STM32G071RBTx" or "STM32L476RGTx") ||
                recorded.GetValueOrDefault("Mode") is not (null or "SPI_MODE_MASTER") ||
                recorded.GetValueOrDefault("Direction") is not (null or "SPI_DIRECTION_2LINES"))
                return (provedSpiMaster=false).Value;
            var leaves=Stm32NativeAuxiliary.Schema(profile).Descendants()
                .Where(e=>e.Name.LocalName=="Mode"&&(string?)e.Attribute("Name")==modes[0]&&!e.Descendants().Any(c=>c.Name.LocalName=="Mode")).ToArray();
            return (provedSpiMaster=leaves.Length!=0&&leaves.All(e=>e.Elements().Any(c=>c.Name.LocalName=="Semaphore"&&
                !c.HasAttributes&&!c.HasElements&&c.Value.Trim()=="$IpInstance_Master"))).Value;
        }
        bool? Atom(string key)
        {
            if(CI.Equals(key,"true"))return true;if(CI.Equals(key,"false"))return false;
            if(key=="$IpInstance_Master"&&IsSpiMaster())return true;
            if(Value(key) is string s) { if(bool.TryParse(s,out var b))return b;if(s=="1")return true;if(s=="0")return false; }
            if(Regex.IsMatch(key,@"^STM32[A-Z][0-9]$",RegexOptions.IgnoreCase))
                return CI.Equals(device.Entry.Family,key);
            return null;
        }
        bool? Condition(string s)=>Evaluate(s,Value,Atom);
        bool? Allowed(Stm32OfficialParameter p)
        {
            bool? result=true;foreach(var c in p.Conditions){var r=Condition(c);if(r==false)return false;if(r is null)result=null;}return result;
        }
        var rows=new List<Stm32PeripheralField>();
        foreach(var group in profile.Parameters.Where(p=>p.Visible&&!string.IsNullOrWhiteSpace(p.Name)&&(names.Count==0||names.Contains(p.Name))).GroupBy(p=>p.Name,CI))
        {
            var candidates=group.Select(p=>(P:p,Applicable:Allowed(p))).Where(x=>x.Applicable!=false).ToList();
            if(candidates.Count==0)continue;
            var p=candidates[0].P;
            bool unambiguous=candidates.Count==1&&candidates[0].Applicable==true;
            var raw=recorded.GetValueOrDefault(p.Name); var current=raw??p.DefaultValue;
            var choices=p.Choices.Where(c=>!string.IsNullOrWhiteSpace(c.Value)&&Condition(c.Condition)==true).DistinctBy(c=>c.Value).ToArray();
            bool plain=p.Display.Length==0||CI.Equals(p.Display,"value");
            bool type=choices.Length>0||Numeric(p.Type);
            bool declared=names.Contains(p.Name);
            bool edit=declared&&unambiguous&&plain&&type;
            string reason=modes.Count==0?"请先启用工作模式":!declared?"此模式未声明可编辑字段":!unambiguous?"当前条件或参数版本不明确，仅显示":!plain||!type?"由原厂计算或当前不支持直接修改":"";
            if(!edit&&raw==null)current="";
            if(choices.Length!=0&&raw==null&&choices.All(x=>x.Value!=current))current=""; // e.g. unresolved XML sentinel, never present it as an actual option.
            if(fixedValues.TryGetValue(p.Name,out var modeValue))
            {
                edit=false;current=raw??modeValue;
                reason=raw is not null&&raw!=modeValue?"导入的值与模式固定参数不一致，保留原值，不自动更改。":"由已选原生模式固定，切换模式时更新。";
                choices=choices.Where(c=>c.Value==modeValue).ToArray();
            }
            if(!fixedKnown){edit=false;reason="固定模式参数无法独立确认。";}
            rows.Add(new(p,current,edit,raw is not null,reason,choices));
        }
        return Stm32NativeAdc.Supports(device,profile.Ip)?rows.Select(x=>x with{Editable=false,Reason="当前 ADC 通道/采样序列不是已核验的单通道模式，保留原配置。"}).ToArray():rows;
    }

    public static bool Numeric(string t)=>t.Contains("int",StringComparison.OrdinalIgnoreCase)
        || CI.Equals(t,"float")||CI.Equals(t,"double")||CI.Equals(t,"decimal");
    public static bool Valid(Stm32PeripheralField field,string value,out string error)
    {
        error="";var p=field.Parameter;
        if(!field.Editable){error=field.Reason;return false;}
        if(string.IsNullOrWhiteSpace(value)){error="值不能为空。";return false;}
        if(p.Choices.Count>0&&field.Choices.All(c=>c.Value!=value)){error="不在此模式的可选值内。";return false;}
        if(Numeric(p.Type))
        {
            if(!decimal.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)||
                (p.Type.Contains("int",StringComparison.OrdinalIgnoreCase)&&n!=decimal.Truncate(n)))
            {error="请输入有效的"+(p.Type.Contains("int",StringComparison.OrdinalIgnoreCase)?"整数":"数值")+"。";return false;}
            if((decimal.TryParse(p.Minimum,NumberStyles.Float,CultureInfo.InvariantCulture,out var min)&&n<min)
                ||(decimal.TryParse(p.Maximum,NumberStyles.Float,CultureInfo.InvariantCulture,out var max)&&n>max))
            {error=$"超出允许范围 {p.Minimum} ～ {p.Maximum} {p.Unit}。";return false;}
        }
        return true;
    }

    // Only parse the documented subset we know; unknown symbols or formulas cannot enable editors.
    internal static bool? Evaluate(string expr,Func<string,string?> read,Func<string,bool?> atom)
    {
        if(string.IsNullOrWhiteSpace(expr))return true;
        if(expr.Length>1024)return null;
        var tokens=Regex.Matches(expr,@"[\w$.-]+|!=|==|&&|\|\||[=()!&|]").Select(m=>m.Value).ToArray();
        if(tokens.Length>160||string.Concat(tokens)!=Regex.Replace(expr,@"\s+",""))return null;
        int at=0;
        bool Take(string token){if(at>=tokens.Length||tokens[at]!=token)return false;at++;return true;}
        bool? Basic()
        {
            if(Take("!")){var x=Basic();return x.HasValue?!x.Value:null;}
            if(Take("(")){var x=Or();if(!Take(")"))throw new FormatException();return x;}
            if(at>=tokens.Length||!Regex.IsMatch(tokens[at],@"^[\w$.-]+$"))throw new FormatException();
            string key=tokens[at++];
            if(at<tokens.Length&&tokens[at] is "=" or "==" or "!=")
            {
                bool inverse=tokens[at++]=="!=";if(at>=tokens.Length)throw new FormatException();
                var value=tokens[at++];var actual=read(key);
                return actual==null?null:inverse?!CI.Equals(actual,value):CI.Equals(actual,value);
            }
            return atom(key);
        }
        bool? And(){var x=Basic();while(Take("&")||Take("&&")){var y=Basic();x=x==false||y==false?false:x==true&&y==true?true:null;}return x;}
        bool? Or(){var x=And();while(Take("|")||Take("||")){var y=And();x=x==true||y==true?true:x==false&&y==false?false:null;}return x;}
        try{var result=Or();return at==tokens.Length?result:null;}catch(FormatException){return null;}
    }
}