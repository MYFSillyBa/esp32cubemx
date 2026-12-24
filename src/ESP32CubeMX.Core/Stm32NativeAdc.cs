using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ESP32CubeMX.Core;

/// <summary>Independent regular single-ended ADC1 channel on the verified F1/F4 XML revisions.
/// Other ADCs, multi-rank/dual/differential/trigger-chain and code generation remain explicit boundaries.</summary>
public static class Stm32NativeAdc
{
    internal const string RankKey="Rank-0#ChannelRegularConversion",ChannelKey="Channel-0#ChannelRegularConversion",SampleKey="SamplingTime-0#ChannelRegularConversion";
    private static readonly string[] Required=[RankKey,ChannelKey,SampleKey,"NbrOfConversionFlag","master"];
    internal static bool Supports(Stm32OfficialDevice d,Stm32OfficialIp ip)=>ip.Instance=="ADC1"&&ip.Name=="ADC"&&
        ((d.Entry.Family=="STM32F1"&&ip.Version=="aditf_v2_5F1_Cube")||(d.Entry.Family=="STM32F4"&&ip.Version=="aditf2_v1_1_Cube"));
    internal static bool IsMode(string? mode)=>Regex.IsMatch(mode??"",@"^IN(?:[0-9]|1[0-5])$");
    private static InvalidDataException Error(string s)=>new(s);
    private static string? A(XElement e,string attr)=>(string?)e.Attribute(attr);
    private static string Channel(Stm32OfficialIpProfile profile,string mode)
    {
        if(!IsMode(mode))throw Error("仅支持经过核验的单端 ADC1 外部通道。");
        var choices=Stm32NativeAuxiliary.Schema(profile).Elements().Where(e=>e.Name.LocalName=="RefMode"&&A(e,"Name")==mode)
            .SelectMany(e=>e.Elements().Where(p=>p.Name.LocalName=="Parameter"&&A(p,"Name")=="Channel"))
            .SelectMany(p=>p.Elements().Where(v=>v.Name.LocalName=="PossibleValue")).Select(v=>v.Value.Trim()).Distinct().ToArray();
        if(choices.Length!=1||!Regex.IsMatch(choices[0],@"^ADC_CHANNEL_(?:[0-9]|1[0-5])$"))throw Error("ADC 通道定义并非唯一的常规外部通道。");
        return choices[0];
    }
    private static Stm32OfficialParameter? Parameter(Stm32OfficialIpProfile p,string name)
    {
        var matches=p.Parameters.Where(x=>x.Name==name&&x.Conditions.Count==0&&x.Visible).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    private static string DefaultSample(Stm32OfficialIpProfile p)
    {
        var sample=Parameter(p,"SamplingTime")??throw Error("器件没有唯一的常规采样时间参数。");
        if(!sample.Choices.Any(c=>c.Value==sample.DefaultValue&&c.Condition.Length==0))throw Error("采样时间默认值不在此芯片的合法枚举中。");
        return sample.DefaultValue;
    }
    private static bool SimpleValues(IReadOnlyDictionary<string,string> v)
    {
        if(v.ContainsKey("ADC1.Channel-1#ChannelRegularConversion")||v.Any(k=>k.Key.StartsWith("ADC1.",StringComparison.Ordinal)&&
            (k.Key.EndsWith(".Ext",StringComparison.Ordinal)||k.Key.Contains("ChannelInjectedConversion",StringComparison.Ordinal)||
             Regex.IsMatch(k.Key,@"ADC1\.(?:Rank|Channel|SamplingTime)-[1-9]\d*#"))))return false;
        if(v.GetValueOrDefault("ADC1.NbrOfConversion","1")!="1"||v.GetValueOrDefault("ADC1.InjNumberOfConversion","0")!="0"||
            v.GetValueOrDefault("ADC1.ScanConvMode","DISABLE") is not("DISABLE" or "ADC_SCAN_DISABLE")||
            v.GetValueOrDefault("ADC1.DiscontinuousConvMode","DISABLE")!="DISABLE"||v.GetValueOrDefault("ADC1.ContinuousConvMode","DISABLE")!="DISABLE"||
            v.GetValueOrDefault("ADC1.ExternalTrigConv","ADC_SOFTWARE_START")!="ADC_SOFTWARE_START"||v.GetValueOrDefault("ADC1.ExternalTrigConvEdge","ADC_EXTERNALTRIGCONVEDGE_NONE")!="ADC_EXTERNALTRIGCONVEDGE_NONE"||v.GetValueOrDefault("ADC1.EnableRegularConversion","ENABLE")!="ENABLE"||
            v.GetValueOrDefault("ADC1.DMAAccessMode","ADC_DMAACCESSMODE_DISABLED")!="ADC_DMAACCESSMODE_DISABLED"||
            v.TryGetValue("ADC1.Mode",out var mode)&&mode is not("ADC_MODE_INDEPENDENT" or "__NULL"))return false;
        return true;
    }
    internal static bool RecordedSingle(Stm32OfficialIpProfile profile,string mode,IReadOnlyDictionary<string,string> v)
    {
        if(!IsMode(mode)||!SimpleValues(v))return false;
        if(int.TryParse(v.GetValueOrDefault("Mcu.IPNb"),out var n)&&n is >0 and <=4096&&Enumerable.Range(0,n).Any(i=>Regex.IsMatch(v.GetValueOrDefault("Mcu.IP"+i,""),@"^ADC[2-9]\d*$")))return false;
        if(v.Any(x=>x.Key.StartsWith("SH.ADCx_IN",StringComparison.Ordinal)&&x.Key.EndsWith(".ConfNb",StringComparison.Ordinal)&&x.Value!="1"))return false;
        try{
            return v.GetValueOrDefault("ADC1."+RankKey)=="1"&&v.GetValueOrDefault("ADC1."+ChannelKey)==Channel(profile,mode)&&
                v.GetValueOrDefault("ADC1.NbrOfConversionFlag")=="1"&&v.GetValueOrDefault("ADC1.master")=="1"&&
                Parameter(profile,"SamplingTime")?.Choices.Any(c=>c.Value==v.GetValueOrDefault("ADC1."+SampleKey)&&c.Condition.Length==0)==true;
        }catch(InvalidDataException){return false;}
    }
    internal static bool CanBuildSingle(IReadOnlyDictionary<string,string> values)=>SimpleValues(values);
    internal static bool HasOnlyIndependentSettings(Stm32OfficialIpProfile p,IReadOnlyDictionary<string,string> v)
    {
        foreach(var k in v.Where(x=>x.Key.StartsWith("ADC1.",StringComparison.Ordinal))){
            string name=k.Key["ADC1.".Length..];
            if(name=="IPParameters"){
                if(k.Value.Split(',',StringSplitOptions.RemoveEmptyEntries).Any(f=>f is not("Resolution" or "DataAlign")))return false;
                continue;
            }
            if(name is not("Resolution" or "DataAlign")||Parameter(p,name)?.Choices.Any(c=>c.Value==k.Value&&c.Condition.Length==0)!=true)return false;
        }
        return true;
    }
    internal static void SeedRegular(Stm32OfficialIpProfile p,string mode,Dictionary<string,string> v)
    {
        if(!SimpleValues(v))throw Error("仅支持可独立确认的 ADC1 单通道常规转换。");
        var sample=v.GetValueOrDefault("ADC1."+SampleKey)??DefaultSample(p);
        if(!Parameter(p,"SamplingTime")!.Choices.Any(c=>c.Value==sample&&c.Condition.Length==0))throw Error("现有 ADC 采样时间不在当前芯片的合法范围。");
        foreach(var (field,value) in new[]{(RankKey,"1"),(ChannelKey,Channel(p,mode)),(SampleKey,sample),("NbrOfConversionFlag","1"),("master","1")})v["ADC1."+field]=value;
        var fields=v.GetValueOrDefault("ADC1.IPParameters","").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).ToList();
        foreach(var f in Required)if(!fields.Contains(f))fields.Add(f);
        v["ADC1.IPParameters"]=string.Join(',',fields);
    }
    internal static void ClearRegular(Dictionary<string,string> v)
    {
        foreach(var k in Required)v.Remove("ADC1."+k);
        var rest=v.GetValueOrDefault("ADC1.IPParameters","").Split(',',StringSplitOptions.RemoveEmptyEntries).Where(f=>!Required.Contains(f)).ToArray();
        if(rest.Length==0)v.Remove("ADC1.IPParameters");else v["ADC1.IPParameters"]=string.Join(',',rest);
    }
    public static IReadOnlyList<Stm32PeripheralField>? Project(Stm32OfficialDevice d,Stm32OfficialIpProfile p,IReadOnlyList<string> modes,IReadOnlyDictionary<string,string> v)
    {
        if(!Supports(d,p.Ip)||modes.Count!=1||!RecordedSingle(p,modes[0],v))return null;
        var rows=new List<Stm32PeripheralField>();
        foreach(var (name,stored,editable) in new[]{("Channel",ChannelKey,false),("Rank",RankKey,false),("SamplingTime",SampleKey,true),("Resolution","Resolution",true),("DataAlign","DataAlign",true)}){
            var def=Parameter(p,name);if(def is null&&name is "Channel" or "Rank"){
                def=p.Parameters.FirstOrDefault(x=>x.Name==name&&x.Visible);
            }
            if(def is null)continue;
            var choices=def.Choices.Where(c=>c.Condition.Length==0).ToArray();var raw=v.GetValueOrDefault("ADC1."+stored);
            var safe=editable&&choices.Length>0;
            rows.Add(new(def with{Group=name is "Channel" or "Rank" or "SamplingTime"?"Regular channel / 单通道":"Basic Parameters"},raw??def.DefaultValue,safe,raw!=null,safe?"":"由已选原生 ADC 通道/位次决定。",choices));
        }
        return rows;
    }
}
