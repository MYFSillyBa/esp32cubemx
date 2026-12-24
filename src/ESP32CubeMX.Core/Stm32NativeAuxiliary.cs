using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using K=ESP32CubeMX.Core.Stm32OfficialActionKind;

namespace ESP32CubeMX.Core;

/// <summary>Native, transactional edits of STM32 IP, NVIC and classic DMA IOC records.
/// Only explicit device XML rules and independently checked IOC representations are accepted.</summary>
public static class Stm32NativeAuxiliary
{
    private static readonly ConditionalWeakTable<Stm32OfficialIpProfile,XElement> Xml = new();
    private static XElement Schema(Stm32OfficialIpProfile p)=>Xml.GetValue(p,profile=>{
        if(string.IsNullOrEmpty(profile.SourceFile))throw Fail("找不到器件 XML。");
        using var r=XmlReader.Create(profile.SourceFile,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null});
        return XElement.Load(r);
    });
    private static IEnumerable<XElement> Children(XElement e,string tag)=>e.Elements().Where(x=>x.Name.LocalName==tag);
    private static string A(XElement e,string attr)=>(string?)e.Attribute(attr)??"";
    private static InvalidDataException Fail(string s)=>new(s);
    private static Stm32OfficialIpProfile Profile(Stm32OfficialDatabase db,Stm32OfficialDevice dev,string name)
    {
        var ip=dev.Peripherals.FirstOrDefault(x=>x.Instance==name)??throw Fail("当前器件不含 "+name+"。");
        var p=db.LoadProfile(ip);
        if(p.MissingReason is not null)throw Fail(p.MissingReason);return p;
    }
    public static bool TryApply(Stm32OfficialDatabase db,Stm32OfficialDevice device,IDictionary<string,string> values,Stm32OfficialAction action,out string? error)
    {
        if(action.Kind==K.IpParameter)return TryApplyIpParameter(db,device,values,action,out error);
        error=null;
        if(action.Kind is not(K.DmaAdd or K.DmaDelete or K.DmaFlow or K.DmaParameter or K.NvicEnable or K.NvicDisable or K.NvicPriorityGroup or K.NvicPriority or K.NvicSubpriority or K.NvicHandler or K.NvicFreeRtos))return false;
        return Stage(values,v=>{
            if(action.Kind is K.DmaAdd or K.DmaDelete or K.DmaFlow or K.DmaParameter)Dma(db,device,v,action);else Nvic(db,device,v,action);
        },out error);
    }
    public static bool TryApplyIpParameter(Stm32OfficialDatabase db,Stm32OfficialDevice device,IDictionary<string,string> values,Stm32OfficialAction action,out string? error)
    {
        error=null;if(action.Kind!=K.IpParameter)return false;
        return Stage(values,v=>{
            var p=Profile(db,device,action.Target); var modes=PinModes(v,action.Target).ToArray();
            if(!Ips(v).Contains(action.Target)||modes.Length==0)throw Fail("该实例尚未启用可确认的模式。");
            var row=Stm32PeripheralParameters.Project(device,p,modes,v,[]).FirstOrDefault(x=>x.Parameter.Name==action.Name)??throw Fail("当前模式不含此参数。");
            if(!Stm32PeripheralParameters.Valid(row,action.Value,out var why))throw Fail(why);
            var key=action.Target+"."+action.Name;
            if(v.ContainsKey(key+".Ext"))throw Fail("此参数带外部表达式；不能覆盖该约束。");
            var list=action.Target+".IPParameters";
            var fields=v.GetValueOrDefault(list,"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).ToList();
            if(!fields.Contains(action.Name))fields.Add(action.Name);v[list]=string.Join(',',fields);v[key]=action.Value;
        },out error);
    }
    private static bool Stage(IDictionary<string,string> values,Action<Dictionary<string,string>> edit,out string? error)
    {
        error=null;
        try{
            var next=new Dictionary<string,string>(values,StringComparer.Ordinal);
            edit(next);
            foreach(var k in values.Keys.Except(next.Keys,StringComparer.Ordinal).ToArray())values.Remove(k);
            foreach(var kv in next)if(!values.TryGetValue(kv.Key,out var old)||old!=kv.Value)values[kv.Key]=kv.Value;
        }catch(Exception ex) when(ex is InvalidDataException or IOException or XmlException or UnauthorizedAccessException or FormatException or OverflowException){error=ex.Message;}
        return true;
    }
    private static int Count(Dictionary<string,string> v,string key,int limit=4096)
    {
        if(!v.TryGetValue(key,out var raw))return 0;
        if(!int.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out var n)||n>limit)throw Fail("IOC 数量字段无效："+key);return n;
    }
    private static HashSet<string> Ips(Dictionary<string,string> v)=>Enumerable.Range(0,Count(v,"Mcu.IPNb")).Select(i=>v.GetValueOrDefault("Mcu.IP"+i,"")).ToHashSet(StringComparer.Ordinal);
    private static IEnumerable<(string Pin,string Signal,string Mode)> Pins(Dictionary<string,string> v)
    {
        for(var i=0;i<Count(v,"Mcu.PinsNb");i++){
            if(!v.TryGetValue("Mcu.Pin"+i,out var pin))continue;
            // IOC pin keys escape labels internally e.g. PH0-OSC_IN (PH0); use database's IOC codec.
            if(!v.TryGetValue(pin+".Signal",out var s))continue;
            yield return(pin,s,v.GetValueOrDefault(pin+".Mode",""));
            if(!s.StartsWith("S_",StringComparison.Ordinal))continue;var pref="SH."+s+".";
            for(var n=0;n<Count(v,pref+"ConfNb");n++){if(!v.TryGetValue(pref+n,out var sh))continue;var parts=sh.Split(',',2,StringSplitOptions.TrimEntries);yield return(pin,parts[0],parts.Length==2?parts[1]:"");}
        }
    }
    private static IEnumerable<string> PinModes(Dictionary<string,string> v,string ip)=>Pins(v).Where(p=>p.Signal.StartsWith(ip+"_",StringComparison.Ordinal)||p.Pin.StartsWith("VP_"+ip+"_",StringComparison.Ordinal)).Select(p=>p.Mode).Where(m=>m.Length!=0).Distinct();
    private static string[] Tuple(string raw)
    {
        var t=raw.Split(':');if(t.Length is not(8 or 9)||!bool.TryParse(t[0],out _)||!int.TryParse(t[1],out _)||!int.TryParse(t[2],out _)||t.Skip(3).Any(s=>!bool.TryParse(s,out _)))throw Fail("未知的 NVIC 向量格式，保留原值。");return t;
    }
    private static bool InRange(Stm32OfficialIpProfile p,string name,string group,string value)
    {
        if(!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var n))return false;
        var defs=p.Parameters.Where(d=>d.Name==name&&(d.Conditions.Count==0||d.Conditions.All(x=>x==group))).ToList();
        return defs.Count==1&&int.TryParse(defs[0].Minimum,out var min)&&int.TryParse(defs[0].Maximum,out var max)&&n>=min&&n<=max;
    }
    private static string[] Irq(Stm32OfficialIpProfile p,string irq)=>p.Parameters.Where(x=>x.Name=="IRQn").SelectMany(x=>x.Choices).Where(c=>string.IsNullOrEmpty(c.Condition)).Select(c=>c.Value.Split(':')).FirstOrDefault(a=>a.Length>=4&&a[0]==irq)??throw Fail("器件未声明可用的中断号："+irq);
    private static void Nvic(Stm32OfficialDatabase db,Stm32OfficialDevice dev,Dictionary<string,string> v,Stm32OfficialAction a)
    {
        var p=Profile(db,dev,"NVIC");var ips=Ips(v);string group=v.GetValueOrDefault("NVIC.PriorityGroup","");
        if(a.Kind==K.NvicPriorityGroup){
            var rtos=ips.Any(i=>i.Contains("FREERTOS",StringComparison.OrdinalIgnoreCase));
            if(!p.Parameters.Where(d=>d.Name=="PriorityGroup"&&d.Conditions.All(c=>c==(rtos?"S_FREERTOS":"!S_FREERTOS"))).SelectMany(d=>d.Choices).Any(c=>c.Value==a.Target&&string.IsNullOrEmpty(c.Condition)))throw Fail("当前芯片或 RTOS 不支持所选优先级分组。");
            foreach(var item in v.Where(k=>k.Key.StartsWith("NVIC.",StringComparison.Ordinal)&&k.Key.EndsWith("_IRQn",StringComparison.Ordinal))){
                var t=Tuple(item.Value);if(!InRange(p,"PreemptionPriority",a.Target,t[1])||!InRange(p,"SubPriority",a.Target,t[2]))throw Fail(item.Key+" 的现有优先级与新分组不兼容。");}
            v["NVIC.PriorityGroup"]=a.Target;return;
        }
        var irq=Irq(p,a.Target);var owners=irq[2].Split(',',StringSplitOptions.RemoveEmptyEntries);bool dma=irq[1].Split(',').Any(x=>x is "DMA" or "DMAL0");
        bool owned=dma? Requests(v).Any(r=>v.GetValueOrDefault(r.Prefix+"Instance","")+"_IRQn"==a.Target):
            owners.Any(ip=>ips.Contains(ip)&&ip!="NVIC"&&!ip.StartsWith("CORTEX",StringComparison.Ordinal)&&dev.Peripherals.Any(d=>d.Instance==ip));
        if(!owned)throw Fail("该中断不属于当前已启用的外设或 DMA 路由。");
        var key="NVIC."+a.Target;
        if(a.Kind is K.NvicHandler or K.NvicFreeRtos)throw Fail("此 IOC 版本的附加 IRQ 标志未独立验证，不能覆写。");
        if(a.Kind==K.NvicDisable&&dma&&v.GetValueOrDefault("NVIC.ForceEnableDMAVector")=="true")throw Fail("该 DMA 路由强制启用中断。");
        if(!v.TryGetValue(key,out var raw)){
            if(a.Kind==K.NvicDisable)return;
            if(a.Kind!=K.NvicEnable||group!="NVIC_PRIORITYGROUP_4"||ips.Any(i=>i.Contains("FREERTOS",StringComparison.OrdinalIgnoreCase))||
               v.GetValueOrDefault("NVIC.HardFault_IRQn")!="true:0:0:false:false:true:false:false:false"||irq[1]!="Y"||owners.Length!=1||
               !PinModes(v,owners[0]).Any()||!KnownNewIrq(dev.Entry.Family,a.Target))
                throw Fail("尚未验证该模式下新建 IRQ 的附加标志，保留现有设置。");
            raw="true:0:0:false:false:true:true:true:true"; // HAL RTC/RTOS/TrustZone and shared vectors are NOT inferred from this pattern.
        }
        var tuple=Tuple(raw);
        if(a.Kind is K.NvicEnable or K.NvicDisable)tuple[0]=a.Kind==K.NvicEnable?"true":"false";
        else{var pre=a.Kind==K.NvicPriority;if(!InRange(p,pre?"PreemptionPriority":"SubPriority",group,a.Value))throw Fail("优先级超出当前器件/分组允许范围。");tuple[pre?1:2]=a.Value;}
        v[key]=string.Join(':',tuple);
    }
    private static bool KnownNewIrq(string family,string target)=>
        family is "STM32H7" or "STM32G4" && Regex.IsMatch(target,@"^FDCAN[1-3]_IT[01]_IRQn$")||
        family is "STM32F1" or "STM32H7" && Regex.IsMatch(target,@"^USART[1-2]_IRQn$");
    private sealed record Req(int Index,string Name){internal string Prefix=>"Dma."+Name+"."+Index+".";}
    private static List<Req> Requests(Dictionary<string,string> v)
    {
        var n=Count(v,"Dma.RequestsNb",512);var list=new List<Req>();var names=new HashSet<string>();var lanes=new HashSet<string>();
        for(int i=0;i<n;i++){
            var name=v.GetValueOrDefault("Dma.Request"+i,"");var r=new Req(i,name);
            if(!Regex.IsMatch(name,@"^[A-Za-z0-9_]+$")||!names.Add(name)||!v.TryGetValue(r.Prefix+"Instance",out var lane)||!lanes.Add(lane))throw Fail("已有 DMA 索引/通道不完整或重复，未改写。");
            list.Add(r);
        }
        foreach(var k in v.Keys.Where(k=>k.StartsWith("Dma.",StringComparison.Ordinal))){
            var m=Regex.Match(k,@"^Dma\.([^.]+)\.(\d+)\.");if(m.Success&&!list.Any(r=>k.StartsWith(r.Prefix,StringComparison.Ordinal)))throw Fail("存在未登记的 DMA 路由记录。");
            m=Regex.Match(k,@"^Dma\.Request(\d+)$");if(m.Success&&(!int.TryParse(m.Groups[1].Value,out var i)||i<0||i>=n))throw Fail("存在未登记的 DMA 请求索引。");
        }
        return list;
    }

    private static IEnumerable<string> Lanes(Stm32OfficialIpProfile p,XElement root,string req,string owner,string direction)
    {
        var options=p.Parameters.Where(s=>s.Name=="Instance"&&s.Conditions.Count==0).SelectMany(s=>s.Choices).Where(c=>c.Condition.Length==0).Select(c=>c.Value).ToArray();
        var sem="S_"+owner+"_"+direction;var both="S_"+owner+"_TX_RX";
        foreach(var leaf in root.Descendants().Where(e=>e.Name.LocalName=="Mode"&&A(e,"Name")==req)){
            var conditional=Children(leaf,"Condition").Select(c=>A(c,"Expression")).ToArray();
            if(conditional.Length!=1||!conditional[0].Split('|').All(k=>k==sem||k==both)||!conditional[0].Split('|').Contains(sem))continue;
            var chain=leaf.Ancestors().Where(e=>e.Name.LocalName=="Mode").ToArray();
            if(chain.Length==0||chain.Any(e=>Children(e,"Condition").Any()))continue;
            foreach(var pat in A(chain[0],"Name").Split(':')){
                if(options.Contains(pat)){yield return pat;continue;}
                var m=Regex.Match(pat,@"^(DMA\d+_(?:Stream|Channel))\[(\d+)-(\d+)\]$");
                if(!m.Success||!int.TryParse(m.Groups[2].Value,out var a)||!int.TryParse(m.Groups[3].Value,out var b)||b-a>64)continue;
                for(int i=a;i<=b;i++)if(options.Contains(m.Groups[1].Value+i))yield return m.Groups[1].Value+i;
            }
        }
    }
    private static void Dma(Stm32OfficialDatabase db,Stm32OfficialDevice dev,Dictionary<string,string> v,Stm32OfficialAction a)
    {
        var p=Profile(db,dev,"DMA");var root=Schema(p);var list=Requests(v);var req=list.Find(r=>r.Name==a.Target);
        var definition=Children(root,"RefMode").FirstOrDefault(e=>A(e,"Name")==a.Target&&A(e,"BaseMode")=="DMA_Request")??throw Fail("该芯片的 DMA XML 未声明此请求。");
        string[] Options(string key)=>Children(definition,"Parameter").Where(e=>A(e,"Name")==key).SelectMany(e=>Children(e,"PossibleValue")).Select(e=>e.Value.Trim()).ToArray();
        var owners=Options("IpInstance");if(owners.Length!=1||!Ips(v).Contains(owners[0]))throw Fail("请求必须属于一个已启用的外设实例。");
        var owner=owners[0];
        // Non-UART requests have different semantic gates (e.g. SPI master/slave, timer request
        // generators). Existing exact allocations may edit safe independent fields, but no new route is invented.
        var rx=Regex.Match(a.Target,@"^((?:USART|UART|LPUART)\d+)_(RX|TX)$");
        if(a.Kind==K.DmaParameter){
            if(req is null)throw Fail("请先添加此 DMA 请求。");
            if(a.Extra.Length>0&&a.Extra!=v.GetValueOrDefault(req.Prefix+"Instance"))throw Fail("参数指定的通道与实际分配不符。");
            if(a.Name is not("Mode" or "Priority" or "MemInc" or "PeriphInc"))throw Fail("该字段与其他路由/控制位关联，暂不支持独立编辑。");
            var actual=v.GetValueOrDefault(req.Prefix+"RequestParameters","").Split(',');
            if(!actual.Contains(a.Name)||!v.ContainsKey(req.Prefix+a.Name))throw Fail("该配置尚未注册此参数。");
            var defs=p.Parameters.Where(d=>d.Name==a.Name&&d.Visible&&d.Conditions.Count==0).ToList();
            if(defs.Count!=1||!defs[0].Choices.Any(c=>c.Value==a.Value&&c.Condition.Length==0))throw Fail("当前芯片未声明该 DMA 参数值。");
            var allowed=Options(a.Name);if(allowed.Length!=0&&!allowed.Contains(a.Value))throw Fail("该请求不允许所选参数值。");
            v[req.Prefix+a.Name]=a.Value;return;
        }
        if(!rx.Success||rx.Groups[1].Value!=owner||!Pins(v).Any(q=>q.Signal==a.Target && dev.Pins.Any(pin=>pin.Name==q.Pin&&pin.Signals.Any(sig=>sig.Name==q.Signal))))throw Fail("尚无已验证的模式/信号可用于这项 DMA 路由操作。");
        if(dev.Entry.Family is not("STM32F1" or "STM32H7"))throw Fail("此系列的路由持久化格式尚未验证。");
        var lanes=Lanes(p,root,a.Target,owner,rx.Groups[2].Value).Distinct().ToList();
        if(lanes.Count==0)throw Fail("该器件/工作模式没有可验证的 DMA 通道。");
        var old=req==null?"":v[req.Prefix+"Instance"];if(old.Length!=0&&!lanes.Contains(old))throw Fail("已有 DMA 通道不符合当前模式约束。");
        var used=list.Where(r=>r!=req).Select(r=>v[r.Prefix+"Instance"]).ToHashSet();
        var lane=a.Kind==K.DmaFlow?a.Name:lanes.FirstOrDefault(l=>!used.Contains(l))??"";
        if(a.Kind==K.DmaDelete){
            if(req is null)throw Fail("DMA 请求不存在。");
            RemoveAutoIrq(db,dev,v,old);
            foreach(var q in list.Skip(req.Index)){
                var pairs=v.Where(k=>k.Key.StartsWith(q.Prefix,StringComparison.Ordinal)).ToArray();
                foreach(var kv in pairs)v.Remove(kv.Key);
                v.Remove("Dma.Request"+q.Index);
                if(q==req)continue;
                var dst=new Req(q.Index-1,q.Name);v["Dma.Request"+dst.Index]=dst.Name;foreach(var kv in pairs)v[dst.Prefix+kv.Key[q.Prefix.Length..]]=kv.Value;
            }
            v["Dma.RequestsNb"]=(list.Count-1).ToString();return;
        }
        if(a.Kind==K.DmaAdd&&req is not null)return;
        if(!lanes.Contains(lane)||used.Contains(lane))throw Fail("DMA 通道无效或已被占用。");
        if(a.Kind==K.DmaFlow){
            if(req is null)throw Fail("请先添加请求。");if(old==lane)return;
            if(v.GetValueOrDefault(req.Prefix+"SyncEnable","DISABLE")!="DISABLE"||v.GetValueOrDefault(req.Prefix+"SignalID","NONE")!="NONE"||v.GetValueOrDefault(req.Prefix+"EventEnable","DISABLE")!="DISABLE")throw Fail("此通道涉及独立 DMAMUX 同步/事件，不能自动换流。");
            RemoveAutoIrq(db,dev,v,old);ApplyAutoIrq(db,dev,v,lane);v[req.Prefix+"Instance"]=lane;return;
        }
        if(v.TryGetValue(owner+".WordLength",out var word)&&word is not("UART_WORDLENGTH_8B" or "USART_WORDLENGTH_8B"))throw Fail("该字长的数据对齐尚未验证。");
        var parent=Children(root,"RefMode").FirstOrDefault(e=>A(e,"Name")=="DMA_Request")??throw Fail("缺少 DMA_Request 基模式。");
        var keys=Children(parent,"Parameter").Select(e=>A(e,"Name")).ToList();
        var persisted=new List<string>();var fields=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var key in keys){
            if(key is "Request" or "DMA_Handle")continue; // driver helper / DMAMUX request are derived, not persisted in the reference IOC.
            if(key is "FIFOThreshold" or "MemBurst" or "PeriphBurst"){
                if(fields.GetValueOrDefault("FIFOMode")!="DMA_FIFOMODE_DISABLE")throw Fail("未知的 FIFO/Burst 组合。");continue;}
            if(key is not("Instance" or "Direction" or "PeriphInc" or "MemInc" or "PeriphDataAlignment" or "MemDataAlignment" or "Mode" or "Priority" or "FIFOMode" or "SignalID" or "Polarity" or "RequestNumber" or "SyncSignalID" or "SyncPolarity" or "SyncEnable" or "EventEnable" or "SyncRequestNumber"))throw Fail("该 DMA 代际使用尚未验证的参数："+key);
            string value;
            if(key=="Instance")value=lane;
            else{
                var defs=p.Parameters.Where(d=>d.Name==key&&d.Visible&&(key=="SyncPolarity"?d.Conditions.SequenceEqual(["SyncEnable=DISABLE"]):d.Conditions.Count==0)).ToList();
                if(defs.Count!=1)throw Fail("无法唯一确定该 UART 的 DMA 默认值："+key);
                var choices=Options(key);value=choices.Length==1?choices[0]:defs[0].DefaultValue;
                if(value.Length==0||value=="null"||(choices.Length>0&&!choices.Contains(value))||(defs[0].Choices.Count>0&&!defs[0].Choices.Any(c=>c.Value==value&&string.IsNullOrEmpty(c.Condition))))throw Fail("无法安全使用 DMA 默认项："+key);
            }
            fields[key]=value;persisted.Add(key);
        }
        if(fields.GetValueOrDefault("SyncEnable","DISABLE")!="DISABLE"||fields.GetValueOrDefault("MemDataAlignment")!="DMA_MDATAALIGN_BYTE"||fields.GetValueOrDefault("PeriphDataAlignment")!="DMA_PDATAALIGN_BYTE")throw Fail("该请求的默认字节对齐或同步规则未验证。");
        var entry=new Req(list.Count,a.Target);fields["RequestParameters"]=string.Join(',',persisted);
        foreach(var kv in fields)v[entry.Prefix+kv.Key]=kv.Value;
        v["Dma.Request"+entry.Index]=entry.Name;v["Dma.RequestsNb"]=(list.Count+1).ToString();
        if(!Ips(v).Contains("DMA")){
            int n=Count(v,"Mcu.IPNb");if(v.ContainsKey("Mcu.IP"+n))throw Fail("已有未登记的 MCU 实例，不能覆盖。");
            v["Mcu.IP"+n]="DMA";v["Mcu.IPNb"]=(n+1).ToString();
        }
        ApplyAutoIrq(db,dev,v,lane);
    }
    // Shapes verified against generated F103 (8 fields) and H743/F1 (9 fields) IOC records.
    // No unknown flags are inferred from core exception rows or overwritten on imported vectors.
    private static string? DefaultDmaIrq(Stm32OfficialDatabase db,Stm32OfficialDevice dev,Dictionary<string,string> v,string lane)
    {
        if(v.GetValueOrDefault("NVIC.ForceEnableDMAVector")=="false")return null;
        if(v.GetValueOrDefault("NVIC.ForceEnableDMAVector")!="true"||v.GetValueOrDefault("NVIC.PriorityGroup")!="NVIC_PRIORITYGROUP_4"||Ips(v).Any(x=>x.Contains("FREERTOS",StringComparison.OrdinalIgnoreCase)))throw Fail("无法识别当前 DMA 中断策略，未自动写入。");
        var p=Profile(db,dev,"NVIC");var irq=Irq(p,lane+"_IRQn");if(!irq[1].Split(',').Any(x=>x is "DMA" or "DMAL0")||irq[2]!="DMA")throw Fail("缺少当前 DMA 流的独立中断映射。");
        var baseKey=v.GetValueOrDefault("NVIC.HardFault_IRQn");
        var length=baseKey is null?0:Tuple(baseKey).Length;
        if(dev.Entry.Family=="STM32F1"&&length==8)return "true:0:0:false:false:true:false:true";
        if(dev.Entry.Family is "STM32H7" or "STM32F1"&&length==9)return "true:0:0:false:false:true:false:true:true";
        throw Fail("该芯片的 DMA 中断记录格式尚未核验。");
    }
    private static void ApplyAutoIrq(Stm32OfficialDatabase db,Stm32OfficialDevice dev,Dictionary<string,string> v,string lane)
    {
        var s=DefaultDmaIrq(db,dev,v,lane);if(s is null)return;var key="NVIC."+lane+"_IRQn";
        if(v.TryGetValue(key,out var old)&&old!=s)throw Fail("所选通道已有自定义中断设置，不能覆盖。");v[key]=s;
    }
    private static void RemoveAutoIrq(Stm32OfficialDatabase db,Stm32OfficialDevice dev,Dictionary<string,string> v,string lane)
    {
        var key="NVIC."+lane+"_IRQn";if(!v.TryGetValue(key,out var old))return;
        if(DefaultDmaIrq(db,dev,v,lane)!=old)throw Fail("原通道含自定义中断参数，请先处理，不能静默删除。");v.Remove(key);
    }
}
