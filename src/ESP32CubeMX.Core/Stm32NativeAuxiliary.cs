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
    public sealed record DmaField(string Name,string Label,string Value,IReadOnlyList<Stm32OfficialChoice> Choices,string DisplayValue="");
    public sealed record DmaView(bool Allocated,string Lane,bool CanAdd,bool CanDelete,IReadOnlyList<string> Lanes,IReadOnlyList<DmaField> Fields,string Note);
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
    public static void SeedNvicDefaults(Stm32OfficialDatabase db,Stm32OfficialDevice dev,IDictionary<string,string> v)
    {
        // New-only caller. Use known single-core, classic IOC representations verified
        // on F103, F407, G474 and H72/743. Other generations keep their metadata untouched.
        if(dev.Entry.Family is not("STM32F1" or "STM32F4" or "STM32G4" or "STM32H7")||
           Stm32OfficialTrustZone.AvailableContexts(dev).Count!=0||dev.Properties.ContainsKey("Core[1]")||
           v.Keys.Any(k=>k.StartsWith("NVIC.",StringComparison.Ordinal)))return;
        var ip=dev.Peripherals.FirstOrDefault(x=>x.Instance=="NVIC");if(ip==null)return;
        var p=db.LoadProfile(ip);
        if(!(ip.Version.StartsWith("STM32F103")||ip.Version.StartsWith("STM32F417")||ip.Version.StartsWith("STM32G484")||ip.Version.StartsWith("STM32H72")||ip.Version.StartsWith("STM32H74")))return;
        var groups=p.Parameters.Where(x=>x.Name=="PriorityGroup"&&x.Conditions.All(c=>c=="!S_FREERTOS")).ToArray();
        if(groups.Length!=1||groups[0].DefaultValue!="NVIC_PRIORITYGROUP_4"||!InRange(p,"PreemptionPriority",groups[0].DefaultValue,"15"))return;
        var vectors=p.Parameters.Where(x=>x.Name=="IRQn").SelectMany(x=>x.Choices).Select(c=>c.Value.Split(':')).Where(a=>a.Length>=4&&a[2].Length==0).Select(a=>a[0]).ToHashSet();
        if(!vectors.Contains("HardFault_IRQn")||!vectors.Contains("SysTick_IRQn"))return;
        v["NVIC.ForceEnableDMAVector"]="true";v["NVIC.PriorityGroup"]=groups[0].DefaultValue;
        foreach(var irq in new[]{"NonMaskableInt","HardFault","MemoryManagement","BusFault","UsageFault","SVCall","DebugMonitor","PendSV","SysTick"})
            if(vectors.Contains(irq+"_IRQn"))v["NVIC."+irq+"_IRQn"]=irq=="SysTick"?"true:15:0:false:false:true:false:true:false":"true:0:0:false:false:true:false:false:false";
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
            if(action.Name is "Mode" or "WordLength" or "DataSize" or "VirtualMode" or "VirtualType" or "Direction"){
                foreach(var request in Requests(v).Where(r=>r.Name.StartsWith(action.Target+"_",StringComparison.Ordinal))){
                    try{_ = RequestFlags(db,device,v,action.Target,request.Name);}
                    catch(InvalidDataException ex){throw Fail("请先移除关联 DMA 请求；此更改无法保证原路由/数据宽度仍有效："+ex.Message);}
                }
            }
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
        family is "STM32F1" or "STM32F4" or "STM32G4" or "STM32H7" && Regex.IsMatch(target,@"^USART[1-2]_IRQn$");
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

    private static bool? DeviceFlag(Stm32OfficialDevice dev,string token)
    {
        if(token=="true"||token=="false")return token=="true";
        if(Regex.IsMatch(token,@"^DIE[0-9A-F]+$"))return dev.Properties.TryGetValue("Die",out var d)?d==token:null;
        if(Regex.IsMatch(token,@"^STM32[A-Z]\d$"))return dev.Entry.Family==token;
        return null;
    }
    private static bool? Eval(Stm32OfficialDevice dev,string expr,HashSet<string>? yes=null,Func<string,string?>? read=null)=>
        Stm32PeripheralParameters.Evaluate(expr,read??(_=>null),token=>yes?.Contains(token)==true?true:DeviceFlag(dev,token));
    private static List<Stm32OfficialParameter> Applicable(Stm32OfficialDevice dev,Stm32OfficialIpProfile p,string name,HashSet<string>? flags=null,Func<string,string?>? read=null)
    {
        var defs=p.Parameters.Where(d=>d.Name==name).Select(d=>(P:d,Match:d.Conditions.Count==0?(bool?)true:Eval(dev,string.Join("&",d.Conditions.Select(c=>"("+c+")")),flags,read))).ToArray();
        var specific=defs.Where(x=>x.Match==true&&x.P.Conditions.Count>0).Select(x=>x.P).ToList();
        if(specific.Count>0)return specific;
        return defs.Any(x=>x.Match==null)?[]:defs.Where(x=>x.Match==true).Select(x=>x.P).ToList();
    }
    // Build positive evidence from active pins/modes and the exact IP's semaphore declarations.
    // Unsupported symbols remain unknown, not false; we never activate a mode from a mere name.
    private static HashSet<string> RequestFlags(Stm32OfficialDatabase db,Stm32OfficialDevice dev,Dictionary<string,string> v,string owner,string req)
    {
        var flags=new HashSet<string>(StringComparer.Ordinal);var p=Profile(db,dev,owner);
        var r=Regex.Match(req,@"^((?:USART|UART|LPUART|I2C|SPI)\d+)_(RX|TX)$");
        if(!r.Success||r.Groups[1].Value!=owner)throw Fail("此 DMA 请求的功能模式规则尚未独立核验。");
        var pins=Pins(v).Where(x=>x.Signal.StartsWith(owner+"_",StringComparison.Ordinal)&&dev.Pins.Any(pin=>pin.Name==x.Pin&&pin.Signals.Any(sig=>sig.Name==x.Signal))).ToArray();
        bool serial=owner.StartsWith("USART")||owner.StartsWith("UART")||owner.StartsWith("LPUART");
        var modes=pins.Select(q=>q.Mode).Where(m=>m.Length>0).Distinct().ToArray();
        if(modes.Length!=1)throw Fail("DMA 需要一个明确且完整的外设工作模式。");
        var chosen=modes[0];
        bool? ModeCondition(string expr)
        {
            if(owner.StartsWith("SPI")&&expr=="!I2S$IpNumber_Used"){
                var other="I2S"+owner[3..];
                return !Ips(v).Contains(other)&&!Pins(v).Any(q=>q.Signal.StartsWith(other+"_",StringComparison.Ordinal));
            }
            return Eval(dev,expr);
        }
        var mode=Schema(p).Descendants().Where(e=>e.Name.LocalName=="Mode"&&A(e,"Name")==chosen&&!e.Descendants().Any(q=>q.Name.LocalName=="Mode")).ToList();
        if(mode.Count!=1||mode[0].AncestorsAndSelf().Any(e=>A(e,"RemoveCondition").Length>0&&ModeCondition(A(e,"RemoveCondition"))!=false||Children(e,"Condition").Any(c=>ModeCondition(A(c,"Expression"))!=true)))throw Fail("当前模式或其器件条件未确认。");
        var seen=pins.Select(q=>q.Signal[(owner.Length+1)..]).ToHashSet(StringComparer.Ordinal);
        bool? HasSignals(XElement n)
        {
            if(n.Name.LocalName=="Signal")return seen.Contains(A(n,"Name"));
            if(n.Name.LocalName!="SignalLogicalOp")return null;
            var tests=n.Elements().Select(HasSignals).ToArray();
            return A(n,"Name") switch{"AND"=>tests.Length>0&&tests.All(x=>x==true),"OR"=>tests.Any(x=>x==true),"XOR"=>tests.All(x=>x.HasValue)?tests.Count(x=>x==true)==1:null,_=>null};
        }
        var ops=Children(mode[0],"SignalLogicalOp").ToArray();
        if(ops.Length==0||ops.Any(n=>HasSignals(n)!=true))throw Fail("选中模式所需的实际引脚不完整。");
        foreach(var sem in Children(mode[0],"Semaphore"))flags.Add(sem.Value.Trim().Replace("$IpInstance",owner,StringComparison.Ordinal));
        if(serial){
            if(chosen!="Asynchronous")throw Fail("此串口 DMA 仅支持已确认的异步模式。");
            var dir=r.Groups[2].Value;
            if(!seen.Contains(dir))throw Fail("该串口没有对应收发引脚。");
            if(v.ContainsKey(owner+".Mode.Ext")||v.ContainsKey(owner+".WordLength.Ext"))throw Fail("串口方向/字长受外部表达式约束。");
            string? modeValue=v.GetValueOrDefault(owner+".Mode");
            if(modeValue is not null&&!Regex.IsMatch(modeValue,@"^(?:UART_|USART_)?MODE_(?:TX_RX|"+dir+")$"))throw Fail("串口数据方向不允许此请求。");
            flags.Add("S_"+owner+"_"+dir);
            if(seen.Contains("TX")&&seen.Contains("RX")&&(modeValue is null||modeValue.EndsWith("_TX_RX")))flags.Add("S_"+owner+"_TX_RX");
            string? word=v.GetValueOrDefault(owner+".WordLength");
            if(word is not null&&word is not("WORDLENGTH_8B" or "UART_WORDLENGTH_8B" or "USART_WORDLENGTH_8B"))throw Fail("该 UART 字长的数据对齐尚未核验。");
        }else if(owner.StartsWith("SPI")){
            // The actual RefParameter enumerations carry the word-width and semaphore mapping.
            var widths=p.Parameters.Where(x=>x.Name=="DataSize"&&x.Conditions.Count==0).Select(x=>x.DefaultValue).Distinct().ToArray();
            if(v.ContainsKey(owner+".DataSize.Ext"))throw Fail("不能推测外部表达式定义的 SPI 数据宽度。");
            var width=v.GetValueOrDefault(owner+".DataSize")??(widths.Length==1?widths[0]:null);
            var match=Regex.Match(width??"", @"^SPI_DATASIZE_(\d+)BIT$");
            if(!match.Success||!int.TryParse(match.Groups[1].Value,out int bits)||bits<4||bits>8)throw Fail("当前 SPI 数据宽度的 DMA 联动尚未支持；限明确的 4–8 位模式。");
            if(!p.Parameters.Where(x=>x.Name=="DataSize").SelectMany(x=>x.Choices).Any(c=>c.Value==width))throw Fail("SPI 数据宽度不在器件 XML 内。");
        }
        return flags;
    }
    private static IEnumerable<string> Lanes(Stm32OfficialDevice dev,Stm32OfficialIpProfile p,XElement root,string req,HashSet<string> flags)
    {
        var definitions=Applicable(dev,p,"Instance");if(definitions.Count!=1)throw Fail("此 DMA 通道数量与芯片 Die 条件无法匹配。");
        var options=definitions[0].Choices.Where(c=>Eval(dev,c.Condition,flags)==true).Select(c=>c.Value).ToArray();
        foreach(var leaf in root.Descendants().Where(e=>e.Name.LocalName=="Mode"&&A(e,"Name")==req)){
            var chain=leaf.Ancestors().Where(e=>e.Name.LocalName=="Mode").ToArray();
            if(chain.Length==0||leaf.AncestorsAndSelf().Any(e=>Children(e,"Condition").Any(c=>Eval(dev,A(c,"Expression"),flags)!=true)||A(e,"RemoveCondition").Length>0&&Eval(dev,A(e,"RemoveCondition"),flags)!=false))continue;
            // An unrestricted ADC/timer leaf alone is not sufficient; request family validated before this routine.
            foreach(var pat in A(chain[0],"Name").Split(':')){
                if(options.Contains(pat)){yield return pat;continue;}
                var m=Regex.Match(pat,@"^(DMA\d+_(?:Stream|Channel))\[(\d+)-(\d+)\]$");
                if(!m.Success||!int.TryParse(m.Groups[2].Value,out var a)||!int.TryParse(m.Groups[3].Value,out var b)||b-a>64)continue;
                for(int i=a;i<=b;i++)if(options.Contains(m.Groups[1].Value+i))yield return m.Groups[1].Value+i;
            }
        }
    }
    private static string[] Options(XElement definition,string key)=>Children(definition,"Parameter").Where(e=>A(e,"Name")==key).SelectMany(e=>Children(e,"PossibleValue")).Select(e=>e.Value.Trim()).ToArray();
    private static XElement Definition(XElement root,string request)=>Children(root,"RefMode").FirstOrDefault(e=>A(e,"Name")==request&&A(e,"BaseMode")=="DMA_Request")??throw Fail("该芯片的 DMA XML 未声明此请求。");
    private static string Owner(Dictionary<string,string> v,XElement def)
    {
        var active=Ips(v);var owners=Options(def,"IpInstance").SelectMany(x=>x.Split(':',StringSplitOptions.RemoveEmptyEntries)).Where(active.Contains).ToArray();
        if(owners.Length!=1)throw Fail("请求必须属于一个明确启用的外设实例。");return owners[0];
    }
    private static IReadOnlyList<Stm32OfficialChoice> DmaChoices(Stm32OfficialIpProfile p,XElement def,string name)
    {
        if(name is not("Mode" or "Priority" or "MemInc" or "PeriphInc"))return [];
        var defs=p.Parameters.Where(d=>d.Name==name&&d.Visible&&d.Conditions.Count==0).ToList();
        if(defs.Count!=1)return [];
        var allowed=Options(def,name);
        return defs[0].Choices.Where(c=>c.Condition.Length==0&&(allowed.Length==0||allowed.Contains(c.Value))).ToArray();
    }
    // Projection uses the same request, owner and field constraints as TryApply.
    // Only evaluate the selected schema row; no JVM, hardware, IO updates or speculative engine task.
    public static DmaView DescribeDma(Stm32OfficialDatabase db,Stm32OfficialDevice device,IReadOnlyDictionary<string,string> input,string target)
    {
        var v=new Dictionary<string,string>(input,StringComparer.Ordinal);var fields=new List<DmaField>();string lane="";bool allocated=false;
        var notes=new List<string>();var lanes=new List<string>();bool canAdd=false,canDelete=false;
        string? Can(Stm32OfficialAction a){
            try{Dma(db,device,new Dictionary<string,string>(v,StringComparer.Ordinal),a);return null;}
            catch(Exception ex)when(ex is InvalidDataException or IOException or XmlException or UnauthorizedAccessException or FormatException or OverflowException){return ex.Message;}
        }
        try{
            var list=Requests(v);var req=list.Find(r=>r.Name==target);allocated=req!=null;
            if(req!=null){
                lane=v.GetValueOrDefault(req.Prefix+"Instance","");var registered=v.GetValueOrDefault(req.Prefix+"RequestParameters","").Split(',',StringSplitOptions.RemoveEmptyEntries);
                // Keep every recorded field visible, even when the route or IP metadata can't be derived.
                foreach(var key in registered.Where(k=>k!="Instance").Distinct())fields.Add(new(key,key,v.GetValueOrDefault(req.Prefix+key,""),[],v.GetValueOrDefault(req.Prefix+key,"")));
            }
            var p=Profile(db,device,"DMA");var def=Definition(Schema(p),target);var owner=Owner(v,def);
            if(req is null){var issue=Can(new(K.DmaAdd,target));canAdd=issue is null;if(issue is not null)notes.Add(issue);}
            else{
                for(int i=0;i<fields.Count;i++){
                    var row=fields[i];var parameter=p.Parameters.FirstOrDefault(d=>d.Name==row.Name);
                    var choices=DmaChoices(p,def,row.Name);
                    if(row.Value.Length==0||!choices.Any(c=>c.Value==row.Value)||Can(new(K.DmaParameter,target,row.Name,row.Value,lane)) is not null)choices=[];
                    var labels=p.Parameters.Where(d=>d.Name==row.Name).SelectMany(d=>d.Choices).Where(c=>c.Value==row.Value&&c.Label.Length>0).Select(c=>c.Label).Distinct().ToArray();
                    fields[i]=row with{Label=string.IsNullOrWhiteSpace(parameter?.Label)?row.Name:parameter.Label,Choices=choices,DisplayValue=labels.Length==1?labels[0]:row.Value};
                }
                if(lane.Length>0)lanes.Add(lane);
                var issue=Can(new(K.DmaDelete,target));canDelete=issue is null;if(issue is not null)notes.Add(issue);
                try{
                    foreach(var next in Lanes(device,p,Schema(p),target,RequestFlags(db,device,v,owner,target)).Distinct()){
                        if(next!=lane&&Can(new(K.DmaFlow,target,next)) is null)lanes.Add(next);
                    }
                }catch(InvalidDataException ex){notes.Add(ex.Message);}
            }
        }catch(Exception ex)when(ex is InvalidDataException or IOException or XmlException or UnauthorizedAccessException or FormatException or OverflowException){notes.Add(ex.Message);}
        return new(allocated,lane,canAdd,canDelete,lanes,fields,string.Join("；",notes.Distinct()));
    }
    private static void Dma(Stm32OfficialDatabase db,Stm32OfficialDevice dev,Dictionary<string,string> v,Stm32OfficialAction a)
    {
        var p=Profile(db,dev,"DMA");var root=Schema(p);var list=Requests(v);var req=list.Find(r=>r.Name==a.Target);
        var definition=Definition(root,a.Target);
        string[] RefOptions(string key)=>Options(definition,key);
        var owner=Owner(v,definition);
        if(a.Kind==K.DmaParameter){
            if(req is null)throw Fail("请先添加此 DMA 请求。");
            if(a.Extra.Length>0&&a.Extra!=v.GetValueOrDefault(req.Prefix+"Instance"))throw Fail("参数指定的通道与实际分配不符。");
            if(a.Name is not("Mode" or "Priority" or "MemInc" or "PeriphInc"))throw Fail("该字段与其他路由/控制位关联，暂不支持独立编辑。");
            var actual=v.GetValueOrDefault(req.Prefix+"RequestParameters","").Split(',');
            if(!actual.Contains(a.Name)||!v.ContainsKey(req.Prefix+a.Name))throw Fail("该配置尚未注册此参数。");
            if(!DmaChoices(p,definition,a.Name).Any(c=>c.Value==a.Value))throw Fail("该芯片/请求不允许该 DMA 参数值。");
            v[req.Prefix+a.Name]=a.Value;return;
        }
        if(dev.Entry.Family is not("STM32F1" or "STM32F4" or "STM32G4" or "STM32H7"))throw Fail("此系列的路由持久化格式尚未核验。");
        var flags=RequestFlags(db,dev,v,owner,a.Target);
        var lanes=Lanes(dev,p,root,a.Target,flags).Distinct().ToList();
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

        var parent=Children(root,"RefMode").FirstOrDefault(e=>A(e,"Name")=="DMA_Request")??throw Fail("缺少 DMA_Request 基模式。");
        var keys=Children(parent,"Parameter").Select(e=>A(e,"Name")).ToList();
        var persisted=new List<string>();var fields=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var key in keys){
            if(key is "Request" or "DMA_Handle" or "Channel" or "RequestGeneratorInstance")continue; // driver helper / DMAMUX request are derived, not persisted in the reference IOC.
            if(key is "FIFOThreshold" or "MemBurst" or "PeriphBurst"){
                if(fields.GetValueOrDefault("FIFOMode")!="DMA_FIFOMODE_DISABLE")throw Fail("未知的 FIFO/Burst 组合。");continue;}
            if(key is not("Instance" or "Direction" or "PeriphInc" or "MemInc" or "PeriphDataAlignment" or "MemDataAlignment" or "Mode" or "Priority" or "FIFOMode" or "SignalID" or "Polarity" or "RequestNumber" or "SyncSignalID" or "SyncPolarity" or "SyncEnable" or "EventEnable" or "SyncRequestNumber"))throw Fail("该 DMA 代际使用尚未验证的参数："+key);
            string value;
            if(key=="Instance")value=lane;
            else{
                var defs=p.Parameters.Where(d=>d.Name==key&&d.Visible&&(key=="SyncPolarity"?d.Conditions.SequenceEqual(["SyncEnable=DISABLE"]):d.Conditions.Count==0)).ToList();
                if(defs.Count!=1)throw Fail("无法唯一确定该 UART 的 DMA 默认值："+key);
                var choices=RefOptions(key);value=choices.Length==1?choices[0]:defs[0].DefaultValue;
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
        if(dev.Entry.Family is "STM32F1" or "STM32F4" or "STM32G4" or "STM32H7"&&baseKey=="true:0:0:false:false:true:false:false:false")return "true:0:0:false:false:true:false:true:true";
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
