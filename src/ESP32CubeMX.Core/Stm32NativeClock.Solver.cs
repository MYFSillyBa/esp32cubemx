namespace ESP32CubeMX.Core;

public static partial class Stm32NativeClock
{
    static void Guard(Model m,string ioc,Stm32OfficialClockNode? n=null)
    {
        if(Stm32LpbamClockSnapshot.Read(ioc,m.Device.Entry.ReferenceName).IsMultiConfiguration)
            throw new InvalidDataException("多运行上下文时钟只读；未修改工程。");
        if(n!=null&&(Stm32ClockReadback.HasUnverifiedCompositeWrite(n,m.Key(n))||Stm32ClockReadback.IsTargetLocked(m.Graph,n,m.Original,m.Parameters,true,out _)))
            throw new InvalidDataException("时钟资源有锁、复合字段或未确认的安全上下文，不能自动调整。");
    }
    static bool BlockedChoice(Model m,Stm32OfficialParameter p,Stm32OfficialChoice c)=>
        m.Schema.DisabledChoices.Contains(p.Name+"|"+p.DefaultValue+"|"+c.Value+"|"+c.Condition);
    static bool ChoiceEnabled(Model m,Stm32OfficialParameter p,Stm32OfficialChoice c)
    {
        bool disabled=BlockedChoice(m,p,c);
        if(string.IsNullOrWhiteSpace(c.Condition))return !disabled;
        var met=Expression(c.Condition,m.Value,m.Flag);
        return disabled?met==false:met==true; // unknown enable/disable conditions are never proposed as edits.
    }
    static decimal[] Factors(Model m,string k)
    {
        var p=m.Rule(k);if(p==null)return [];
        if(p.Choices.Count>0)return p.Choices.Where(c=>ChoiceEnabled(m,p,c)).Select(c=>Num(c.Label)).Where(n=>n>0).Select(n=>n!.Value).Distinct().Order().ToArray();
        var lo=Num(p.Minimum);var hi=Num(p.Maximum);
        if(lo==null||hi==null||lo<0||hi-lo>1024||lo!=decimal.Truncate(lo.Value)||hi!=decimal.Truncate(hi.Value))return [];
        return Enumerable.Range((int)lo,(int)(hi-lo+1)).Select(x=>(decimal)x).Where(v=>v>0).ToArray();
    }
    static string? Encode(Model m,string k,decimal value)
    {
        var p=m.Rule(k);if(p==null)return null;
        if(p.Choices.Count>0)return p.Choices.FirstOrDefault(c=>Num(c.Label)==value&&ChoiceEnabled(m,p,c))?.Value;
        if(p.Type.Contains("int",StringComparison.OrdinalIgnoreCase)&&value!=decimal.Truncate(value))return null;
        if(Num(p.Minimum) is {} lo&&value<lo||Num(p.Maximum) is {} hi&&value>hi)return null;
        return F(value);
    }
    static bool Equal(decimal a,decimal b)=>Math.Abs(a-b)<0.000001m; // below one microhertz, never rounds MHz to hit a target.
    static void Set(Model m,string key,string raw){m.Edits[m.StoreKey(key)]=raw;m.Clear();}
    static void Restore(Model m,Dictionary<string,string> before){m.Edits.Clear();foreach(var x in before)m.Edits[x.Key]=x.Value;m.Clear();}
    static bool EnabledSource(Model m,string field)
    {
        if(field is not ("HSE_VALUE" or "LSE_VALUE"))return true;
        string osc=field[..3];var s=m.Value(osc+"State");return s!=null&&(s.EndsWith("_ON",StringComparison.OrdinalIgnoreCase)||s.Contains("BYPASS",StringComparison.OrdinalIgnoreCase));
    }
    // Reject candidate output beyond its graph's actual RCC declaration. When an active voltage
    // range imposes a narrower value the conditional RefParameter takes precedence.
    static string? Constraint(Model m,out Stm32OfficialClockNode? repair,bool explicitResolve=false)
    {
        repair=null;
        if(m.PhysicalFamilyName is {} actualFamily&&m.Value("FamilyName") is {} configuredFamily&&!CI.Equals(actualFamily,configuredFamily))
            return "保存的 RCC 产品等级与所选实际芯片不一致；不能使用错误频率上限。";
        if(CI.Equals(m.Value("PWREXT_OverDrive"),"PWREXT_OverDrive_ACTIVATED")&&Num(m.Value("VDD_VALUE")) is not (>=2.1m))
            return "当前配置需要 OverDrive，但供电电压未确认达到 2.1 V。";
        if((m.Edits.Count>0||explicitResolve)&&m.Defs.TryGetValue("FLatency",out var flashRules)&&flashRules.Any(r=>r.Conditions.Count>0)
            &&!m.SystemFields.ContainsKey("FLatency"))
            return "无法由当前电压、时钟和芯片条件确定 Flash 等待周期。";
        // The H72x/H73x database requires a physical CPU_FREQ_BOOST option byte above 520 MHz.
        // Do not infer its programmed state from a desktop project, and never program it.
        if((m.Device.Entry.ReferenceName.StartsWith("STM32H72",StringComparison.OrdinalIgnoreCase)||
            m.Device.Entry.ReferenceName.StartsWith("STM32H73",StringComparison.OrdinalIgnoreCase))&&
            m.Computed.GetValueOrDefault("CpuClockFreq_Value")>520000000)
            return "超过 520 MHz 需额外确认硬件 CPU_FREQ_BOOST 状态，未应用。";
        var active=new HashSet<string>(CI);var activeFields=new HashSet<string>(CI);
        void Visit(Stm32OfficialClockNode n){
            if(!active.Add(n.Id))return;
            if(n.Kind.Equals("output",StringComparison.OrdinalIgnoreCase)||n.Kind.Equals("activeOutput",StringComparison.OrdinalIgnoreCase))foreach(var key in m.Keys(n))activeFields.Add(key);
            foreach(var i in m.Inputs(n)){
                if((CI.Equals(n.Kind,"multiplexor")||CI.Equals(n.Kind,"xbar"))&&!CI.Equals(i.RefValue,m.Value(m.Key(n))))continue;
                if(m.Schema.Signals.TryGetValue(i.Signal,out var signalField))activeFields.Add(signalField);
                Visit(m.Nodes[i.From]);}}
        foreach(var n in m.Nodes.Values.Where(n=>CI.Equals(n.Kind,"activeOutput")||CI.Equals(n.Kind,"output"))){
            var flags=n.Enable.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            if(flags.Length>0&&!flags.Any(k=>m.Flag(k)==true))continue;
            // A readout on an intermediate PLL/RTC branch may deliberately show the idle
            // arithmetic frequency. Only consumers select whether that path is constrained.
            if(flags.Length==0&&!CI.Equals(n.Kind,"activeOutput")&&n.Outputs.Count>0)continue;
            Visit(n);}
        // Trace the actually selected path for the system/bus and explicitly active
        // consumers, not every idle readout in the drawing. Reject an imported graph
        // that selected an external source which is still disabled.
        if(m.Edits.Count!=0||explicitResolve){
            var checkedIds=new HashSet<string>(CI);
            string? VerifySource(Stm32OfficialClockNode n){
                if(!checkedIds.Add(n.Id))return null;
                var k=m.Key(n);
                if(!EnabledSource(m,k))return k+"：所需外部振荡源未启用，原配置未改。";
                foreach(var i in m.Inputs(n)){
                    if((CI.Equals(n.Kind,"multiplexor")||CI.Equals(n.Kind,"xbar"))&&!CI.Equals(i.RefValue,m.Value(k)))continue;
                    if(VerifySource(m.Nodes[i.From]) is {} error)return error;
                }return null;
            }
            foreach(var n in m.Nodes.Values.Where(n=>CI.Equals(n.Kind,"output")||CI.Equals(n.Kind,"activeOutput"))){
                var key=m.Key(n);bool main=CI.Equals(key,"SYSCLKFreq_VALUE")||CI.Equals(key,"HCLKFreq_Value");
                if(!main&&!n.Enable.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Any(f=>m.Flag(f)==true))continue;
                if(m.Eval(n.Id)==null)return key+"：启用的时钟路径不能独立求值，原配置未改。";
                if(VerifySource(n) is {} failure)return failure;
            }
        }
        foreach(var (k,v) in m.Computed)
        {
            if(!activeFields.Contains(k))continue;
            var p=m.Rule(k);if(p==null)continue;
            if((Num(p.Maximum) is {} max&&max>0&&v>max)||(Num(p.Minimum) is {} min&&min>0&&v<min))
            {
                if(Num(p.Maximum) is {} upper&&upper>0&&v>upper)
                    repair=m.Nodes.Values.FirstOrDefault(n=>CI.Equals(m.Key(n),k)&&
                        (k.StartsWith("APB",StringComparison.OrdinalIgnoreCase)||k.StartsWith("HCLK",StringComparison.OrdinalIgnoreCase)
                        ||k.StartsWith("FCLK",StringComparison.OrdinalIgnoreCase)||k.StartsWith("AHB",StringComparison.OrdinalIgnoreCase))
                        &&m.Inputs(n).Select(i=>i.From).Distinct(CI).Count()==1&&CI.Equals(m.Nodes[m.Inputs(n)[0].From].Kind,"devisor"));
                return $"{k}: {F(v)} Hz 不在允许范围 {p.Minimum}–{p.Maximum} Hz 内。";
            }
        }
        return null;
    }
    static bool ValidatePlan(Model m,string field,decimal target,out string error,Func<bool>? prepare=null)
    {
        error="";for(int step=0;step<10;step++)
        {
            m.Recompute();
            if(!m.Computed.TryGetValue(field,out var actual)||!Equal(actual,target)){error="未得到精确目标频率。";return false;}
            // Repairing an AHB/APB divider can select a different voltage/range rule.
            if(prepare!=null&&!prepare())return false;
            var fail=Constraint(m,out var repair);if(fail==null)return true;error=fail;
            if(repair==null||CI.Equals(m.Key(repair),field))return false;
            var inputs=m.Inputs(repair);if(inputs.Length!=1)return false;
            var divider=m.Nodes[inputs[0].From];if(!CI.Equals(divider.Kind,"devisor")||Stm32ClockReadback.IsEditLocked(divider,m.Original,m.Parameters,true,out _))return false;
            var k=m.Key(divider);decimal? fac=m.Mult(divider);
            var next=Factors(m,k).FirstOrDefault(x=>x>fac);if(next<=0||Encode(m,k,next) is not {} raw)return false;
            Set(m,k,raw);
        }return false;
    }

    /// <summary>Match an editable intermediate frequency by changing real source/mux/divider
    /// registers. Only a separately re-evaluated complete native plan can commit.</summary>
    public static string ApplyTarget(Stm32OfficialDatabase db,Stm32OfficialDevice d,string ioc,string nodeId,string field,decimal hz) =>
        ApplyTarget(db,d,ioc,nodeId,field,hz,CancellationToken.None);

    public static string ApplyTarget(Stm32OfficialDatabase db,Stm32OfficialDevice d,string ioc,string nodeId,string field,decimal hz,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(hz<=0||hz>1000000000000m)throw new InvalidDataException("目标必须是有效的正频率。");
        var m=new Model(db,d,ioc);
        if(!m.Nodes.TryGetValue(nodeId,out var output)||!CI.Equals(output.Kind,"activeOutput")||!m.Keys(output).Contains(field,CI))throw new InvalidDataException("此节点不是可求解的活动频率输出。");
        Guard(m,ioc,output);m.Recompute();
        // Initial operating voltage may constrain this output below its achievable
        // product limit. Search up to the widest declared range, then independently
        // validate the resulting voltage, revision, source and bus constraints.
        var maxima=(m.Defs.GetValueOrDefault(field)??[]).Select(p=>Num(p.Maximum)).Where(x=>x>0).ToArray();
        if(maxima.Length>0&&hz>maxima.Max())throw new InvalidDataException("目标超过本芯片此节点的时钟范围。");
        if(m.Computed.TryGetValue(field,out var old)&&Equal(hz,old))return ioc;
        if(hz>520000000&&(CI.Equals(field,"D1CPREFreq_Value")||CI.Equals(field,"CpuClockFreq_Value"))
            &&m.Parameters.Any(p=>p.Name.Equals("CpuClockFreq_Value",StringComparison.OrdinalIgnoreCase)&&p.Label.Contains("CPU_FREQ_BOOST",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("此型号超过 520 MHz 需要确认 Flash 的 CPU_FREQ_BOOST 选项字；本地工程无法验证硬件状态，原配置未改。");
        var tryBudget=18000;string detail="";string firstExactFailure="";string? solved=null;
        // On a new H723 project enabling FDCAN allocates pins, not a CAN bit rate.
        // The PLL1Q readout is a shared diagnostic; relax it only while this
        // otherwise default peripheral is its sole enabled consumer. Never
        // change an explicitly configured divider, kernel source, or bit timing.
        m.Nodes.TryGetValue("DIVQ1",out var fdDivider);
        var freshFd=d.ClockTree=="STM32H723" && field=="D1CPREFreq_Value"
            && m.ActiveIps.Any(ip=>ip.StartsWith("FDCAN",StringComparison.OrdinalIgnoreCase))
            && m.ActiveIps.All(ip=>ip.StartsWith("FDCAN",StringComparison.OrdinalIgnoreCase)||ip is "RCC" or "SYS" or "NVIC" or "CORTEX_M7" or "MEMORYMAP" or "GPIO" or "PWR")
            && !m.Original.Keys.Any(key=>key.StartsWith("FDCAN",StringComparison.OrdinalIgnoreCase))
            && !m.Listed.Contains("DIVQ1") && !m.Listed.Contains("FDCANCLockSelection")
            && !m.Original.ContainsKey("RCC.DIVQ1") && !m.Original.ContainsKey("RCC.FDCANCLockSelection")
            && CI.Equals(m.Value("FDCANCLockSelection"),"RCC_FDCANCLKSOURCE_PLL") && fdDivider!=null
            && !Stm32ClockReadback.IsEditLocked(fdDivider,m.Original,m.Parameters,true,out _)
            && !Stm32ClockReadback.HasUnverifiedCompositeWrite(fdDivider,m.Key(fdDivider))
            && m.Nodes.TryGetValue("DIVQ1output",out var fdReadout)
            && fdReadout.Enable.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                .Where(flag=>m.Flag(flag)==true).All(flag=>CI.Equals(flag,"FDCANEnable"));
        bool BoundNewFd()
        {
            if(!freshFd)return true;
            if(Num(m.Rule("FDCANFreq_Value")?.Maximum) is not >0m || m.Eval("FDCANoutput") is not >0m)return false;
            var limit=Num(m.Rule("FDCANFreq_Value")!.Maximum)!.Value;
            if(m.Eval("FDCANoutput")<=limit)return true;
            var parents=m.Inputs(fdDivider!).Select(x=>x.From).Distinct(CI).ToArray();
            if(parents.Length!=1 || m.Eval(parents[0]) is not (>0 and {} source))return false;
            var key=m.Key(fdDivider!);var minimum=decimal.Ceiling(source/limit);
            var factor=Factors(m,key).FirstOrDefault(x=>x>=minimum);
            if(factor<=0||Encode(m,key,factor) is not {} raw)return false;
            Set(m,key,raw);m.Recompute();
            return m.Eval("FDCANoutput") is >0 and {} actual && actual<=limit;
        }
        var originalProtection=m.Nodes.Values.Where(n=>!CI.Equals(n.Id,nodeId)&&m.HasActiveConsumer(n)&&(n.Kind is "output" or "activeOutput"))
            .Where(n=>!freshFd || n.Id is not ("DIVQ1output" or "FDCANoutput"))
            .Where(n=>!m.ClockPathContains(output,n.Id)&&!m.ClockPathContains(n,output.Id)&&!m.Inputs(output).Any(i=>m.ClockPathContains(n,i.From)))
            .Select(n=>(Node:n,Hz:m.Eval(n.Id))).Where(x=>x.Hz.HasValue).ToArray();
        bool simpleOnly=true;
        bool KeepIndependent()
        {
            foreach(var keep in originalProtection){
                if(m.Eval(keep.Node.Id) is {} now&&Equal(now,keep.Hz!.Value))continue;
                var pre=new Dictionary<string,string>(m.Edits,CI);
                var seen=new HashSet<string>(CI);var current=keep.Node;
                bool repaired=false;
                // Retune only an existing divider within this already-selected independent
                // consumer path. Never switch its source, alter a locked/compound field,
                // or change the requested clock. USB PLLQ at CPU168 is a common case.
                while(seen.Add(current.Id)){
                    var ins=m.Inputs(current);
                    if(CI.Equals(current.Kind,"multiplexor"))
                        ins=ins.Where(i=>CI.Equals(i.RefValue,m.Value(m.Key(current)))).ToArray();
                    var origins=ins.Select(i=>i.From).Distinct(CI).ToArray();
                    if(origins.Length!=1)break;
                    var upstream=m.Nodes[origins[0]];
                    if(CI.Equals(current.Kind,"devisor")&&m.Eval(upstream.Id) is >0 and {} source
                        &&m.Eval(keep.Node.Id) is >0 and {} consumer&&m.Eval(current.Id) is >0 and {} dividerOut
                        &&!Stm32ClockReadback.IsEditLocked(current,m.Original,m.Parameters,true,out _)
                        &&!Stm32ClockReadback.HasUnverifiedCompositeWrite(current,m.Key(current))){
                        var key=m.Key(current);
                        var requestedOut=dividerOut*keep.Hz!.Value/consumer;
                        if(requestedOut>0&&Encode(m,key,source/requestedOut) is {} raw){
                            Set(m,key,raw);m.Recompute();
                            if(m.Computed.TryGetValue(field,out var target)&&Equal(target,hz)&&m.Eval(keep.Node.Id) is {} exact&&Equal(exact,keep.Hz.Value)){
                                repaired=true;break;
                            }
                            Restore(m,pre);m.Recompute();
                        }
                    }
                    // Once past a multipler, the independent path shares a generating
                    // oscillator. Do not adjust its upstream source for preservation.
                    if(current.Kind is "multiplicator" or "multiplicatorfrac" or "fractional")break;
                    current=upstream;
                }
                if(!repaired){detail=keep.Node.Id+" 的独立已启用时钟无法保持；原配置未改。";if(firstExactFailure.Length==0)firstExactFailure=detail;return false;}
            }
            return originalProtection.All(keep=>m.Eval(keep.Node.Id) is {} actual&&Equal(actual,keep.Hz!.Value));
        }
        bool Finish(){
            var pre=new Dictionary<string,string>(m.Edits,CI);
            if(freshFd){
                m.Recompute();
                if(!m.Computed.TryGetValue(field,out var current)||!Equal(current,hz)||!BoundNewFd()){Restore(m,pre);return false;}
            }
            if(originalProtection.Length>0){
                m.Recompute();
                if(!m.Computed.TryGetValue(field,out var target)||!Equal(target,hz)){Restore(m,pre);return false;}
                if(!KeepIndependent()){Restore(m,pre);return false;}
            }
            if(!ValidatePlan(m,field,hz,out var why,freshFd?BoundNewFd:null)){
                if(why.Length>0){detail=why;if(firstExactFailure.Length==0&&!why.StartsWith("未得到精确"))firstExactFailure=why;}
                Restore(m,pre);return false;
            }
            if(!originalProtection.All(keep=>m.Eval(keep.Node.Id) is {} actual&&Equal(actual,keep.Hz!.Value))){
                detail="关联总线修复与已启用独立时钟冲突，原配置未改。";if(firstExactFailure.Length==0)firstExactFailure=detail;Restore(m,pre);return false;
            }
            solved=m.Write(ioc);return true;
        }
        bool Walk(string id,decimal want,HashSet<string> path,int depth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(--tryBudget<0||depth>25||want<=0||want>1000000000000m||path.Contains(id)||!m.Nodes.TryGetValue(id,out var n))return false;
            if(m.Eval(id) is {} existing&&Equal(existing,want)&&Finish())return true;
            var branch=new HashSet<string>(path,CI){id};string k=m.Key(n),kind=n.Kind.ToLowerInvariant();
            var ins=m.Inputs(n);var pre=new Dictionary<string,string>(m.Edits,CI);
            if(Stm32ClockReadback.HasUnverifiedCompositeWrite(n,k))return false;
            if(kind is "output" or "activeoutput")return ins.Length==1&&Walk(ins[0].From,want,branch,depth+1);
            if(kind=="distinctvalssource"){
                var rule=m.Rule(k);
                if(rule==null||Stm32ClockReadback.IsEditLocked(n,m.Original,m.Parameters,true,out _))return false;
                decimal scale=rule.Unit.Trim().ToUpperInvariant() switch{"HZ"=>1m,"KHZ"=>1000m,"MHZ"=>1000000m,_=>0m};
                if(scale==0)return false;
                foreach(var choice in rule.Choices.Where(c=>ChoiceEnabled(m,rule,c)&&Num(c.Label)*scale==want)){
                    Set(m,k,choice.Value);if(Finish())return true;Restore(m,pre);
                }
                return false;
            }
            if(kind=="multiplexor"){
                var current=m.Value(k);var rule=m.Rule(k);var opts=rule?.Choices;
                foreach(var i in ins.OrderByDescending(i=>CI.Equals(i.RefValue,current)).ThenByDescending(i=>m.Nodes[i.From].Kind.Contains("source",StringComparison.OrdinalIgnoreCase))){
                    if(tryBudget<0)break;
                    if(!CI.Equals(i.RefValue,current)){if(i.RefValue.Length==0||opts==null||!opts.Any(c=>CI.Equals(c.Value,i.RefValue)&&ChoiceEnabled(m,rule!,c)))continue;
                        if(!EnabledSource(m,m.Key(m.Nodes[i.From])))continue;Set(m,k,i.RefValue);}
                    if(Walk(i.From,want,branch,depth+1))return true;Restore(m,pre);
                }return false;}
            if(kind is not ("devisor" or "multiplicator" or "multiplicatorfrac"))return false;
            if(simpleOnly&&(kind is "multiplicator" or "multiplicatorfrac"))return false;
            if(k.Length==0||ins.Length==0)return false;
            // Conditional timer multiplier is a consequence of the APB divider, not a writable register.
            var fractional=ins.Where(i=>CI.Equals(m.Nodes[i.From].Kind,"fractional")).DistinctBy(i=>i.From,CI).ToArray();
            var parents=ins.Where(i=>!CI.Equals(m.Nodes[i.From].Kind,"fractional")).DistinctBy(i=>i.From,CI).ToArray();
            if(parents.Length!=1||fractional.Length>1)return false;
            if(kind=="multiplicatorfrac"&&fractional.Length!=1)return false;
            decimal? fract=fractional.Length==0?0:m.Eval(fractional[0].From);if(fract==null)return false;
            string parent=parents[0].From;decimal? source=m.Eval(parent),currentFactor=m.Mult(n);if(currentFactor==null)return false;
            var opts2=Factors(m,k);
            if(kind is "multiplicator" or "multiplicatorfrac"){
                // A PLL VCO can never exceed the widest documented active VCO range,
                // regardless of which of its legal voltage/input variants is selected.
                // This eliminates e.g. a 1040MHz intermediate when solving H723 520MHz.
                var ranges=(n.OutputConnections??[]).Select(o=>m.Schema.Signals.GetValueOrDefault(o.Signal))
                    .Where(f=>f!=null&&f.Contains("VCO",StringComparison.OrdinalIgnoreCase)&&f.Contains("Output",StringComparison.OrdinalIgnoreCase))
                    .SelectMany(f=>m.Defs.GetValueOrDefault(f!)??[]).ToArray();
                var limits=ranges.Select(d=>Num(d.Maximum)).Where(v=>v>0).ToArray();
                var mins=ranges.Select(d=>Num(d.Minimum)).Where(v=>v>0).ToArray();
                if(limits.Length>0&&want>limits.Max()||mins.Length>0&&want<mins.Min())return false;
            }
            var isTimer=kind=="multiplicator"&&k.Contains("tim",StringComparison.OrdinalIgnoreCase);
            if(!isTimer&&source>0){
                var ideal=kind=="devisor"?source.Value/want:want/source.Value-fract.Value;
                if(ideal>0&&Encode(m,k,ideal) is {} exact){Set(m,k,exact);if(Finish())return true;Restore(m,pre);}
                if(kind=="multiplicatorfrac"&&fractional.Length==1){
                    var fn=m.Nodes[fractional[0].From];var fk=m.Key(fn);if(m.Defs.GetValueOrDefault(fk)?.Any(p=>Num(p.Maximum)==8191)==true){
                       var whole=decimal.Floor(want/source.Value);var part=(want/source.Value-whole)*8192m;
                       if(whole>0&&Encode(m,k,whole) is {} w&&part==decimal.Truncate(part)&&Encode(m,fk,part) is {} f){
                           Set(m,k,w);Set(m,fk,f);if(Finish())return true;Restore(m,pre);}}}
            }
            // Closed form for a PLL multiplier fed by a writable input divider. Try
            // each declared M and solve N directly; this is exhaustive for that pair
            // with the current upstream source and fraction, and avoids N×M nesting.
            if(!isTimer&&(kind is "multiplicator" or "multiplicatorfrac")&&CI.Equals(m.Nodes[parent].Kind,"devisor")){
                var divider=m.Nodes[parent];var dk=m.Key(divider);
                var upstream=m.Inputs(divider).Select(i=>i.From).Distinct(CI).ToArray();
                if(upstream.Length==1&&m.Eval(upstream[0]) is >0 and {} baseHz
                    &&!Stm32ClockReadback.IsEditLocked(divider,m.Original,m.Parameters,true,out _)
                    &&!Stm32ClockReadback.HasUnverifiedCompositeWrite(divider,dk)){
                    var present=m.Mult(divider);var divisors=Factors(m,dk);
                    foreach(var dv in new[]{present??0}.Concat(divisors).Where(x=>x>0).Distinct()){
                        cancellationToken.ThrowIfCancellationRequested();
                        if(Encode(m,dk,dv) is not {} de)continue;
                        decimal ideal=want*dv/baseHz-fract.Value;
                        if(ideal<=0||Encode(m,k,ideal) is not {} nu)continue;
                        Set(m,dk,de);Set(m,k,nu);
                        if(Finish())return true;Restore(m,pre);
                    }
                }
            }
            // Keep current divider first, then try legal smaller alternatives. At PLL N we
            // ordinarily solve its numerator directly, but may also adjust its input divider.
            var choices=isTimer?new[]{currentFactor.Value}:new[]{currentFactor.Value}.Concat(opts2).Distinct().ToArray();
            foreach(var f in choices){
                if(tryBudget<0)break;
                if(f!=currentFactor){if(Encode(m,k,f) is not {} encoded)continue;Set(m,k,encoded);}
                decimal needed=kind=="devisor"?want*f:want/(f+fract.Value);
                if(Walk(parent,needed,branch,depth+1))return true;Restore(m,pre);
            }return false;
        }
        bool found=Walk(nodeId,hz,new(CI),0);
        if(!found){
            simpleOnly=false;tryBudget=18000;Restore(m,new(CI));found=Walk(nodeId,hz,new(CI),0);
        }
        if(!found||solved==null){
            if(firstExactFailure.Length>0)detail=firstExactFailure;
            if(tryBudget<0)throw new InvalidDataException("已尝试大量合法组合但搜索尚未穷尽；暂未证明目标不可达，原配置未改。"+detail);
            throw new InvalidDataException("在该芯片已支持的时钟源、分频和 PLL 限制内找不到精确解；原配置未改。"+detail);
        }
        return solved;
    }
    public static string ApplyAction(Stm32OfficialDatabase db,Stm32OfficialDevice d,string ioc,Stm32OfficialAction a)
    {
        var m=new Model(db,d,ioc);Guard(m,ioc);
        if(Stm32ClockReadback.CheckActionLocks(m.Graph,a,m.Original,m.Parameters) is {} lockError)throw new InvalidDataException(lockError);
        if(a.Kind==Stm32OfficialActionKind.ClockResolve){m.Recompute();if(Constraint(m,out _,explicitResolve:true) is {} bad)throw new InvalidDataException(bad);return m.Write(ioc,requireCompleteHistoricalClock:true);}
        if(a.Kind is not (Stm32OfficialActionKind.Clock or Stm32OfficialActionKind.IpParameter)||a.Kind==Stm32OfficialActionKind.IpParameter&&!CI.Equals(a.Target,"RCC"))
            throw new InvalidDataException("这不是本地时钟参数操作。");
        string k=a.Name,raw=a.Kind==Stm32OfficialActionKind.Clock&&a.Extra.Length>0?a.Extra:a.Value;
        if(CI.Equals(a.Target,"hclk")&&Num(raw) is {} target){var output=m.Nodes.Values.FirstOrDefault(n=>CI.Equals(n.Kind,"activeOutput")&&m.Keys(n).Contains("HCLKFreq_Value",CI))??throw new InvalidDataException("此型号没有 HCLK 目标节点。");return ApplyTarget(db,d,ioc,output.Id,"HCLKFreq_Value",target);}
        if(m.Derived.Contains(k))throw new InvalidDataException("计算结果不能作为寄存器直接写入。");
        if(CI.Equals(k,"FamilyName")&&m.PhysicalFamilyName is {} family&&!CI.Equals(raw,family))throw new InvalidDataException("不能改写器件的物理产品等级。");
        var matches=m.Nodes.Values.Where(n=>CI.Equals(n.Id,a.Target)||m.Keys(n).Contains(k,CI)).ToArray();
        if(!m.Defs.ContainsKey(k)||matches.Any(n=>Stm32ClockReadback.IsEditLocked(n,m.Original,m.Parameters,true,out _)||Stm32ClockReadback.HasUnverifiedCompositeWrite(n,k)))throw new InvalidDataException("未识别或锁定的 RCC 参数。");
        var p=m.Rule(k);
        if(p==null||!Stm32ClockReadback.IsDeclaredValue([p],k,raw)||(p.Choices.Count>0&&!p.Choices.Any(c=>CI.Equals(c.Value,raw)&&ChoiceEnabled(m,p,c))))throw new InvalidDataException("RCC 值不符合当前型号的可选项或取值范围："+k);
        if(matches.Any(n=>CI.Equals(n.Kind,"fixedsource")))throw new InvalidDataException("固定内部时钟源不可修改。");
        if(matches.Any(n=>CI.Equals(n.Kind,"multiplexor")&&m.Inputs(n).Any(i=>CI.Equals(i.RefValue,raw)&&!EnabledSource(m,m.Key(m.Nodes[i.From])))))throw new InvalidDataException("所选外部时钟源尚未启用。");
        Set(m,k,raw);m.Recompute();if(Constraint(m,out _) is {} err)throw new InvalidDataException(err);
        return m.Write(ioc);
    }
}