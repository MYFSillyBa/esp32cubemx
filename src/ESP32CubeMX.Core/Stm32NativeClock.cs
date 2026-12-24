using System.Globalization;
namespace ESP32CubeMX.Core;

/// <summary>Offline RCC evaluator. Derived frequency fields are outputs, never inputs to the graph.</summary>
public static partial class Stm32NativeClock
{
    sealed class Model
    {
        public readonly Stm32OfficialDevice Device;
        public readonly Stm32OfficialClockGraph Graph;
        public readonly Dictionary<string,Stm32OfficialClockNode> Nodes;
        public readonly IReadOnlyList<Stm32OfficialParameter> Parameters;
        public readonly Dictionary<string,Stm32OfficialParameter[]> Defs;
        public readonly Schema Schema; readonly bool? secureContext; readonly bool? ahb5Prefix;
        public readonly string RccProfileVersion; public readonly HashSet<string> ActiveIps,SupportedIps;
        public readonly Dictionary<string,string> Original;
        public readonly HashSet<string> Listed;
        public readonly Dictionary<string,string> Edits=new(CI), SystemFields=new(CI);
        public readonly Dictionary<string,decimal> Computed=new(CI);
        public readonly HashSet<string> Derived=new(CI);
        readonly Dictionary<string,decimal?> memo=new(CI);readonly HashSet<string> resolving=new(CI);
        readonly Dictionary<string,Stm32OfficialParameter?> rules=new(CI);
        readonly Dictionary<string,string[]> keysByNode=new(CI);
        readonly Dictionary<string,Stm32OfficialClockInput[]> inputsByNode=new(CI);
        readonly Dictionary<string,bool?> deviceFlags=new(CI);
        public string Template=>Device.ClockTree;
        public string? PhysicalFamilyName=>RccProfileVersion=="STM32F417-rcc_v1_0"?
            Template=="STM32F4_F405-F407-F415-F417"&&Num(Device.Properties.GetValueOrDefault("Frequency"))==168?"M":
            Template=="STM32F4_F401"&&(Num(Device.Properties.GetValueOrDefault("Frequency"))==84||Device.Entry.ReferenceName.StartsWith("STM32F401",StringComparison.OrdinalIgnoreCase))?"TM":null:null;
        public bool Complex24Bit=>Template is "STM32MP2" or "STM32MP21" or "STM32N6";
        public Model(Stm32OfficialDatabase db,Stm32OfficialDevice d,string ioc)
        {
            Device=d;Original=new(Stm32IocDocument.Parse(ioc),CI); Listed=(Original.GetValueOrDefault("RCC.IPParameters")??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).ToHashSet(CI);
            var p=d.Peripherals.FirstOrDefault(x=>CI.Equals(x.Instance,"RCC"))??throw new InvalidOperationException("当前芯片没有可寻址 RCC。");
            RccProfileVersion=p.Version;
            SupportedIps=d.Peripherals.Select(x=>x.Instance).ToHashSet(CI);
            if(d.ClockTree=="STM32WBA2"&&p.Version=="STM32WBA2_rcc_v1_0"){
                var previous=Original.GetValueOrDefault("RCC.AHB5CLKDivider")??Original.GetValueOrDefault("RCC.AHB5CLKDivider.Ext");
                if(previous!=null){
                    if(previous.StartsWith("RCC_SYSCLK_PLL1_DIV",StringComparison.OrdinalIgnoreCase)||previous.StartsWith("RCC_SYSCLK_HSEHSI_DIV",StringComparison.OrdinalIgnoreCase))ahb5Prefix=true;
                    else if(previous.StartsWith("DIV",StringComparison.OrdinalIgnoreCase)&&Num(previous[3..])!=null)ahb5Prefix=false;
                }
                else if(Original.GetValueOrDefault("MxDb.Version") is null or "DB.6.0.170"){
                    // ST CubeWBA NUCLEO-WBA25 UART_Printf IOC uses the prefixed
                    // register names with the exact same DB.6.0.170 as this device profile.
                    // A saved old-format selector above is deliberately never reinterpreted.
                    var versionFile=Path.Combine(db.InstallationPath,"db","package.xml");
                    try{var doc=System.Xml.Linq.XDocument.Load(versionFile);if(doc.Root?.Attribute("Release")?.Value=="DB.6.0.170"||doc.Descendants().Any(x=>x.Attribute("Release")?.Value=="DB.6.0.170"))ahb5Prefix=true;}
                    catch(IOException){}catch(System.Xml.XmlException){}
                }
            }
            ActiveIps=Original.Where(x=>x.Key.StartsWith("Mcu.IP",StringComparison.OrdinalIgnoreCase)&&x.Key.AsSpan(6).Length>0&&x.Key.AsSpan(6).IndexOfAnyExceptInRange('0','9')<0)
                .Select(x=>x.Value).ToHashSet(CI);
            var ip=db.LoadProfile(p);Parameters=ip.Parameters;
            Defs=Parameters.GroupBy(x=>x.Name,CI).ToDictionary(g=>g.Key,g=>g.ToArray(),CI);
            var flags=new Dictionary<string,bool>(CI){{"S_LPBAM_CONF",false}};
            if(Stm32OfficialTrustZone.ReadChoice(ioc) is {} tz){secureContext=tz==Stm32TrustZoneProjectMode.WithTrustZone;flags["S_SECURE"]=secureContext.Value;}
            Graph=db.LoadClock(d,flags);Nodes=Graph.Nodes.GroupBy(n=>n.Id,CI).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.First(),CI);
            if(Nodes.Count==0)throw new InvalidOperationException("此型号没有可求值的时钟图。");
            Schema=ReadSchema(ip.SourceFile,Graph.SourceFile);
            foreach(var n in Nodes.Values.Where(n=>n.Kind.Equals("output",StringComparison.OrdinalIgnoreCase)||n.Kind.Equals("activeOutput",StringComparison.OrdinalIgnoreCase)))
                foreach(var k in Keys(n))Derived.Add(k);
            foreach(var f in Schema.Signals.Values.Where(k=>k.Contains("Freq",StringComparison.OrdinalIgnoreCase)))Derived.Add(f);
        }
        public string[] Keys(Stm32OfficialClockNode n){
            if(keysByNode.TryGetValue(n.Id,out var keys))return keys;
            return keysByNode[n.Id]=n.Parameter.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Select(k=>k.Split('/')[0].Trim()).Where(Defs.ContainsKey).ToArray();
        }
        public string Key(Stm32OfficialClockNode n){var keys=Keys(n);
            var direct=keys.FirstOrDefault(k=>Edits.ContainsKey(k)||(Listed.Contains(k)&&Original.ContainsKey("RCC."+k)));
            if(direct!=null)return direct;
            // Some diagrams name a real HAL field backed by a virtual UI selector. The
            // .Ext placeholder for an unselected real field is not a mux choice.
            var virt=keys.FirstOrDefault(k=>k.EndsWith("Virtual",StringComparison.OrdinalIgnoreCase));
            if(virt!=null&&keys.Any(k=>Defs[k].Any(p=>p.DefaultValue.StartsWith('+'))))return virt;
            return keys.FirstOrDefault(k=>Explicit(k)!=null)??keys.FirstOrDefault()??"";}
        public string StoreKey(string k)=>CI.Equals(k,"PLLSourceVirtual")&&Defs.ContainsKey("PLLSource")?"PLLSource":k;
        public string? Explicit(string k)
        {
            if(Edits.TryGetValue(k,out var e)||SystemFields.TryGetValue(k,out e))return e;
            var raw=Stm32ClockReadback.Raw(Original,k);
            if(Listed.Count>0&&!Listed.Contains(k)&&Original.TryGetValue("RCC."+k+".Ext",out var ext))raw=ext;
            if(CI.Equals(k,"PLLSourceVirtual"))raw=Edits.GetValueOrDefault("PLLSource")??Stm32ClockReadback.Raw(Original,"PLLSource")??raw;
            return raw;
        }
        public bool? Flag(string k)
        {
            if(CI.Equals(k,"S_LPBAM_CONF"))return false; // this model only handles a single normal run configuration.
            if(CI.Equals(k,"S_SECURE"))return secureContext;
            if(CI.Equals(k,"S_AHB5_CLK_DIVIDER_WITH_PREFIX"))return ahb5Prefix;
            if(k.Equals("true",StringComparison.OrdinalIgnoreCase)||k=="1")return true;
            if(k.Equals("false",StringComparison.OrdinalIgnoreCase)||k=="0")return false;
            if(Schema.Flags.TryGetValue(k,out var ff)){
                bool missing=false;foreach(var f in ff){var r=Value(f.Field);if(r==null)missing=true;else if(CI.Equals(r,f.Value))return true;}
                return missing?null:false;
            }
            if(k is "HSEOscillator" or "LSEOscillator" or "HSEBypass" or "LSEBypass"){
                var state=Value(k[..3]+"State");return state==null?null:k.EndsWith("Bypass")?state.Contains("BYPASS",StringComparison.OrdinalIgnoreCase):state.EndsWith("_ON",StringComparison.OrdinalIgnoreCase);}
            if(k=="PLLUsed"){
                var sys=Value("SYSCLKSource");return sys!=null&&sys.Contains("PLL",StringComparison.OrdinalIgnoreCase)?true:null;}
            if(!deviceFlags.TryGetValue(k,out var staticFlag))
                deviceFlags[k]=staticFlag=(
                    k.StartsWith("DIE",StringComparison.OrdinalIgnoreCase)||k.StartsWith("STM32",StringComparison.OrdinalIgnoreCase)
                    ||k.EndsWith("_Exist",StringComparison.OrdinalIgnoreCase)||CI.Equals(k,"S_SINGLE_CORE")
                    ||new[]{"QFP","QFN","BGA","CSP","SOIC","SSOP","TSSOP","MSOP","DFN"}.Any(s=>k.Contains(s,StringComparison.OrdinalIgnoreCase)))
                    ?Stm32OfficialDatabase.ResolveClockConditionToken(k,Device,null):null;
            if(staticFlag.HasValue)return staticFlag;
            var raw=Value(k);var truth=raw?.ToLowerInvariant() switch{"true" or "1" or "enable"=>true,"false" or "0" or "disable"=>false,_=>(bool?)null};
            if(Original.ContainsKey("Mcu.IPNb")&&!Listed.Contains(k)&&!Edits.ContainsKey(k)&&!Original.ContainsKey("RCC."+k)
                &&k.EndsWith("Enable",StringComparison.OrdinalIgnoreCase)){
                var conditional=Rule(k);
                if(conditional!=null&&conditional.Conditions.Count>0&&CI.Equals(conditional.DefaultValue,"true"))return true;
            }
            string? ipFlag=k.EndsWith("Used_ForRCC",StringComparison.OrdinalIgnoreCase)?k[..^"Used_ForRCC".Length]:
                k.EndsWith("Enable",StringComparison.OrdinalIgnoreCase)?k[..^"Enable".Length]:null;
            // Some .Ext enable defaults are stale after a peripheral activation. A
            // real enabled exact instance and profile's corresponding flag wins over
            // unlisted placeholders, not over an explicit listed false value.
            if(ipFlag!=null&&ActualIp(ipFlag)&&Original.ContainsKey("Mcu.IPNb")){
                if(ActiveIps.Contains(ipFlag)&&!(Listed.Contains(k)&&truth==false))return true;
                if(!ActiveIps.Contains(ipFlag)&&truth==null)return false;
            }
            return truth;
        }
        bool ActualIp(string name)=>SupportedIps.Contains(name);
        public bool HasActiveConsumer(Stm32OfficialClockNode node)=>node.Enable.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Any(f=>Flag(f)==true);
        public bool ClockPathContains(Stm32OfficialClockNode root,string wanted)
        {
            var seen=new HashSet<string>(CI);
            bool Visit(Stm32OfficialClockNode n){
                if(CI.Equals(n.Id,wanted))return true;if(!seen.Add(n.Id))return false;
                var ins=Inputs(n);
                var current=Value(Key(n));return ins.Where(i=>!CI.Equals(n.Kind,"multiplexor")&&!CI.Equals(n.Kind,"xbar")||CI.Equals(i.RefValue,current))
                    .Any(i=>Visit(Nodes[i.From]));
            }return Visit(root);
        }
        public string? Value(string k)
        {
            if(Computed.TryGetValue(k,out var h))return F(h);
            if(Derived.Contains(k))return null; // NEVER use a saved frequency to calculate another one.
            if(k=="PLLUsed")return Flag(k)==true?"1":null;
            if(Explicit(k) is {} r){
                if(!Edits.ContainsKey(k)&&!SystemFields.ContainsKey(k)&&Listed.Count>0&&!Listed.Contains(k)
                    &&Original.ContainsKey("RCC."+k+".Ext")&&Defs.TryGetValue(k,out var rs)){
                    var linked=rs.Select(p=>p.DefaultValue).Where(v=>v.StartsWith('+')).Distinct(CI).ToArray();
                    // A real HAL field whose only stored value is an unlisted .Ext is a
                    // placeholder, not an explicit selection, when the schema supplies a
                    // unique virtual selector chain. Resolve that chain if available.
                    if(linked.Length==1&&Defs.ContainsKey(linked[0][1..])&&resolving.Add("alias:"+k)){
                        try{if(Value(linked[0][1..]) is {} live)return live;}
                        finally{resolving.Remove("alias:"+k);}
                    }
                }
                return r;
            }
            if(!Defs.ContainsKey(k))return null;
            if(!resolving.Add("v:"+k))return null;
            try{
                var raw=Rule(k)?.DefaultValue;
                if(!string.IsNullOrEmpty(raw)&&raw[0] is '+' or '='){
                    var reference=raw[1..].Trim();
                    return Defs.ContainsKey(reference)?Value(reference):null;
                }
                // An invalid declaration default may be a legacy display spelling.
                // Explicit user/IOC register values bypass this and are never silently changed.
                return DefaultChoice(k,raw);
            }finally{resolving.Remove("v:"+k);}
        }
        string? DefaultChoice(string k,string? raw)
        {
            if(raw==null)return null;
            var p=Rule(k);if(p==null)return raw;
            if(k=="FamilyName"&&PhysicalFamilyName is {} product&&p.Choices.Any(c=>CI.Equals(c.Value,product)))
                return product; // exact RCC profile + actual product-line rated frequency.
            // The invalid/empty defaults below were observed and matched against the
            // saved per-template official initialization witnesses described in our test
            // matrix. Exact template+field+declared old literal+declared target choice.
            string? witness=(Template,k,raw) switch {
                ("STM32F105","PLLMUL","RCC_PLL_MUL2")=>"RCC_PLL_MUL4",
                ("STM32F410","I2SClockSource","I2S_CLOCK_PLL")=>"RCC_I2SAPBCLKSOURCE_PLLR",
                // RM0402/RM0430 RCC_PLLI2SCFGR reset PLLI2SSRC=0 and HAL
                // RCC_PLLI2SCLKSOURCE_PLLSRC=0; matching historic PLLI2S input=1MHz.
                ("STM32F412" or "STM32F413","PLLI2SSource","")=>"RCC_PLLI2SCLKSOURCE_PLLSRC",
                ("STM32H5_4M","OCTOSPI2MCLockSelection","RCC_OSPICLKSOURCE_HCLK")=>"RCC_OSPI2CLKSOURCE_HCLK",
                ("STM32H7AB","DFSDM2CLockSelection","RCC_DFSDM1CLKSOURCE_D2PCLK1")=>"RCC_DFSDM2CLKSOURCE_SRDPCLK1",
                ("STM32H5_4M","USBCLockSelection","RCC_USBCLKSOURCE_HSI48")=>"RCC_OTGFSCLKSOURCE_PLL3Q",
                ("STM32H723" or "STM32H7AB","QSPICLockSelection","RCC_QSPICLKSOURCE_D1HCLK")=>"RCC_OSPICLKSOURCE_D1HCLK",
                ("STM32L4" or "STM32L43" or "STM32L46" or "STM32L4x6","SAI1CLockSelection","RCC_SAI1CLKSOURCE_PLLSAI")=>"RCC_SAI1CLKSOURCE_PLLSAI1",
                // RM0434 Rev16 section 6.4.29 RCC_CCIPR defaults to 0,
                // SAI1SEL=00 selects PLLSAI1P; official WB HAL names this PLLSAI1.
                ("STM32W","SAI1CLockSelection","RCC_SAI1CLKSOURCE_PLLSAI") when Device.Peripherals.Any(p=>CI.Equals(p.Instance,"SAI1"))=>"RCC_SAI1CLKSOURCE_PLLSAI1",
                ("STM32L4" or "STM32L4x6","SAI2CLockSelection","RCC_SAI2CLKSOURCE_PLLSAI")=>"RCC_SAI2CLKSOURCE_PLLSAI1",
                ("STM32L5","PLLP" or "PLLSAI1P" or "PLLSAI2P","RCC_PLLP_DIV2")=>"RCC_PLLP_DIV7",
                ("STM32U0_256","RNGCLockSelection","RCC_USBCLKSOURCE_MSI")=>"RCC_RNGCLKSOURCE_MSI",
                ("STM32U3","ADCCLockSelection","RCC_ADCDACCLKSOURCE_HSI")=>"RCC_ADCDACCLKSOURCE_HCLK",
                _=>null
            };
            if(witness==null&&raw=="RCC_XBAR_CLKSRC_HSE"&&Original.GetValueOrDefault("Mcu.ContextProject")=="A35TD_TZDIS"
                &&((Template is "STM32MP2" or "STM32MP21")&&(k is "XBAR26CLKSource" or "XBAR30CLKSource" or "XBAR31CLKSource" or "XBAR57CLKSource" or "XBAR58CLKSource")
                ||Template=="STM32MP2"&&(k is "XBAR28CLKSource" or "XBAR32CLKSource" or "XBAR34CLKSource")))
                witness="RCC_XBAR_CLKSRC_PLL4"; // exact observed A35TD_TZDIS initialization only.
            if(witness!=null&&p.Choices.Any(c=>CI.Equals(c.Value,witness)))return witness;
            if(p.Choices.Any(c=>CI.Equals(c.Value,raw)))return raw;
            string Normalize(string x)=>new(x.Where(char.IsLetterOrDigit).ToArray());
            string name=raw.StartsWith("RCC_",StringComparison.OrdinalIgnoreCase)?raw[4..]:raw;
            var aliases=p.Choices.Where(c=>c.Label.Length>0&&(CI.Equals(Normalize(c.Label),Normalize(raw))||CI.Equals(Normalize(c.Label),Normalize(name))))
                .Select(c=>c.Value).Distinct(CI).ToArray();
            if(aliases.Length==1)return aliases[0]; // same descriptor gives unique literal legacy label.
            // Historical MP2/N6 official IOC files explicitly saved these modern HAL names.
            string? mapped=(Template,k,raw) switch{
                ("STM32N6","CKPERSourceSelection","RCC_CLKPSOURCE_HSI")=>"RCC_CLKPCLKSOURCE_HSI",
                ("STM32N6","LPUART1ClockSelection","RCC_LPUART1CLKSOURCE_PCLK2")=>"RCC_LPUART1CLKSOURCE_PCLK4",
                _=>null};
            return mapped!=null&&p.Choices.Any(c=>CI.Equals(c.Value,mapped))?mapped:raw;
        }
        public Stm32OfficialParameter? Rule(string k)
        {
            if(rules.TryGetValue(k,out var p))return p;
            if(!Defs.TryGetValue(k,out var ds)||!resolving.Add("r:"+k))return null;
            try{p=ds.FirstOrDefault(d=>d.Conditions.Count>0&&d.Conditions.All(c=>Expression(c,Value,Flag)==true))
                    ??ds.FirstOrDefault(d=>d.Conditions.Count==0);
                rules[k]=p;return p;
            }finally{resolving.Remove("r:"+k);}
        }
        public decimal? Factor(string k,string? raw)
        {
            if(Num(raw) is {} n)return n;
            if(!Defs.TryGetValue(k,out var defs))return null;
            if(raw==null){
                // Conditional register spellings can differ while encoding the same actual
                // divider. Only permit the shared numeric meaning; never invent an enum.
                var possible=defs.Where(p=>p.Conditions.All(c=>Expression(c,Value,Flag)!=false)).ToArray();
                if(possible.Length==0)return null;
                var defaults=possible.SelectMany(p=>p.Choices.Where(c=>CI.Equals(c.Value,p.DefaultValue)).Select(c=>Num(c.Label))).ToArray();
                return defaults.Length==possible.Length&&defaults.All(x=>x==defaults[0])?defaults[0]:null;
            }
            var labels=defs.SelectMany(d=>d.Choices).Where(c=>CI.Equals(c.Value,raw)).Select(c=>Num(c.Label)).Where(x=>x.HasValue).Distinct().ToArray();
            if(labels.Length==1)return labels[0];
            // WBA variants use both prefixed SYSCLK_DIVn and short DIVn in the same
            // reference parameter; every candidate numeric label must agree.
            if(k=="AHB5CLKDivider"&&Template.StartsWith("STM32WBA",StringComparison.OrdinalIgnoreCase)&&raw.StartsWith("RCC_SYSCLK_DIV",StringComparison.OrdinalIgnoreCase)){
                var matching=defs.SelectMany(d=>d.Choices).Where(c=>CI.Equals(c.Value,raw["RCC_SYSCLK_".Length..])).Select(c=>Num(c.Label)).Distinct().ToArray();
                if(matching.Length==1)return matching[0];
            }
            return null;
        }
        public decimal? Mult(Stm32OfficialClockNode n)
        {
            var k=Key(n);
            if(k.Contains("Tim",StringComparison.OrdinalIgnoreCase)&&n.Kind.Equals("multiplicator",StringComparison.OrdinalIgnoreCase)
                &&Defs.TryGetValue(k,out var variants)&&variants.Any(v=>v.Conditions.Count>0))return Num(Rule(k)?.DefaultValue);
            return Factor(k,Value(k));
        }
        public Stm32OfficialClockInput[] Inputs(Stm32OfficialClockNode n)
        {
            if(inputsByNode.TryGetValue(n.Id,out var saved))return saved;
            var ins=n.Inputs.Where(i=>Nodes.ContainsKey(i.From)&&!CI.Equals(i.From,n.Id)).Distinct().ToArray();
            if(ins.Length==0&&n.Inputs.Any(i=>CI.Equals(i.From,n.Id))){
                // E.g. STM32U0_64 RNGoutput mistakenly points to itself; the original
                // RNGMult has the inverse exact signal+destination Output connection.
                var inverse=Nodes.Values.Where(p=>!CI.Equals(p.Id,n.Id)).SelectMany(p=>(p.OutputConnections??[])
                    .Where(o=>CI.Equals(o.To,n.Id)&&n.Inputs.Any(i=>CI.Equals(i.Signal,o.Signal)))
                    .Select(o=>new Stm32OfficialClockInput(o.Signal,p.Id,""))).Distinct().ToArray();
                if(inverse.Length==1)ins=inverse;
            }
            if(ins.Length>1&&n.Kind is "activeOutput" or "output"){
                // Some official diagrams duplicate alternate/backward edges. A reciprocal
                // Output (exact element+signal) proves the actual feed; don't use a downstream
                // mux as its own upstream source merely because a redundant Input says so.
                var reciprocal=ins.Where(i=>(Nodes[i.From].OutputConnections??[]).Any(o=>CI.Equals(o.To,n.Id)&&CI.Equals(o.Signal,i.Signal))).ToArray();
                if(reciprocal.Length==1)ins=reciprocal;
            }
            return inputsByNode[n.Id]=ins;
        }
        public decimal? Eval(string id)
        {
            if(memo.TryGetValue(id,out var m))return m;
            if(!Nodes.TryGetValue(id,out var n)||!resolving.Add("n:"+id))return null;
            try
            {
                string key=Key(n),kind=n.Kind.ToLowerInvariant();var inputs=Inputs(n);
                decimal? One(){
                    var origins=inputs.Select(i=>i.From).Distinct(CI).ToArray();
                    if(origins.Length==1)return Eval(origins[0]); // parallel typed edges into the same divider, e.g. LSIDIV.
                    if(origins.Length==0)return null;
                    var selected=inputs.Where(i=>i.RefValue.Length>0&&CI.Equals(i.RefValue,Value(key))).Select(i=>i.From).Distinct(CI).ToArray();
                    if(selected.Length==1)return Eval(selected[0]);
                    // Legacy duplicate output inputs from alternate paths sometimes
                    // overlap conditionally. A numeric value is provable only if every
                    // potential feed agrees; differing branches remain unresolved.
                    if(kind is "output" or "activeoutput"){
                        var equal=origins.Select(Eval).Distinct().ToArray();
                        if(equal.Length==1)return equal[0];
                    }
                    return null;
                }
                decimal? v=null;
                // Unsupported composite fields remain non-writable. Reading a documented fractional
                // value and using the explicitly separate source/fraction connections does not write it.
                if(Stm32ClockReadback.HasUnverifiedCompositeWrite(n,key)
                    &&!(Complex24Bit&&(kind=="fractional"||kind=="multiplicatorfrac"&&key.StartsWith("FBDIV",StringComparison.Ordinal))))
                    return memo[id]=null;
                switch(kind)
                {
                    case "fixedsource": case "variedsource": v=Num(Value(key));break;
                    case "distinctvalssource":{
                        var rule=Rule(key);var raw=Value(key);
                        // The enum label uses RCC display units, while the graph runs in Hz.
                        if(rule!=null&&raw!=null){
                            decimal scale=rule.Unit.Trim().ToUpperInvariant() switch{"HZ"=>1,"KHZ"=>1000,"MHZ"=>1000000,_=>0};
                            var vals=rule.Choices.Where(c=>CI.Equals(c.Value,raw)).Select(c=>Num(c.Label)).Distinct().ToArray();
                            if(scale>0&&vals.Length==1&&vals[0]>0)v=vals[0]*scale;
                            else if(scale>0&&Num(raw) is >0 and {} numeric){
                                var exactly=rule.Choices.Where(c=>Num(c.Label)*scale==numeric).Select(c=>c.Value).Distinct(CI).ToArray();
                                if(exactly.Length==1)v=numeric;
                            }
                        }break;}
                    case "output":case "activeoutput":v=One();break;
                    case "xbar": case "multiplexor":
                        var selector=Value(key);
                        var select=inputs.Where(i=>selector!=null&&CI.Equals(i.RefValue,selector)).Select(i=>i.From).Distinct(CI).ToArray();
                        if(select.Length==1)v=Eval(select[0]);else if(inputs.Length==1&&inputs[0].RefValue.Length==0)v=One();break;
                    case "devisor":if(Mult(n) is >0 and {} d)v=One()/d;break;
                    case "multiplicator":
                        if(Complex24Bit&&key.StartsWith("FBDIV",StringComparison.Ordinal)&&inputs.Length==2){
                            var fract=inputs.SingleOrDefault(i=>CI.Equals(Nodes[i.From].Kind,"fractional"));
                            var basis=inputs.Where(i=>!CI.Equals(Nodes[i.From].Kind,"fractional")).ToArray();
                            if(fract!=null&&basis.Length==1&&Eval(fract.From)==0)v=Eval(basis[0].From)*Mult(n);
                        }else v=One()*Mult(n);break;
                    case "fractional":{var raw=Num(Value(key));var parts=n.Parameter.Split('/');var denominator=parts.Length==2?Num(parts[1]):null;
                        if(denominator==null&&(key.Contains("FRACN",StringComparison.OrdinalIgnoreCase)||key.EndsWith("FRACV",StringComparison.OrdinalIgnoreCase))&&Defs.GetValueOrDefault(key)?.Any(p=>Num(p.Maximum)==8191)==true)denominator=8192;
                        if(raw==0&&Complex24Bit&&key.EndsWith("FRACV",StringComparison.Ordinal))v=0;
                        else if(denominator>0&&raw>=0){
                            var rule=Rule(key);
                            if(!Complex24Bit||key.EndsWith("FRACV",StringComparison.Ordinal)&&rule!=null&&Num(rule.Minimum)==0&&Num(rule.Maximum)==denominator-1&&raw<denominator){
                                string? mode=key.EndsWith("FRACV",StringComparison.Ordinal)?Value(key[..^5]+"MODE"):null;
                                if(!Complex24Bit||CI.Equals(mode,"RCC_PLL_FRACTIONAL"))v=raw/denominator;
                            }
                        }break;}
                    case "multiplicatorfrac":{
                        var src=inputs.Where(i=>!CI.Equals(Nodes[i.From].Kind,"fractional")).ToArray();var frac=inputs.Where(i=>CI.Equals(Nodes[i.From].Kind,"fractional")).ToArray();
                        if(src.Length==1&&frac.Length==1)v=Eval(src[0].From)*(Mult(n)+Eval(frac[0].From));break;}
                }
                if(v<0||v>1000000000000m)v=null;
                return memo[id]=v;
            }catch(OverflowException){return memo[id]=null;}finally{resolving.Remove("n:"+id);}
        }
        public void Clear(){memo.Clear();rules.Clear();resolving.Clear();Computed.Clear();SystemFields.Clear();}
        public void Recompute()
        {
            Clear();
            foreach(var n in Nodes.Values)
            {
                var v=Eval(n.Id);if(v==null)continue;
                if(n.Kind.Equals("output",StringComparison.OrdinalIgnoreCase)||n.Kind.Equals("activeOutput",StringComparison.OrdinalIgnoreCase)){
                    var k=Key(n);if(k.Length>0)Computed[k]=v.Value;}
                foreach(var o in n.OutputConnections??[])if(Schema.Signals.TryGetValue(o.Signal,out var sk)&&Derived.Contains(sk))Computed[sk]=v.Value;
                foreach(var inp in Inputs(n))if(Schema.Signals.TryGetValue(inp.Signal,out var sk)&&Derived.Contains(sk)&&Eval(inp.From) is {} src)Computed[sk]=src;
            }
            // Re-evaluate voltage, flash wait states and input ranges using the computed Hz, in declaration order.
            rules.Clear();
            if(PhysicalFamilyName is {} family&&Explicit("FamilyName")==null)SystemFields["FamilyName"]=family;
            foreach(var k in new[]{"PWR_Regulator_Voltage_Scale","PWREXT_OverDrive","PWR_Regulator_Voltage_Scale","FLatency","PLL1_VCI_Range","PLL2_VCI_Range","PLL3_VCI_Range","PLL1_VCO_SEL","PLL2_VCO_SEL","PLL3_VCO_SEL"})
            {
                if(!Defs.TryGetValue(k,out var ds))continue;
                var d=ds.FirstOrDefault(d=>d.Conditions.Count>0&&d.Conditions.All(c=>Expression(c,Value,Flag)==true))
                    ??ds.FirstOrDefault(d=>d.Conditions.Count==0);
                if(d==null)continue;
                var existing=Explicit(k);
                if(k=="PWR_Regulator_Voltage_Scale"){
                    // A Disable(!scaleN) row means the existing lower scale should
                    // not be proposed at the new frequency; its old choice may still
                    // be selected until this transaction. Only retain a non-disabled
                    // permitted scale; otherwise take the rule's valid default or a
                    // positively declared alternative.
                    bool Permitted(Stm32OfficialChoice c)=>!BlockedChoice(this,d,c)&&ChoiceEnabled(this,d,c);
                    var scale=d.Choices.FirstOrDefault(c=>CI.Equals(c.Value,existing)&&Permitted(c))
                        ??d.Choices.FirstOrDefault(c=>CI.Equals(c.Value,d.DefaultValue)&&ChoiceEnabled(this,d,c))
                        ??d.Choices.FirstOrDefault(Permitted);
                    if(scale!=null)SystemFields[k]=scale.Value;
                }
                else if(d.DefaultValue.Length!=0&&!d.DefaultValue.StartsWith('+')&&!d.DefaultValue.StartsWith('=')
                    &&(d.Choices.Count==0||d.Choices.Any(c=>CI.Equals(c.Value,d.DefaultValue)&&ChoiceEnabled(this,d,c))))SystemFields[k]=d.DefaultValue;
                rules.Clear();
            }
        }
        public string Write(string ioc,bool requireCompleteHistoricalClock=false)
        {
            var fields=new Dictionary<string,string>(CI);
            foreach(var (k,v) in Edits)fields[StoreKey(k)]=v;
            foreach(var (k,v) in SystemFields)fields[k]=v;
            foreach(var (k,v) in Computed)fields[k]=F(decimal.Round(v,9));
            var remove=Derived.Where(k=>!Computed.ContainsKey(k)).ToHashSet(CI); // unknown never displayed/persisted as a fresh frequency.
            // Do not destroy historical values when this model cannot yet verify an entire
            // previously saved tree (e.g. a complex multi-domain crossbar). A clock edit
            // is transactional: the affected project's original text survives unchanged.
            var archived=Original.Where(x=>x.Key.StartsWith("RCC.",StringComparison.OrdinalIgnoreCase)&&Num(x.Value)!=null)
                .Select(x=>x.Key[4..]).Select(k=>k.EndsWith(".Ext",StringComparison.OrdinalIgnoreCase)?k[..^4]:k)
                .Where(k=>k.EndsWith("Freq_Value",StringComparison.OrdinalIgnoreCase)).ToArray();
            var unresolved=remove.Where(k=>Original.ContainsKey("RCC."+k)||Original.ContainsKey("RCC."+k+".Ext"))
                .Concat(archived.Where(k=>!Computed.ContainsKey(k))).Distinct(CI).ToArray();
            if(unresolved.Length>0){
                if(Edits.Count==0&&!requireCompleteHistoricalClock)return ioc;
                throw new InvalidDataException("导入工程中有暂不能由本地独立核验的历史频率，原配置完整保留："+string.Join("、",unresolved.Take(5)));
            }
            var data=new Dictionary<string,string>(CI);
            foreach(var line in ioc.Replace("\r","").Split('\n')){
                int i=line.IndexOf('=');if(i<=0||!line.StartsWith("RCC.",StringComparison.OrdinalIgnoreCase))continue;
                string key=line[4..i];if(!key.EndsWith(".Ext",StringComparison.OrdinalIgnoreCase)&&key!="IPParameters"&&!remove.Contains(key))data[key]=line[(i+1)..];}
            foreach(var (k,v) in fields)data[k]=v;
            var ip=(Stm32ClockReadback.Raw(Original,"IPParameters")??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                .Where(k=>!remove.Contains(k)).Concat(Listed.Count==0?data.Keys.AsEnumerable():fields.Keys.AsEnumerable()).Distinct(CI).Order(StringComparer.OrdinalIgnoreCase);
            fields["IPParameters"]=string.Join(',',ip);
            var lines=new List<string>();var emitted=new HashSet<string>(CI);
            foreach(var line in ioc.Replace("\r","").Split('\n')){
                int i=line.IndexOf('=');
                if(i>4&&line.StartsWith("RCC.",StringComparison.OrdinalIgnoreCase)){
                    var key=line[4..i];bool ext=key.EndsWith(".Ext",StringComparison.OrdinalIgnoreCase);var k=ext?key[..^4]:key;
                    if(remove.Contains(k)||(!ext&&Listed.Count>0&&!Listed.Contains(k)&&Original.ContainsKey("RCC."+k+".Ext")&&!fields.ContainsKey(k)))continue;
                    if(fields.TryGetValue(k,out var v)){if(!ext&&emitted.Add(k))lines.Add("RCC."+k+"="+v);continue;}}
                if(line.Length!=0)lines.Add(line);}
            foreach(var (k,v) in fields)if(emitted.Add(k))lines.Add("RCC."+k+"="+v);
            // Explicitly materialize unambiguous numeric controls and selectors only on
            // fresh projects. .Ext carries a display/default value, not peripheral enablement.
            // Do not rewrite an imported IOC or promote defaults into RCC.IPParameters.
            if(!Original.Keys.Any(k=>k.StartsWith("RCC.",StringComparison.OrdinalIgnoreCase))){
                var added=new HashSet<string>(CI);
                foreach(var n in Nodes.Values){
                    var k=Key(n); var raw=Value(k);var rule=Rule(k);
                    if(k.Length==0||raw==null||rule==null||Derived.Contains(k)||fields.ContainsKey(k)
                        ||n.Kind is "output" or "activeOutput" ||Stm32ClockReadback.HasUnverifiedCompositeWrite(n,k)
                        ||Stm32ClockReadback.IsEditLocked(n,Original,Parameters,true,out _)||Eval(n.Id)==null)continue;
                    if((rule.Choices.Count!=0&&!rule.Choices.Any(c=>CI.Equals(c.Value,raw)&&string.IsNullOrWhiteSpace(c.Condition)))
                        ||(rule.Choices.Count==0&&Num(raw)==null))continue;
                    if(Defs[k].Any(d=>d.DefaultValue.StartsWith('='))||!added.Add(k))continue;
                    lines.Add("RCC."+k+".Ext="+raw);
                    if(StoreKey(k)!=k&&added.Add(StoreKey(k)))lines.Add("RCC."+StoreKey(k)+".Ext="+raw);
                }
            }
            var rendered=string.Join('\n',lines)+"\n";
            if(Stm32ClockReadback.VerifyLockedFields(Graph,Original,Stm32ClockReadback.Fields(rendered),Parameters) is {} error)throw new InvalidDataException(error);
            return rendered;
        }
    }
    /// <summary>Data-only diagnostic values for the active graph; null means not proven by the native evaluator.</summary>
    public static IReadOnlyDictionary<string,decimal?> InspectNodes(Stm32OfficialDatabase db,Stm32OfficialDevice device,string ioc)
    {
        var m=new Model(db,device,ioc);m.Recompute();
        return m.Nodes.Keys.ToDictionary(k=>k,k=>m.Eval(k),CI);
    }
    public static IReadOnlyDictionary<string,decimal> InspectFields(Stm32OfficialDatabase db,Stm32OfficialDevice device,string ioc)
    {
        var m=new Model(db,device,ioc);m.Recompute();return m.Computed;
    }
    public sealed record AuditNode(string Id,string Kind,string Parameter,string? Raw,decimal? Value,string Enable,
        string[] EnableStates,string[] Inputs,string[] SelectedInputs,string[] Definitions);
    public static IReadOnlyList<AuditNode> Audit(Stm32OfficialDatabase db,Stm32OfficialDevice device,string ioc)
    {
        var m=new Model(db,device,ioc);m.Recompute();
        return m.Nodes.Values.Select(n=>{
            string key=m.Key(n),kind=n.Kind.ToLowerInvariant();var raw=m.Value(key);
            var enabling=n.Enable.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            var selected=m.Inputs(n).Where(i=>kind is not ("multiplexor" or "xbar")||CI.Equals(i.RefValue,raw)).Select(i=>i.From).ToArray();
            return new AuditNode(n.Id,n.Kind,n.Parameter,raw,m.Eval(n.Id),n.Enable,
                enabling.Select(k=>k+":"+m.Flag(k)?.ToString()+":"+ (m.Schema.Flags.TryGetValue(k,out var f)?string.Join("|",f.Select(r=>r.Field+"="+r.Value)):"")).ToArray(),
                n.Inputs.Select(i=>i.From+":"+i.RefValue+":"+i.Signal).ToArray(),selected,
                (m.Defs.GetValueOrDefault(key)??[]).Select(p=>p.Name+"="+p.DefaultValue+" ("+p.Type+", "+p.Unit+") when "+string.Join("&",p.Conditions)+" options "+string.Join(",",p.Choices.Select(c=>c.Value+":"+c.Label+":"+c.Condition))).ToArray());
        }).ToArray();
    }
    public static string ApplyDefaults(Stm32OfficialDatabase db,Stm32OfficialDevice device,string ioc) =>
        ApplyDefaults(db,device,ioc,false);

    /// <summary>Use strict mode when an external RCC/pin transaction changes the clock
    /// source state: all previously recorded outputs must now be independently recomputed.</summary>
    public static string ApplyDefaults(Stm32OfficialDatabase db,Stm32OfficialDevice device,string ioc,bool requireCompleteHistoricalClock)
    {
        if(Stm32LpbamClockSnapshot.Read(ioc,device.Entry.ReferenceName).IsMultiConfiguration
            ||!device.Peripherals.Any(p=>CI.Equals(p.Instance,"RCC"))||string.IsNullOrEmpty(device.ClockTree)||db.LoadClock(device).Nodes.Count==0){
            if(requireCompleteHistoricalClock)throw new InvalidDataException("此芯片或多配置工程当前无法完整独立核验时钟，原配置未改。");
            return ioc;
        }
        var m=new Model(db,device,ioc);m.Recompute();return m.Write(ioc,requireCompleteHistoricalClock);
    }
}
