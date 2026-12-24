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
        public readonly Schema Schema; readonly bool? secureContext;
        public readonly Dictionary<string,string> Original;
        public readonly HashSet<string> Listed;
        public readonly Dictionary<string,string> Edits=new(CI), SystemFields=new(CI);
        public readonly Dictionary<string,decimal> Computed=new(CI);
        public readonly HashSet<string> Derived=new(CI);
        readonly Dictionary<string,decimal?> memo=new(CI);readonly HashSet<string> resolving=new(CI);
        readonly Dictionary<string,Stm32OfficialParameter?> rules=new(CI);
        public Model(Stm32OfficialDatabase db,Stm32OfficialDevice d,string ioc)
        {
            Device=d;Original=new(Stm32IocDocument.Parse(ioc),CI); Listed=(Original.GetValueOrDefault("RCC.IPParameters")??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).ToHashSet(CI);
            var p=d.Peripherals.FirstOrDefault(x=>CI.Equals(x.Instance,"RCC"))??throw new InvalidOperationException("当前芯片没有可寻址 RCC。");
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
        public string[] Keys(Stm32OfficialClockNode n)=>n.Parameter.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Select(k=>k.Split('/')[0].Trim()).Where(Defs.ContainsKey).ToArray();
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
            var raw=Value(k);return raw?.ToLowerInvariant() switch{"true" or "1" or "enable"=>true,"false" or "0" or "disable"=>false,_=>null};
        }
        public string? Value(string k)
        {
            if(Computed.TryGetValue(k,out var h))return F(h);
            if(Derived.Contains(k))return null; // NEVER use a saved frequency to calculate another one.
            if(k=="PLLUsed")return Flag(k)==true?"1":null;
            if(Explicit(k) is {} r)return r;
            if(!Defs.ContainsKey(k))return null;
            if(!resolving.Add("v:"+k))return null;
            try{
                var raw=Rule(k)?.DefaultValue;
                if(!string.IsNullOrEmpty(raw)&&raw[0] is '+' or '='){
                    var reference=raw[1..].Trim();
                    return Defs.ContainsKey(reference)?Value(reference):null;
                }
                return raw;
            }finally{resolving.Remove("v:"+k);}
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
            if(raw==null||!Defs.TryGetValue(k,out var defs))return null;
            var labels=defs.SelectMany(d=>d.Choices).Where(c=>CI.Equals(c.Value,raw)).Select(c=>Num(c.Label)).Where(x=>x.HasValue).Distinct().ToArray();
            return labels.Length==1?labels[0]:null;
        }
        public decimal? Mult(Stm32OfficialClockNode n)
        {
            var k=Key(n);
            if(k.Contains("Tim",StringComparison.OrdinalIgnoreCase)&&n.Kind.Equals("multiplicator",StringComparison.OrdinalIgnoreCase)
                &&Defs.TryGetValue(k,out var variants)&&variants.Any(v=>v.Conditions.Count>0))return Num(Rule(k)?.DefaultValue);
            return Factor(k,Value(k));
        }
        public Stm32OfficialClockInput[] Inputs(Stm32OfficialClockNode n)=>n.Inputs.Where(i=>Nodes.ContainsKey(i.From)).Distinct().ToArray();
        public decimal? Eval(string id)
        {
            if(memo.TryGetValue(id,out var m))return m;
            if(!Nodes.TryGetValue(id,out var n)||!resolving.Add("n:"+id))return null;
            try
            {
                string key=Key(n),kind=n.Kind.ToLowerInvariant();var inputs=Inputs(n);
                decimal? One()=>inputs.Length==1?Eval(inputs[0].From):null;
                decimal? v=null;
                if(Stm32ClockReadback.HasUnverifiedCompositeWrite(n,key))return memo[id]=null;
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
                    case "multiplicator":v=One()*Mult(n);break;
                    case "fractional":{var raw=Num(Value(key));var parts=n.Parameter.Split('/');var denominator=parts.Length==2?Num(parts[1]):null;
                        if(denominator==null&&(key.Contains("FRACN",StringComparison.OrdinalIgnoreCase)||key.EndsWith("FRACV",StringComparison.OrdinalIgnoreCase))&&Defs.GetValueOrDefault(key)?.Any(p=>Num(p.Maximum)==8191)==true)denominator=8192;
                        if(denominator>0)v=raw/denominator;break;}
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
            foreach(var k in new[]{"PWR_Regulator_Voltage_Scale","FLatency","PLL1_VCI_Range","PLL2_VCI_Range","PLL3_VCI_Range","PLL1_VCO_SEL","PLL2_VCO_SEL","PLL3_VCO_SEL"})
            {
                if(!Defs.TryGetValue(k,out var ds))continue;
                var d=ds.FirstOrDefault(d=>d.Conditions.Count>0&&d.Conditions.All(c=>Expression(c,Value,Flag)==true));
                if(d==null)continue;
                var existing=Explicit(k);
                if(k=="PWR_Regulator_Voltage_Scale"&&existing!=null&&d.Choices.Any(c=>c.Value==existing&&string.IsNullOrEmpty(c.Condition)))SystemFields[k]=existing;
                else SystemFields[k]=d.DefaultValue;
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
