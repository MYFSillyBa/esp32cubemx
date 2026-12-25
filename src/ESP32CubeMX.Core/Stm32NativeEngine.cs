using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ESP32CubeMX.Core;

/// <summary>Independent editor transaction engine. The installation supplies static catalog files only.
/// No subprocess, vendor UI, Java, network, or unofficial API is called.</summary>
public sealed partial class Stm32NativeEngine(Stm32OfficialDatabase db)
{
    private static readonly StringComparer Eq=StringComparer.OrdinalIgnoreCase;
    private static readonly BoundedCache<string,XDocument> Xml=new(96,StringComparer.OrdinalIgnoreCase);
    private const string LocalLog="SECubemx native C# structural/implemented-rule validation; not an official CubeMX validation or hardware verification.";
    private static InvalidDataException Reject(string reason)=>new(reason);
    private static Stm32OfficialRun Failure(string s)=>new(false,"",LocalLog,[s]);
    private static Stm32PeripheralModeChange Failed(string s)=>new(false,null,LocalLog,[s]);
    private static string Attr(XElement e,string a)=>(string?)e.Attribute(a)??"";
    private static bool Kind(XElement e,string name)=>e.Name.LocalName==name;
    private static string Escape(string s,bool key=false)
    {
        var b=new StringBuilder(s.Length);
        for(int n=0;n<s.Length;n++)
        {
            char c=s[n];
            if(c is '\\' or '=' or ':' || (key && c is ' ' or '#' or '!') || (!key&&n==0&&c==' '))b.Append('\\').Append(c);
            else if(c=='\n')b.Append("\\n");else if(c=='\r')b.Append("\\r");else if(c=='\t')b.Append("\\t");else if(c=='\f')b.Append("\\f");else b.Append(c);
        }
        return b.ToString();
    }
    public static string Serialize(IReadOnlyDictionary<string,string> values)=>"# SECubemx native editor: static STM32 device data, implemented rules only\n"+
        string.Join('\n',values.OrderBy(v=>v.Key,StringComparer.Ordinal).Select(v=>Escape(v.Key,true)+"="+Escape(v.Value)))+"\n";
    private static Dictionary<string,string> Map(string ioc)=>new(Stm32IocDocument.Parse(ioc),StringComparer.Ordinal);
    private static Dictionary<string,string> Pins(string ioc)=>new(Stm32IocDocument.ActivePins(ioc),Eq);
    private static void Index(Dictionary<string,string> v,Dictionary<string,string> pins,HashSet<string> ips)
    {
        // Preserve unknown per-index metadata from imported IOC by identity, not by stale slot.
        // Retain original active ordering and append new objects rather than sorting all old indices.
        void Reindex(string prefix,string countKey,IEnumerable<string> desired,Action<string,int>? place)
        {
            var names=desired.ToHashSet(Eq);
            var indices=new SortedDictionary<int,(string Name,Dictionary<string,string> Fields)>();
            var rx=new Regex("^"+Regex.Escape(prefix)+@"(?<i>\d+)(?<suffix>\..+)?$",RegexOptions.CultureInvariant);
            bool counted=int.TryParse(v.GetValueOrDefault(countKey),out int oldCount)&&oldCount>=0;
            var rows=v.Keys.Select(k=>(Key:k,Match:rx.Match(k))).Where(x=>x.Match.Success).ToArray();
            foreach(var row in rows)
            {
                if(!int.TryParse(row.Match.Groups["i"].Value,out int slot)||slot<0||(counted&&slot>=oldCount))continue;
                var name=v.GetValueOrDefault(prefix+slot);
                if(string.IsNullOrEmpty(name))throw Reject("IOC 索引扩展缺少对应对象："+row.Key);
                if(!indices.TryGetValue(slot,out var state))state=(name,new(StringComparer.Ordinal));
                string suffix=row.Match.Groups["suffix"].Value;
                if(suffix.Length>0)state.Fields[suffix]=v[row.Key];
                indices[slot]=state;
            }
            var order=new List<string>();var meta=new Dictionary<string,Dictionary<string,string>>(Eq);
            foreach(var (_,state) in indices)
            {
                if(!names.Contains(state.Name))
                {
                    if(state.Fields.Keys.Any(k=>k!=".Signal"))throw Reject("无法无损移除带有未知索引扩展的原配置："+state.Name);
                    continue;
                }
                if(meta.ContainsKey(state.Name))throw Reject("IOC 含重复索引对象："+state.Name);
                order.Add(state.Name);meta[state.Name]=state.Fields;
            }
            order.AddRange(names.Where(x=>!meta.ContainsKey(x)).Order(StringComparer.Ordinal));
            foreach(var row in rows)v.Remove(row.Key);
            int i=0;foreach(string name in order)
            {
                string root=prefix+i;v[root]=name;
                if(meta.TryGetValue(name,out var fields))foreach(var (suffix,value) in fields)
                    if(suffix!=".Signal")v[root+suffix]=value;
                place?.Invoke(name,i);i++;
            }
            v[countKey]=i.ToString(CultureInfo.InvariantCulture);
        }
        Reindex("Mcu.Pin","Mcu.PinsNb",pins.Keys,(p,i)=>v[p+".Signal"]=pins[p]);
        Reindex("Mcu.IP","Mcu.IPNb",ips,null);
    }
    private Stm32OfficialDevice Device(Stm32OfficialProject p)
    {
        var d=db.LoadDevice(p.DeviceId);
        if(!Eq.Equals(d.Entry.ReferenceName,p.ReferenceName)||d.Properties.ContainsKey("ImportError"))throw Reject("无法匹配本机数据库中的精确芯片。");
        return d;
    }
    private string Seed(Stm32OfficialProject p,Stm32OfficialDevice d)
    {
        var supplied=Stm32OfficialTrustZone.PrepareInput(p,d,out string? error);
        if(supplied is null)throw Reject(error??"需要选择明确的工程上下文。");
        var e=d.Entry;
        var v=Map(supplied);
        v.TryAdd("File.Version","6");v.TryAdd("Mcu.Name",e.DescriptorName);v.TryAdd("Mcu.UserName",e.ReferenceName);
        v.TryAdd("Mcu.CPN",e.Rpn);v.TryAdd("Mcu.Package",e.Package);v.TryAdd("Mcu.Family",e.Family);
        if(!Stm32IocDocument.MatchesReference(v,e.ReferenceName))throw Reject("原工程型号和设备不匹配。");
        if(v.TryGetValue("Mcu.Package",out var package)&&!Eq.Equals(package,e.Package))throw Reject("原工程封装和设备不匹配。");
        // Imported projects preserve original fields/indexed pins. New projects seed only actual core/system IP declarations.
        if(string.IsNullOrEmpty(p.InitialIoc) && string.IsNullOrEmpty(p.VerifiedIoc) && !v.ContainsKey("Mcu.PinsNb"))
        {
            var pins=new Dictionary<string,string>(Eq);
            var ips=d.Peripherals.Where(ip=>ip.Instance is "RCC" or "SYS" or "NVIC" or "MEMORYMAP"||ip.Instance.StartsWith("CORTEX_",StringComparison.Ordinal)).Select(ip=>ip.Instance).ToHashSet(Eq);
            // Virtual signals are defined by the IP Modes XML rather than physical package pins.
            // Only seed a specific known default mode after the actual XML confirms its declaration.
            void Virtual(string name,string signal,string mode)
            {
                var ip=d.Peripherals.FirstOrDefault(x=>signal.StartsWith(x.Instance+"_",StringComparison.Ordinal));
                if(ip is null)return;
                string local=signal[(ip.Instance.Length+1)..];var profile=db.LoadProfile(ip);
                if(!File.Exists(profile.SourceFile))return;
                var doc=Xml.GetOrAdd(profile.SourceFile,f=>XDocument.Load(f,LoadOptions.None));
                var refs=doc.Descendants().Where(x=>Kind(x,"RefSignal")&&Attr(x,"Name")==local&&Eq.Equals(Attr(x,"Virtual"),"true")).ToArray();
                var leaf=doc.Descendants().Where(x=>Kind(x,"Mode")&&Attr(x,"Name")==mode&&!x.Descendants().Any(e=>Kind(e,"Mode"))&&x.Descendants().Any(e=>Kind(e,"Signal")&&Attr(e,"Name")==local)).ToArray();
                if(refs.Length==1&&leaf.Length==1){pins[name]=signal;v[name+".Mode"]=mode;}
            }
            if(ips.Contains("SYS"))Virtual("VP_SYS_VS_Systick","SYS_VS_Systick","SysTick");
            if(e.ReferenceName is "STM32H723VGTx" or "STM32H743VITx" or "STM32H743VIHx" or "STM32H743ZITx")
                Virtual("VP_MEMORYMAP_VS_MEMORYMAP","MEMORYMAP_VS_MEMORYMAP","CurAppReg");
            if(e.ReferenceName=="STM32F103C8Tx")Virtual("VP_SYS_VS_ND","SYS_VS_ND","No_Debug");
            if(e.ReferenceName=="STM32G474RETx")Virtual("VP_SYS_VS_DBSignals","SYS_VS_DBSignals","DisableDeadBatterySignals");
            Index(v,pins,ips);
            Stm32NativeAuxiliary.SeedNvicDefaults(db,d,v);
        }
        return Serialize(v);
    }
    private sealed class Working
    {
        internal readonly Stm32OfficialProject P;
        internal readonly Stm32OfficialDevice D;
        internal Dictionary<string,string> V;
        internal readonly Dictionary<string,string> Pins;
        internal readonly HashSet<string> Ips;
        internal readonly Dictionary<string,Stm32PeripheralAutoPin> Auto;
        internal Working(Stm32OfficialProject p,Stm32OfficialDevice d,string ioc)
        {
            P=p;D=d;V=Map(ioc);Pins=Stm32NativeEngine.Pins(ioc);
            Ips=Stm32OfficialPeripheralEditing.ActiveInstances(V).ToHashSet(Eq);
            Auto=Stm32OfficialPeripheralEditing.ExistingAutoPins(p,ioc);
            if(string.IsNullOrEmpty(p.InitialIoc))foreach(var (name,signal) in Pins)
                if(name.StartsWith("VP_SYS_",StringComparison.Ordinal)&&V.ContainsKey(name+".Mode"))Auto[name]=new("SYS",name,signal);
        }
        internal bool Locked(string pin)=>Stm32OfficialPinEditing.Locked(P,pin)||Eq.Equals(V.GetValueOrDefault(pin+".Locked"),"true");
        internal bool UserOwned(string pin)=>Locked(pin)||!string.IsNullOrEmpty(V.GetValueOrDefault(pin+".GPIO_Label"));
        internal string Text(){Index(V,Pins,Ips);return Serialize(V);}
        private static bool IsSharedAdc(string signal)=>Regex.IsMatch(signal,@"^ADCx_IN(?:[0-9]|1[0-5])$");
        internal bool OwnsPin(string pin,string instance)=>Pins.TryGetValue(pin,out var signal)&&(signal.StartsWith(instance+"_",StringComparison.OrdinalIgnoreCase)||signal.StartsWith("S_"+instance+"_",StringComparison.OrdinalIgnoreCase)||pin.StartsWith("VP_"+instance+"_",StringComparison.OrdinalIgnoreCase)||
            (IsSharedAdc(signal)&&V.GetValueOrDefault("SH."+signal+".ConfNb")=="1"&&V.GetValueOrDefault("SH."+signal+".0","").StartsWith(instance+"_",StringComparison.Ordinal)));
        internal string ConcreteAdc(string pin)=>Pins.TryGetValue(pin,out var signal)&&IsSharedAdc(signal)&&V.GetValueOrDefault("SH."+signal+".ConfNb")=="1"?V.GetValueOrDefault("SH."+signal+".0","").Split(',')[0]:signal??"";
        internal string ModeOf(string pin)
        {
            if(V.TryGetValue(pin+".Mode",out var mode))return mode;
            var signal=Pins.GetValueOrDefault(pin)??"";
            if((signal.StartsWith("S_",StringComparison.Ordinal)||IsSharedAdc(signal))&&V.GetValueOrDefault("SH."+signal+".ConfNb")=="1"&&V.TryGetValue("SH."+signal+".0",out var row))
                return row.Split(',',2).ElementAtOrDefault(1)??"";
            return "";
        }
        internal void ClearPin(string pin)
        {
            var removed=Pins.GetValueOrDefault(pin);
            Pins.Remove(pin);Auto.Remove(pin);
            if(removed is not null&&(removed.StartsWith("S_",StringComparison.Ordinal)||IsSharedAdc(removed)||SimpleExtiFamily(D)&&TryExtiLine(removed,"GPXTI",out _))&&!Pins.Values.Contains(removed,Eq))
                foreach(string shared in V.Keys.Where(k=>k.StartsWith("SH."+removed+".",StringComparison.Ordinal)).ToArray())V.Remove(shared);
            foreach(string k in V.Keys.Where(k=>k.StartsWith(pin+".",StringComparison.Ordinal)).ToArray())V.Remove(k);
        }
        internal Stm32OfficialPin Pad(string pin)
        {
            var hits=D.Pins.Where(x=>Eq.Equals(x.Name,pin)).ToArray();
            if(hits.Length!=1)throw Reject("设备没有可唯一定位的引脚："+pin);
            return hits[0];
        }
        internal bool PositionFree(Stm32OfficialPin pin)=>pin.IsVirtual||!D.Pins.Any(p=>!p.IsVirtual&&!Eq.Equals(p.Name,pin.Name)&&Eq.Equals(p.Position,pin.Position)&&Pins.ContainsKey(p.Name));
        internal void CheckEditableContext()
        {
            // Security/context-specific dependencies are not yet a complete native rule model.
            if(Stm32OfficialTrustZone.AvailableContexts(D).Count>0||Stm32LpbamClockSnapshot.Read(Text(),D.Entry.ReferenceName).IsMultiConfiguration)
                throw Reject("此工程具有多上下文/TrustZone/LPBAM 约束，原生规则尚不完整；当前保留只读，不修改安全配置。");
        }
        internal void CheckStructure()
        {
            if(!Stm32IocDocument.MatchesReference(V,D.Entry.ReferenceName))throw Reject("芯片身份不匹配。");
            var physical=new HashSet<string>(Eq);var signals=new HashSet<string>(Eq);
            foreach(var (name,signal) in Pins)
            {
                var known=D.Pins.Where(p=>Eq.Equals(p.Name,name)).ToArray();
                // Preserve valid imported virtual/shared records we do not yet understand; never invent new ones.
                if(known.Length!=1)
                {
                    if(name.StartsWith("VP_",StringComparison.Ordinal)||name.StartsWith("SH.",StringComparison.Ordinal))continue;
                    throw Reject("原工程引脚不在精确封装中："+name);
                }
                var pad=known[0];if(pad.IsVirtual)continue;
                if(!physical.Add(pad.Position))throw Reject("两个引脚定义占用同一个封装位置："+pad.Position);
                if(IsSharedAdc(signal)){
                    // Historical ADC1/2 shared analog pads must remain importable unchanged.
                    // Only one concrete ADC owner is editable by our single-channel mode path.
                    if(!int.TryParse(V.GetValueOrDefault("SH."+signal+".ConfNb"),out int n)||n<1||n>3)throw Reject("ADC 共享条目数不完整："+name);
                    for(var i=0;i<n;i++){
                        var row=V.GetValueOrDefault("SH."+signal+"."+i,"").Split(',',2);
                        if(row.Length!=2||!pad.Signals.Any(q=>q.Name==row[0])||!signals.Add(row[0]))throw Reject("ADC 共享条目不完整或重复："+name);
                    }
                    continue;
                }
                if(SimpleExtiFamily(D)&&TryExtiLine(signal,"GPXTI",out _))
                {
                    if(!TryEditableExti(this,pad,signal,out _)||!signals.Add(signal))
                        throw Reject("Invalid or duplicate EXTI line: "+name+" / "+signal);
                    continue;
                }
                if(SimpleExtiFamily(D)&&signal.StartsWith("GPIO_EXTI",StringComparison.Ordinal))
                    throw Reject("Expected a shared EXTI IOC record: "+name+" / "+signal);
                if(signal.StartsWith("GPXTI",StringComparison.Ordinal)||signal.StartsWith("S_",StringComparison.Ordinal))
                {
                    bool any=V.Keys.Any(k=>k.StartsWith("SH."+signal+".",StringComparison.Ordinal));
                    if(!any)throw Reject("共享信号缺少明确 IOC 记录："+signal);
                    continue;
                }
                if(!Stm32OfficialPinEditing.Choices(pad).Any(c=>Eq.Equals(c.Value,signal)))throw Reject("该型号引脚没有此功能："+name+" / "+signal);
                if(!signal.StartsWith("GPIO_",StringComparison.Ordinal)&&!signal.StartsWith("LPGPIO_",StringComparison.Ordinal)&&signal!="EVENTOUT"&&!signals.Add(signal))throw Reject("信号被重复分配："+signal);
            }
        }
    }
    private Working Prepare(Stm32OfficialProject p)
    {
        var d=Device(p);var copy=Stm32OfficialProjectStore.Clone(p);
        if(!string.IsNullOrEmpty(p.VerifiedIoc)&&p.VerifiedFingerprint==Stm32OfficialProjectStore.Fingerprint(p))
        {
            if(!Stm32IocDocument.MatchesReference(Stm32IocDocument.Parse(p.VerifiedIoc),d.Entry.ReferenceName))
                throw Reject("历史快照与当前芯片不匹配。");
            var ctx=Stm32OfficialTrustZone.ReadContext(p.InitialIoc);
            if(ctx is not null&&ctx!=Stm32OfficialTrustZone.ReadContext(p.VerifiedIoc))
                throw Reject("历史快照与原工程上下文不一致。");
            // Historical .stmx may have empty InitialIoc and actions already applied by
            // the old official engine. Reuse its exact saved state as imported evidence.
            copy.InitialIoc=p.VerifiedIoc;copy.Actions.Clear();
        }
        var seed=Seed(copy,d);
        return new Working(copy,d,seed);
    }
    private static void Set(Working w,string key,string value)
    {w.V.Remove(key+".Ext");w.V[key]=value;}
    private static void AddIpParameter(Working w,string instance,string name)
    {
        var key=instance+".IPParameters";var list=(w.V.GetValueOrDefault(key)??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).ToHashSet(Eq);
        list.Add(name);w.V[key]=string.Join(',',list.Order(StringComparer.Ordinal));
    }
    private void Apply(Working w,Stm32OfficialAction a)
    {
        w.CheckEditableContext();
        // Native shared transaction module checks the actual selected modes/IRQ/DMA data.
        if(a.Kind!=Stm32OfficialActionKind.IpParameter||!Eq.Equals(a.Target,"RCC"))
        {
            _=w.Text();
            if(Stm32NativeAuxiliary.TryApply(db,w.D,w.V,a,out var error))
            {
                if(error is not null)throw Reject(error);
                w.Ips.Clear();w.Ips.UnionWith(Stm32OfficialPeripheralEditing.ActiveInstances(w.V));
                return;
            }
        }
        switch(a.Kind)
        {
            case Stm32OfficialActionKind.Pin:
            {
                var pad=w.Pad(a.Target);
                if(!pad.IsIo||pad.IsVirtual||!w.PositionFree(pad))throw Reject("引脚不属于唯一可配置物理 I/O："+a.Target);
                var current=w.Pins.GetValueOrDefault(pad.Name)??"";
                bool simpleExti=TryEditableExti(w,pad,current,out var visibleExti);
                if(simpleExti&&Eq.Equals(visibleExti,a.Name))return;
                if(w.Locked(pad.Name)&&!Eq.Equals(current,a.Name))throw Reject("引脚已锁定："+pad.Name);
                if(Eq.Equals(current,a.Name))return;
                if(current.StartsWith("S_",StringComparison.Ordinal)||current.StartsWith("ADCx_IN",StringComparison.Ordinal)||(current.StartsWith("GPXTI",StringComparison.Ordinal)&&!simpleExti)||w.V.ContainsKey(pad.Name+".Mode"))throw Reject("该引脚关联已启用模式或共享功能；请先在对应外设配置中关闭/重新分配模式。");
                if(a.Name.Length==0){w.ClearPin(pad.Name);return;}
                if(!string.IsNullOrEmpty(pad.Variant))throw Reject("该引脚需尚未实现的系统复用条件："+pad.Variant);
                var pick=Stm32OfficialPinEditing.Choices(pad).FirstOrDefault(c=>Eq.Equals(c.Value,a.Name));
                if(pick is null)throw Reject("引脚/信号不在设备 XML 中："+pad.Name+" / "+a.Name);
                if(pick.Value.StartsWith("ADCx_IN",StringComparison.Ordinal)||Regex.IsMatch(pick.Value,@"^ADC1_IN\d+$")&&w.D.Peripherals.Any(i=>Stm32NativeAdc.Supports(w.D,i)))throw Reject("请从 ADC1 工作模式分配单通道，避免孤立模拟引脚。");
                if(pick.Value.StartsWith("GPIO_EXTI",StringComparison.Ordinal))
                {
                    SetSimpleExti(w,pad,pick);
                    return;
                }
                var serialMux=Regex.Match(pick.Value,@"^(SPI|I2S)(\d+)_",RegexOptions.IgnoreCase);
                if(serialMux.Success)
                {
                    string counterpart=(Eq.Equals(serialMux.Groups[1].Value,"SPI")?"I2S":"SPI")+serialMux.Groups[2].Value;
                    if(w.D.Peripherals.Any(i=>Eq.Equals(i.Instance,counterpart))&&
                        (w.Ips.Contains(counterpart)||w.Pins.Values.Any(v=>v.StartsWith(counterpart+"_",StringComparison.OrdinalIgnoreCase))))
                        throw Reject("SPI/I2S 同编号硬件已被占用："+counterpart);
                }
                // The F1 classic shared resource also applies to individual manual pin assignments.
                if(w.D.Entry.Family=="STM32F1")
                {
                    bool can=Regex.IsMatch(pick.Value,@"^CAN\d*_",RegexOptions.IgnoreCase);
                    bool usb=Regex.IsMatch(pick.Value,@"^USB\w*_",RegexOptions.IgnoreCase);
                    if((can&&w.Ips.Any(i=>i.StartsWith("USB",StringComparison.OrdinalIgnoreCase)))||
                       (usb&&w.Ips.Any(i=>i.StartsWith("CAN",StringComparison.OrdinalIgnoreCase))))
                        throw Reject("F1 USB/CAN 共享硬件上下文冲突。");
                }

                if(!Stm32NativeModeRules.IsDefaultF1Route(db,w.D,pad.Name,pick.Value))throw Reject("F1 非默认整组重映射尚未实现，原工程不变。");
                if(Stm32OfficialPinEditing.OwnerOf(w.Pins,pad.Name,pick) is string other)throw Reject("信号已分配："+other);
                w.ClearPin(pad.Name);w.Pins[pad.Name]=pick.Value;
                if(pick.Family=="GPIO")w.Ips.Add("GPIO");else if(w.D.Peripherals.FirstOrDefault(p=>pick.Value.StartsWith(p.Instance+"_",StringComparison.OrdinalIgnoreCase)) is {} ip)w.Ips.Add(ip.Instance);
                return;
            }
            case Stm32OfficialActionKind.GpioParameter:
            {
                var pin=w.Pad(a.Target);
                if(!w.Pins.TryGetValue(pin.Name,out var signal))throw Reject("不能设置未分配引脚的参数。");
                if(TryEditableExti(w,pin,signal,out var visibleExti))signal=visibleExti;
                if(a.Name=="GPIO_Label")
                { if(!Stm32OfficialPinEditing.ValidLabel(a.Value))throw Reject("标签必须为合法 C 标识符。"); }
                else
                {
                    var gpio=w.D.Peripherals.FirstOrDefault(p=>p.Name is "GPIO" or "GPIO_EXT" or "LPGPIO")??throw Reject("设备没有 GPIO 模式元数据。");
                    var pick=Stm32NativeModeRules.ResolveGpioChoice(db,w.D,Stm32OfficialPinEditing.Choices(pin,signal).First(c=>Eq.Equals(c.Value,signal)),w.ModeOf(pin.Name));
                    var field=Stm32PinGpioFields.For(db.LoadProfile(gpio),pick).FirstOrDefault(f=>Eq.Equals(f.Parameter.Name,a.Name));
                    if(field is null||!field.Choices.Any(c=>Eq.Equals(c.Value,a.Value)&&string.IsNullOrEmpty(c.Condition)))throw Reject("此 GPIO 参数/条件值尚未实现原生确认："+a.Name);
                }
                Set(w,pin.Name+"."+a.Name,a.Value);
                var key=pin.Name+".GPIOParameters";
                var fields=(w.V.GetValueOrDefault(key)??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).ToHashSet(Eq);
                fields.Add(a.Name);w.V[key]=string.Join(',',fields.Order(StringComparer.Ordinal));w.Auto.Remove(pin.Name);return;
            }
            case Stm32OfficialActionKind.Mode:
                ChangeMode(w,a.Target,null,a.Name);return;
            case Stm32OfficialActionKind.ModeReset:
                ChangeMode(w,a.Target,null,null,a.Name);return;
            case Stm32OfficialActionKind.Clock:
            case Stm32OfficialActionKind.ClockResolve:
                w.V=Map(Stm32NativeClock.ApplyAction(db,w.D,w.Text(),a));return;
            case Stm32OfficialActionKind.IpParameter:
            {
                var ip=w.D.Peripherals.FirstOrDefault(p=>Eq.Equals(p.Instance,a.Target))??throw Reject("外设不存在。");
                if(Eq.Equals(ip.Instance,"RCC")){w.V=Map(Stm32NativeClock.ApplyAction(db,w.D,w.Text(),a));return;}
                if(!w.Pins.Any(p=>w.OwnsPin(p.Key,ip.Instance))&&!w.Ips.Contains(ip.Instance))throw Reject("请先启用对应外设模式。");
                var profile=db.LoadProfile(ip);
                var modeNames=w.Pins.Where(p=>w.OwnsPin(p.Key,ip.Instance)).Select(p=>w.ModeOf(p.Key)).Where(x=>x.Length>0).ToHashSet(Eq);
                var param=profile.Parameters.FirstOrDefault(p=>Eq.Equals(p.Name,a.Name))??throw Reject("外设无此参数。");
                // Delay coupled parameters until the relevant constraints are implemented.
                if(!param.Visible||param.Conditions.Count>0||(!modeNames.Any()&&!Eq.Equals(ip.Instance,"SYS")))throw Reject("该参数包含未实现的模式/条件依赖。");
                if(param.Choices.Count>0)
                {
                    if(!param.Choices.Any(c=>c.Value==a.Value&&string.IsNullOrWhiteSpace(c.Condition)))throw Reject("参数值不是可确认的无条件选项。");
                }
                else if(!decimal.TryParse(a.Value,NumberStyles.Number,CultureInfo.InvariantCulture,out decimal n)||
                    !decimal.TryParse(param.Minimum,NumberStyles.Number,CultureInfo.InvariantCulture,out decimal min)||
                    !decimal.TryParse(param.Maximum,NumberStyles.Number,CultureInfo.InvariantCulture,out decimal max)||n<min||n>max)
                    throw Reject("参数还没有完整的原生数值范围或超出声明范围。");
                // Constrained/ref-mode-dependent parameter implementations are intentionally conservative.
                bool declared=profile.Modes.Where(m=>modeNames.Contains(m.Name)).Any(m=>m.Parameters.Contains(param.Name,Eq));
                if(!declared)throw Reject("未确认该参数属于当前有效模式。");
                Set(w,ip.Instance+"."+param.Name,a.Value);AddIpParameter(w,ip.Instance,param.Name);return;
            }
            default: throw Reject("原生引擎暂未支持此事务："+a.Kind+"，没有修改工程。");
        }
    }
    private static readonly Dictionary<string,HashSet<string>> KnownModes=new(Eq)
    {
        ["USART"]=new(Eq){"Asynchronous"},["UART"]=new(Eq){"Asynchronous"},["LPUART"]=new(Eq){"Asynchronous"},
        ["SPI"]=new(Eq){"Full_Duplex_Master"},["I2C"]=new(Eq){"I2C"},["FDCAN"]=new(Eq){"FDCAN_Activate"},
        ["DEBUG"]=new(Eq){"Serial_Wire"},["SYS"]=new(Eq){"Serial_Wire","SysTick"},
        ["RCC"]=new(Eq){"HSE-External-Clock-Source","HSE-External-Oscillator","LSE-External-Clock-Source","LSE-External-Oscillator"}
    };
    private sealed record Rule(string Group,string Mode,string[] Signals,bool[] Virtual,string?[] Shared);
    private static bool Timer2Subset(Working w,Stm32OfficialIp ip)
    {
        if(ip.Instance!="TIM2"||ip.Name is not ("TIM1_8" or "TIM1_8H7"))return false;
        if(ip.Version is not ("gptimer2_v2_x_Cube" or "gptimer2_v3_x_Cube"))return false;
        // Conditions evaluated for these exact installed XML revisions and the explicit two-mode subset.
        // Refuse imported/advanced timer setups, timebase users, external trigger paths and custom sharing.
        if(w.Pins.Any(p=>p.Key.StartsWith("VP_SYS_",StringComparison.Ordinal)&&p.Value.Contains("tim2",StringComparison.OrdinalIgnoreCase)))return false;
        if(w.Pins.Any(p=>w.OwnsPin(p.Key,"TIM2")&&w.ModeOf(p.Key) is not ("Internal" or "PWM Generation1 CH1")))return false;
        if(w.Ips.Contains("TIM2")&&!w.Pins.Any(p=>w.OwnsPin(p.Key,"TIM2")))return false;
        if(w.V.Keys.Any(k=>k.StartsWith("SH.S_TIM2_",StringComparison.Ordinal)&&!k.StartsWith("SH.S_TIM2_CH1_ETR.",StringComparison.Ordinal)))return false;
        return true;
    }
    private static readonly HashSet<string> TimerConditionSet=new(StringComparer.Ordinal)
    {
        "!(Semaphore_SMC_Clock$IpInstance)","!Semaphore_Encoder_Interface$IpInstance","!Semaphore_SMC_Clock$IpInstance","!SYS_$IpInstance","!SYS_M4_$IpInstance",
        "!(Semaphore_ClockTriggerSourceOnTI1$IpInstance)&!(($IpNumber=2)&(Semaphore_ETRpinUsed$IpInstance)) &!Semaphore_XOR_Activatedd$IpInstance",
        "((!(Semaphore_Multi_Channels$IpInstance+Semaphore_One_Pulse_Generation2$IpInstance) & !(($IpNumber=10)|($IpNumber=11)|($IpNumber=13)|($IpNumber=14)|($IpNumber=16)|($IpNumber=17))) | (Semaphore_Activated$IpInstance & (($IpNumber=10)|($IpNumber=11)|($IpNumber=13)|($IpNumber=14)|($IpNumber=16)|($IpNumber=17))))"
    };
    private static bool TimerRemoveKnownFalse(string expression)=>
        Regex.IsMatch(expression,@"^\(\$IpNumber=\d+\)(?:\|\(\$IpNumber=\d+\))*$")&&!Regex.IsMatch(expression,@"\$IpNumber=2\)");

    private bool Adc1SingleSubset(Working w,Stm32OfficialIp ip)
    {
        if(!Stm32NativeAdc.Supports(w.D,ip)||!Stm32NativeAdc.CanBuildSingle(w.V)||w.Ips.Any(i=>Regex.IsMatch(i,@"^ADC[2-9]\d*$")))return false;
        var own=w.Pins.Where(q=>w.OwnsPin(q.Key,ip.Instance)).ToArray();
        if(own.Length==0)return !w.Ips.Contains(ip.Instance)&&Stm32NativeAdc.HasOnlyIndependentSettings(db.LoadProfile(ip),w.V);
        if(own.Length!=1)return false;
        string mode=w.ModeOf(own[0].Key);
        return Stm32NativeAdc.IsMode(mode)&&w.ConcreteAdc(own[0].Key)=="ADC1_"+mode&&Stm32NativeAdc.RecordedSingle(db.LoadProfile(ip),mode,w.V);
    }

    private Rule Inspect(Working w,Stm32OfficialIp ip,string mode,string? group)
    {
        bool timer=Timer2Subset(w,ip)&&mode is ("Internal" or "PWM Generation1 CH1");
        bool adc=Adc1SingleSubset(w,ip)&&Stm32NativeAdc.IsMode(mode);
        if(!adc&&!timer&&!Stm32NativeModeRules.ExpandedModes(ip).Contains(mode,Eq)&&(!KnownModes.TryGetValue(ip.Name,out var whitelist)||!whitelist.Contains(mode)))throw Reject("该外设模式的原生约束尚未完整实现："+ip.Instance+" / "+mode);
        var profile=db.LoadProfile(ip);
        if(!File.Exists(profile.SourceFile)||!Stm32OfficialPeripheralEditing.Modes(db,ip).Contains(mode,Eq))throw Reject("设备 XML 无此工作模式："+mode);
        var x=Xml.GetOrAdd(profile.SourceFile,f=>XDocument.Load(f,LoadOptions.None));
        bool? Predicate(string expression)
        {
            if(timer&&TimerRemoveKnownFalse(expression))return false;
            if(timer&&TimerConditionSet.Contains(expression))return true;
            return Stm32NativeModeRules.Evaluate(w.D,ip,w.Ips,w.Pins,expression);
        }
        var leaf=Stm32NativeModeRules.SelectLeaf(x,mode,Predicate);
        if(leaf.Descendants().Any(e=>(!ReferenceEquals(e.Parent,leaf)&&(Kind(e,"Condition")||Kind(e,"RemoveCondition")))||Attr(e,"Condition").Length>0||Attr(e,"RemoveCondition").Length>0))
            throw Reject("未实现的模式内部条件："+mode);

        // USB_OR_CAN semaphore is referenced by other IPs; do not start a CAN mode alongside
        // imported USB/CAN combination whose cross-IP constraints cannot yet be proven.
        if(ip.Name is ("FDCAN" or "CAN")&&w.Ips.Any(i=>i.StartsWith("USB",StringComparison.OrdinalIgnoreCase)))throw Reject("USB/CAN 联合配置的原生约束尚未完整实现。");
        var groupName=leaf.Ancestors().FirstOrDefault(e=>Kind(e,"Mode")) is {} outer?Attr(outer,"Name"):mode;
        var raw=Stm32NativeModeRules.MandatorySignals(leaf);
        var virtuals=new List<bool>();var full=new List<string>();var shareds=new List<string?>();
        foreach(string local in raw)
        {
            var refs=x.Descendants().Where(e=>Kind(e,"RefSignal")&&Eq.Equals(Attr(e,"Name"),local)).ToArray();
            if(refs.Length!=1||refs[0].Attributes().Any(a=>a.Name.LocalName=="Condition")||refs[0].Descendants().Any(e=>Kind(e,"Condition")))
                throw Reject("信号具有未实现的条件约束："+local);
            var shared=Attr(refs[0],"ExclusiveGroupName");var otherShared=Attr(refs[0],"ShareableGroupName");
            string? groupSignal=null;
            if(shared.Length>0||otherShared.Length>0)
            {
                if(timer&&mode=="PWM Generation1 CH1"&&local=="CH1"&&shared=="S_TIM2_CH1_ETR:TIM2")groupSignal="S_TIM2_CH1_ETR";
                else if(adc&&local==mode&&shared.Length==0&&otherShared.Split(':')[0]=="ADCx_"+local)groupSignal="ADCx_"+local;
                else throw Reject("信号共享逻辑尚未实现："+local);
            }
            shareds.Add(groupSignal);virtuals.Add(Eq.Equals(Attr(refs[0],"Virtual"),"true"));full.Add(ip.Instance+"_"+local);
        }
        return new(group??groupName,mode,full.ToArray(),virtuals.ToArray(),shareds.ToArray());
    }
    private void ChangeMode(Working w,string instance,string? group,string? mode,string? resetOnly=null)
    {
        var ip=w.D.Peripherals.FirstOrDefault(i=>Eq.Equals(i.Instance,instance))??throw Reject("设备无此外设："+instance);instance=ip.Instance;
        if(group is null&&ip.Name is "RCC" or "SYS" or "DEBUG"&&mode is not null)
        {
            var groups=Stm32OfficialSystemModes.Groups(w.D,db.LoadProfile(ip)).Where(g=>g.Options.Any(o=>Eq.Equals(o.Name,mode))).ToArray();
            if(groups.Length!=1)throw Reject("系统模式必须定位到唯一的 XML 模式组。");
            group=groups[0].Name;
        }
        if(group is null&&ip.Name is "RCC" or "SYS" or "DEBUG"&&mode is null)
            throw Reject("系统外设必须从具体模式组关闭，避免影响其他系统功能。");
        var existing=w.Pins.Where(x=>w.OwnsPin(x.Key,instance)&&w.ModeOf(x.Key).Length>0).ToArray();
        var allowedOld=new HashSet<string>(Eq);bool adc=Adc1SingleSubset(w,ip);
        if(group is not null)
        {
            var g=Stm32OfficialSystemModes.Groups(w.D,db.LoadProfile(ip)).FirstOrDefault(x=>Eq.Equals(x.Name,group))??throw Reject("设备没有该模式组。");
            if(string.IsNullOrEmpty(mode)&&!g.AllowDisable&&resetOnly is null)throw Reject("此系统组必须保留一个选择。");
            if(mode is not null&&!g.Options.Any(o=>Eq.Equals(o.Name,mode)))throw Reject("模式不属于所选系统组。");
            allowedOld.UnionWith(g.Options.Select(x=>x.Name));
        }
        else
        {
            if(adc)allowedOld.UnionWith(existing.Select(p=>w.ModeOf(p.Key)));
            else if(Timer2Subset(w,ip))
            {
                if(mode=="Internal"||resetOnly=="Internal")allowedOld.Add("Internal");
                else if(mode=="PWM Generation1 CH1"||resetOnly=="PWM Generation1 CH1")allowedOld.Add("PWM Generation1 CH1");
                else allowedOld.UnionWith(["Internal","PWM Generation1 CH1"]);
            }
            else {if(KnownModes.TryGetValue(ip.Name,out var set))allowedOld.UnionWith(set);allowedOld.UnionWith(Stm32NativeModeRules.ExpandedModes(ip));}
            if(group is null&&Eq.Equals(ip.Instance,"RCC")&&mode is not null)
            {
                string clock=mode.StartsWith("HSE",StringComparison.Ordinal)?"HSE":mode.StartsWith("LSE",StringComparison.Ordinal)?"LSE":"";
                if(clock.Length==0)throw Reject("RCC 模式尚未实现。");
                allowedOld.RemoveWhere(x=>!x.StartsWith(clock,StringComparison.Ordinal));
            }
        }
        if(resetOnly is not null){if(!allowedOld.Contains(resetOnly))throw Reject("此模式重置尚未实现。");allowedOld.IntersectWith([resetOnly]);}
        Rule? rule=mode is null?null:Inspect(w,ip,mode,group);
        var selectedProfile=db.LoadProfile(ip);
        var oldModes=existing.Where(p=>allowedOld.Contains(w.ModeOf(p.Key))).Select(p=>w.ModeOf(p.Key)).Distinct(Eq).ToArray();
        if(oldModes.Length>1&&Stm32NativeModeRules.ExpandedModes(ip).Count>0)throw Reject("同一外设主模式组含多个历史模式，保留原工程。");
        var oldFixed=oldModes.Length==1?Stm32NativeModeRules.FixedSettings(selectedProfile,oldModes[0]):new Dictionary<string,string>(Eq);
        var newFixed=mode is null?new Dictionary<string,string>(Eq):Stm32NativeModeRules.FixedSettings(selectedProfile,mode);
        bool switching=oldModes.Any(m=>!Eq.Equals(m,mode));
        if((switching||oldModes.Length==0)&&(newFixed.Count>0||oldFixed.Count>0))
        {
            // Preserve only individually proven neutral parameters across supported mode changes,
            // including disable/re-enable. Other explicit fields are kept in the original active
            // project instead of stranding them in an inactive instance that cannot be reopened.
            var fields=(w.V.GetValueOrDefault(instance+".IPParameters")??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                .Where(k=>!oldFixed.ContainsKey(k)&&!newFixed.ContainsKey(k)).ToArray();
            if(fields.Length>0)
            {
                var proposed=new Dictionary<string,string>(w.V,StringComparer.Ordinal);
                foreach(var (field,value) in newFixed){proposed.Remove(instance+"."+field+".Ext");proposed[instance+"."+field]=value;}
                string? destination=mode??oldModes.SingleOrDefault();
                if(destination is null)throw Reject("无法确认已有外设参数的模式。");
                var rows=Stm32PeripheralParameters.Project(w.D,selectedProfile,[destination],proposed,[]);
                foreach(var field in fields)
                {
                    bool neutral=ip.Name switch{
                        "SPI"=>field is "DataSize" or "CLKPolarity" or "CLKPhase" or "FirstBit",
                        "USART"=>field is "BaudRate" or "WordLength" or "Parity" or "StopBits" or "OverSampling",
                        _=>false};
                    var row=rows.SingleOrDefault(x=>Eq.Equals(x.Parameter.Name,field));
                    if(!neutral||row is null||!proposed.TryGetValue(instance+"."+field,out var value)||
                        !Stm32PeripheralParameters.Valid(row,value,out _))
                        throw Reject("该模式切换无法证明已有自定义参数仍有效，原工程不变："+field);
                }
            }
        }

        foreach(var field in oldFixed.Keys.Concat(newFixed.Keys).Distinct(Eq))
        {
            string key=instance+"."+field;
            foreach(string stored in new[]{key,key+".Ext"})
                if(w.V.TryGetValue(stored,out var value)&&
                    !(oldFixed.TryGetValue(field,out var priorValue)&&Eq.Equals(value,priorValue))&&
                    !(newFixed.TryGetValue(field,out var newValue)&&Eq.Equals(value,newValue)))
                    throw Reject("不能覆盖不一致的固定模式参数："+stored);
        }

        if(rule is null&&!adc&&!KnownModes.ContainsKey(ip.Name)&&Stm32NativeModeRules.ExpandedModes(ip).Count==0&&!Timer2Subset(w,ip))throw Reject("不能关闭尚未解析的外设："+instance);
        if(rule is null&&existing.Length==0&&w.Ips.Contains(instance))throw Reject("无法确认无引脚/共享模式的归属，保留原外设："+instance);
        if(rule is null&&existing.Length>0&&!existing.Any(p=>allowedOld.Contains(w.ModeOf(p.Key))))
            throw Reject("当前模式来自尚未支持的配置，不能安全移除。");
        if(group is null&&instance!="RCC"&&!Timer2Subset(w,ip)&&existing.Any(p=>!allowedOld.Contains(w.ModeOf(p.Key))))
            throw Reject("该外设还有未知原生模式，不能安全改变。");
        if(existing.Any(p=>allowedOld.Contains(w.ModeOf(p.Key))&&(mode is null||!Eq.Equals(w.ModeOf(p.Key),mode))))
        {
            bool dma=w.V.Any(k=>k.Key.StartsWith("Dma.",StringComparison.OrdinalIgnoreCase)&&(k.Key.Contains(instance+"_",StringComparison.OrdinalIgnoreCase)||k.Value.StartsWith(instance+"_",StringComparison.OrdinalIgnoreCase)||k.Key.StartsWith("Dma."+instance+".",StringComparison.OrdinalIgnoreCase)||Eq.Equals(k.Value,instance)));
            // SYS debug does not own the independent SysTick IRQ. ADC's shared vector may not
            // carry its instance number, so guard the exact ADC vector namespace as well.
            bool irq=ip.Name is not ("SYS" or "RCC" or "DEBUG")&&w.V.Any(k=>(k.Key.StartsWith("NVIC."+instance+"_",StringComparison.OrdinalIgnoreCase)||(adc&&k.Key.StartsWith("NVIC.ADC",StringComparison.OrdinalIgnoreCase)))&&k.Value.StartsWith("true:",StringComparison.OrdinalIgnoreCase));
            if(dma||irq)throw Reject("请先关闭该外设已经启用的 DMA/NVIC 请求，以免留下孤立配置。");
        }
        foreach(var prior in existing.Where(p=>allowedOld.Contains(w.ModeOf(p.Key))).ToArray())
        {
            if(mode is not null&&Eq.Equals(w.ModeOf(prior.Key),mode))continue;
            if(w.UserOwned(prior.Key)||!w.Auto.TryGetValue(prior.Key,out var owned)||!Eq.Equals(owned.Instance,instance))
                throw Reject("原有用户配置或锁定引脚不能自动移除："+prior.Key);
            w.ClearPin(prior.Key);
        }
        if(rule is null)
        {
            foreach(var field in oldFixed.Keys)
            {
                w.V.Remove(instance+"."+field);w.V.Remove(instance+"."+field+".Ext");
                var key=instance+".IPParameters";
                var keep=(w.V.GetValueOrDefault(key)??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Where(x=>!Eq.Equals(x,field)).ToArray();
                if(keep.Length==0)w.V.Remove(key);else w.V[key]=string.Join(',',keep);
            }
            if(Timer2Subset(w,ip)&&allowedOld.Contains("PWM Generation1 CH1"))
            {
                w.V.Remove("TIM2.Channel-PWM Generation1 CH1");
                var fields=(w.V.GetValueOrDefault("TIM2.IPParameters")??"").Split(',',StringSplitOptions.RemoveEmptyEntries).Where(x=>x!="Channel-PWM Generation1 CH1").ToArray();
                w.V["TIM2.IPParameters"]=string.Join(',',fields);
            }
            if(adc)Stm32NativeAdc.ClearRegular(w.V);
            if(!w.Pins.Any(p=>w.OwnsPin(p.Key,instance))&&!(instance is "SYS" or "RCC" or "NVIC"))w.Ips.Remove(instance);
            return;
        }
        // Ordered DFS over actual chip data, preserving assigned/manual/locked positions and all other modes.
        var assignments=new List<(string Pin,string Signal)>();
        bool Route(int n)
        {
            if(n==rule.Signals.Length)return true;
            string signal=rule.Signals[n];string stored=rule.Shared[n]??signal;
            var existingSignal=w.Pins.FirstOrDefault(p=>Eq.Equals(p.Value,stored));
            if(existingSignal.Key is not null)
            {
                if(!rule.Virtual[n]&&!Stm32NativeModeRules.IsDefaultF1Route(db,w.D,existingSignal.Key,signal))return false;
                var oldMode=w.ModeOf(existingSignal.Key);
                if(oldMode?.Length>0&&!Eq.Equals(oldMode,mode))return false;
                assignments.Add((existingSignal.Key,signal));if(Route(n+1))return true;assignments.RemoveAt(assignments.Count-1);return false;
            }
            if(rule.Virtual[n])
            {
                string vpin="VP_"+signal;
                if(w.Pins.ContainsKey(vpin)||w.Locked(vpin))return false;
                assignments.Add((vpin,signal));if(Route(n+1))return true;assignments.RemoveAt(assignments.Count-1);return false;
            }
            var candidates=w.D.Pins.Where(p=>p.IsVirtual==rule.Virtual[n]&&(p.IsVirtual||p.IsIo)&&p.Variant.Length==0&&!w.Pins.ContainsKey(p.Name)&&!w.Locked(p.Name)&&w.PositionFree(p)&&p.Signals.Any(s=>Eq.Equals(s.Name,signal))&&Stm32NativeModeRules.IsDefaultF1Route(db,w.D,p.Name,signal))
                .OrderBy(p=>PinPriority(w.D.Entry.ReferenceName,instance,signal,p.Name)).ThenBy(p=>p.Name,StringComparer.Ordinal);
            foreach(var pin in candidates)
            {
                bool duplicate=assignments.Any(a=>Eq.Equals(a.Pin,pin.Name)||(!a.Pin.StartsWith("VP_",StringComparison.Ordinal)&&!pin.IsVirtual&&Eq.Equals(w.Pad(a.Pin).Position,pin.Position)));
                if(duplicate)continue;
                assignments.Add((pin.Name,signal));if(Route(n+1))return true;assignments.RemoveAt(assignments.Count-1);
            }
            return false;
        }
        if(!Route(0))throw Reject("没有满足实际封装、已用引脚和锁定约束的完整路由；原工程不变。");
        foreach(var (pin,signal) in assignments)
        {
            string? shared=rule.Shared[Array.IndexOf(rule.Signals,signal)];string stored=shared??signal;
            if(!w.Pins.ContainsKey(pin)){w.Pins[pin]=stored;w.Auto[pin]=new(instance,pin,stored);}
            if(shared is not null)
            {
                if(w.V.TryGetValue("SH."+shared+".ConfNb",out var count)&&count!="1")throw Reject("拒绝覆盖多信号共享组。");
                w.V["SH."+shared+".0"]=signal+","+mode;
                w.V["SH."+shared+".ConfNb"]="1";w.V.Remove(pin+".Mode");
                if(instance=="TIM2"&&shared=="S_TIM2_CH1_ETR"){Set(w,"TIM2.Channel-PWM Generation1 CH1","TIM_CHANNEL_1");AddIpParameter(w,"TIM2","Channel-PWM Generation1 CH1");}
            }
            else Set(w,pin+".Mode",mode!);
        }
        if(adc)Stm32NativeAdc.SeedRegular(db.LoadProfile(ip),mode!,w.V);
        foreach(var (field,value) in newFixed){Set(w,instance+"."+field,value);AddIpParameter(w,instance,field);}
        w.Ips.Add(instance);
    }
    private static int PinPriority(string reference,string instance,string signal,string pin)
    {
        // These specific tested defaults are routing priorities, not global rules. Other variants use deterministic legal search.
        string preferred="";
        if(signal=="TIM2_CH1")preferred="PA0";
        else if(reference is "STM32F407VGTx" or "STM32F407ZGTx" or "STM32F103C8Tx")
            preferred=signal switch{"USART1_TX"=>"PA9","USART1_RX"=>"PA10","USART2_TX"=>"PA2","USART2_RX"=>"PA3","SPI1_SCK"=>"PA5","SPI1_MISO"=>"PA6","SPI1_MOSI"=>"PA7","I2C1_SCL"=>"PB6","I2C1_SDA"=>"PB7",_=>""};
        else if(reference=="STM32H743ZITx")
            preferred=signal switch{"USART1_TX"=>"PB6","USART1_RX"=>"PB7","USART2_TX"=>"PD5","USART2_RX"=>"PD6","I2C1_SCL"=>"PB8","I2C1_SDA"=>"PB9",_=>""};
        else if(reference=="STM32G474RETx")
            preferred=signal switch{"USART1_TX"=>"PC4","USART1_RX"=>"PC5","SPI1_SCK"=>"PA5","SPI1_MISO"=>"PA6","SPI1_MOSI"=>"PA7","I2C1_SCL"=>"PA13","I2C1_SDA"=>"PA14",_=>""};
        else if(reference=="STM32H723VGTx")
            preferred=signal switch{"FDCAN1_RX"=>"PA11","FDCAN1_TX"=>"PA12","FDCAN2_RX"=>"PB12","FDCAN2_TX"=>"PB13",_=>""};
        return preferred.Length>0&&(Eq.Equals(pin,preferred)||pin.StartsWith(preferred+" ",StringComparison.Ordinal)||pin.StartsWith(preferred+"-",StringComparison.Ordinal))?0:1;
    }

    private static Stm32OfficialProject Adopt(Working w,string ioc)
    {
        ioc=Serialize(Map(ioc));
        var p=w.P; p.InitialIoc=ioc;p.Actions.Clear();p.VerifiedIoc=ioc;p.ValidationSource="Native";
        p.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(p);
        p.AutomaticPeripheralPins=w.Auto.Values.Where(a=>w.Pins.TryGetValue(a.Pin,out var actual)&&Eq.Equals(actual,a.Signal)).OrderBy(a=>a.Pin,StringComparer.Ordinal).ToList();
        // Preserve genuine shared/virtual mode evidence from IOC; never blindly carry old
        // stored "confirmed" lists for a revision that was edited or manually imported.
        p.ConfirmedPeripheralModes=new(Eq);
        var evidence=Stm32OfficialPeripheralEditing.ActiveModeMap(p,w.D.Peripherals.Select(ip=>ip.Instance));
        p.ConfirmedPeripheralModes=evidence.Where(x=>x.Value.Count>0).ToDictionary(x=>x.Key,x=>x.Value.ToArray(),Eq);
        return p;
    }
    private string RefreshClock(Working w,bool strict=false)=>Stm32NativeClock.ApplyDefaults(db,w.D,w.Text(),requireCompleteHistoricalClock:strict);
    public Stm32PeripheralModeChange Confirm(Stm32OfficialProject project,IEnumerable<Stm32OfficialAction>? extra=null,CancellationToken token=default)
    {
        try
        {
            token.ThrowIfCancellationRequested(); var w=Prepare(project);
            var actions=(w.P.Actions??[]).Concat(extra??[]).ToArray();
            var current=string.IsNullOrEmpty(w.P.InitialIoc)?w.Text():w.P.InitialIoc;
            if(Stm32OfficialTrustZone.AvailableContexts(w.D).Count>0||Stm32LpbamClockSnapshot.Read(current,w.D.Entry.ReferenceName).IsMultiConfiguration)
            {
                if(actions.Length>0) return Failed("复杂上下文尚无完整的原生安全规则，保留原工程。");
                var copy=w.P;copy.VerifiedIoc=current;copy.ValidationSource="NativeReadOnly";
                copy.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(copy);
                return new(true,copy,LocalLog+" Read-only context; no configuration authority.",[]);
            }
            foreach(var a in actions){token.ThrowIfCancellationRequested();Apply(w,a);}
            w.CheckStructure();var ioc=RefreshClock(w,actions.Any(a=>Eq.Equals(a.Target,"RCC")&&(a.Kind is Stm32OfficialActionKind.Mode or Stm32OfficialActionKind.ModeReset)));token.ThrowIfCancellationRequested();
            return new(true,Adopt(w,ioc),LocalLog,[]);
        }
        catch(Exception e) when(e is InvalidDataException or ArgumentException or IOException or InvalidOperationException){return Failed(e.Message);}
    }
    public Task<Stm32OfficialRun> ValidateAsync(Stm32OfficialProject p,Action<string>? progress=null,CancellationToken cancellationToken=default)
    {
        var r=Confirm(p,null,cancellationToken);return Task.FromResult(r.Succeeded?new Stm32OfficialRun(true,r.Project!.VerifiedIoc,r.Log,[]):Failure(string.Join("\n",r.Errors)));
    }
    private Stm32PeripheralModeChange Transaction(Stm32OfficialProject p,IReadOnlyList<(string Instance,string? Group,string? Mode,string? Reset)> edits,CancellationToken ct)
    {
        var start=Confirm(p,null,ct);if(!start.Succeeded)return start;
        try
        {
            var w=Prepare(start.Project!);w.CheckEditableContext();
            var before=w.Text();var auto=Stm32OfficialPeripheralEditing.ExistingAutoPins(w.P,before);
            foreach(var (ip,group,mode,reset) in edits){ct.ThrowIfCancellationRequested();ChangeMode(w,ip,group,mode,reset);}
            w.CheckStructure();string after=w.Text();var targetNames=edits.Select(x=>x.Instance).ToHashSet(Eq);
            var transition=edits.Count>1?Stm32OfficialPeripheralEditing.CheckBatchTransition(w.P,w.D,targetNames,before,after,auto):
                Stm32OfficialPeripheralEditing.CheckTransition(w.P,w.D,edits[0].Instance,before,after,auto);
            if(transition.Count>0)return Failed(string.Join("\n",transition));
            var ioc=RefreshClock(w,edits.Any(e=>Eq.Equals(e.Instance,"RCC")));ct.ThrowIfCancellationRequested();
            return new(true,Adopt(w,ioc),LocalLog,[]);
        }
        catch(Exception e)when(e is InvalidDataException or IOException or ArgumentException or InvalidOperationException){return Failed(e.Message);}
    }
    public Task<Stm32PeripheralModeChange> ChangePeripheralModeAsync(Stm32OfficialProject p,string instance,string? mode,Action<string>? progress=null,CancellationToken cancellationToken=default)
        =>Task.FromResult(Transaction(p,[(instance,null,mode,null)],cancellationToken));
    public Task<Stm32PeripheralModeChange> ChangePeripheralGroupAsync(Stm32OfficialProject p,string instance,string group,string? mode,Action<string>? progress=null,CancellationToken cancellationToken=default)
        =>Task.FromResult(Transaction(p,[(instance,group,mode,null)],cancellationToken));
    public Task<Stm32PeripheralModeChange> ResetPeripheralGroupOptionAsync(Stm32OfficialProject p,string instance,string group,string option,Action<string>? progress=null,CancellationToken cancellationToken=default)
        =>Task.FromResult(Transaction(p,[(instance,group,null,option)],cancellationToken));
    public Task<Stm32PeripheralModeChange> ChangePeripheralModesAsync(Stm32OfficialProject p,IReadOnlyList<Stm32PeripheralModeRequest> requests,Action<string>? progress=null,CancellationToken cancellationToken=default)
        =>Task.FromResult(requests.Count is <1 or >32||requests.Select(r=>r.Instance).Distinct(Eq).Count()!=requests.Count?Failed("批量必须选择 1–32 个不同外设。"):Transaction(p,requests.Select(r=>(r.Instance,(string?)null,(string?)r.Mode,(string?)null)).ToArray(),cancellationToken));
    public Task<Stm32OfficialRun> QueryAsync(Stm32OfficialProject p,string kind,string target,Action<string>? progress=null,CancellationToken cancellationToken=default)
    {
        var r=Confirm(p,null,cancellationToken);if(!r.Succeeded)return Task.FromResult(Failure(string.Join("\n",r.Errors)));
        var device=Device(p);var ip=device.Peripherals.FirstOrDefault(x=>Eq.Equals(x.Instance,target));
        if(ip is null)return Task.FromResult(Failure("当前芯片没有此外设。"));
        var profile=db.LoadProfile(ip);string[] lines;
        switch(kind)
        {
            case "modes":lines=Stm32OfficialPeripheralEditing.Modes(db,ip).ToArray();break;
            case "activeModes":lines=Stm32OfficialPeripheralEditing.ActiveModes(r.Project!,target).ToArray();break;
            case "profile":case "parameters":lines=profile.Parameters.Select(v=>v.Name+" : "+v.Type+" / "+v.DefaultValue).ToArray();break;
            default:return Task.FromResult(Failure("此查询尚未实现原生语义。"));
        }
        return Task.FromResult(new Stm32OfficialRun(true,r.Project!.VerifiedIoc,LocalLog+"\n"+string.Join('\n',lines),[],QueryLines:lines));
    }
    public Task<Stm32ClockChange> ChangeClockAsync(Stm32OfficialProject p,Stm32OfficialAction action,Action<string>? progress=null,CancellationToken cancellationToken=default)
        {
        var r=Confirm(p,[action],cancellationToken);
        return Task.FromResult(new Stm32ClockChange(r.Succeeded,r.Project,r.Log,r.Errors));
    }
    public Stm32ClockChange ResolveClockTarget(Stm32OfficialProject p,string node,string field,decimal hz,CancellationToken ct=default)
    {
        var start=Confirm(p,null,ct);if(!start.Succeeded)return new(false,null,start.Log,start.Errors);
        try
        {
            var w=Prepare(start.Project!);w.CheckEditableContext();ct.ThrowIfCancellationRequested();
            var ioc=Stm32NativeClock.ApplyTarget(db,w.D,w.Text(),node,field,hz,ct);ct.ThrowIfCancellationRequested();
            w.V=Map(ioc);w.CheckStructure();
            return new(true,Adopt(w,ioc),LocalLog,[]);
        }
        catch(Exception e) when(e is InvalidDataException or IOException or ArgumentException or InvalidOperationException)
        { return new(false,null,LocalLog,[e.Message]); }
    }
    public Task<Stm32OfficialRun> GenerateAsync(Stm32OfficialProject p,string output,Action<string>? progress=null,CancellationToken cancellationToken=default)
    {
        var r=Confirm(p,null,cancellationToken);
        if(!r.Succeeded||r.Project?.ValidationSource!="Native")return Task.FromResult(Failure(r.Succeeded?"只读工程不可生成。":string.Join("\n",r.Errors)));
        return Stm32NativeProjectGenerator.GenerateAsync(db,r.Project,output,progress,cancellationToken);
    }
}
