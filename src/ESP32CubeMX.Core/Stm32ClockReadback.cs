using System.Globalization;

namespace ESP32CubeMX.Core;

public sealed record Stm32ClockChange(bool Succeeded, Stm32OfficialProject? Project, string Log, IReadOnlyList<string> Errors);

/// <summary>The official snapshot is the only source of computed frequencies. No synthetic defaults
/// are substituted for missing derived values, and the raw value and display units stay separate.</summary>
public static class Stm32ClockReadback
{
    public static IReadOnlyDictionary<string,string> Fields(string ioc) =>
        new Dictionary<string,string>(Stm32IocDocument.Parse(ioc),StringComparer.OrdinalIgnoreCase);

    public static string? Raw(IReadOnlyDictionary<string,string> values,string field)
    {
        var key="RCC."+field;
        if(values.TryGetValue(key,out var direct)&&!string.IsNullOrWhiteSpace(direct))return direct;
        return values.TryGetValue(key+".Ext",out var ext)&&!string.IsNullOrWhiteSpace(ext)?ext:null;
    }

    private static IEnumerable<string> LockKeys(Stm32OfficialClockNode node) =>
        (node.LockParameter??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
    private static IEnumerable<string> SecureKeys(Stm32OfficialClockNode node)=>
        (node.SecureParameter??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);

    // refSecure/isTZRes mark security resources; they are not refLock controls and must
    // never be written or interpreted as proof that this tool may change access policy.
    // Only an explicitly confirmed non-TrustZone context with no contradictory security
    // flag allows these annotated nodes to take the regular official transaction path.
    private static bool SecurityAccessConfirmed(Stm32OfficialClockNode node,IReadOnlyDictionary<string,string> values,bool confirmed)
    {
        var keys=SecureKeys(node).ToArray();
        if(!node.IsTrustZoneResource&&keys.Length==0)return true;
        if(!confirmed||!ExplicitNonTrustZone(values))return false;
        foreach(var key in keys)
        foreach(var suffix in new[]{"",".Ext"})
            if(values.TryGetValue("RCC."+key+suffix,out var state)&&!FalseValue(state))return false;
        return true;
    }

    private static bool FalseValue(string? value) =>
        value?.Trim().Equals("false",StringComparison.OrdinalIgnoreCase)==true||value?.Trim()=="0";
    private static bool ExplicitNonTrustZone(IReadOnlyDictionary<string,string> values)
    {
        var keys=new[]{"Mcu.ContextProject","Mcu.ContextProject.Ext"};
        var found=keys.Where(values.ContainsKey).Select(k=>values[k]).ToArray();
        return found.Length>0&&found.All(v=>v.Trim()==Stm32OfficialTrustZone.DisabledContext);
    }
    private static bool RawLockFalse(string key,IReadOnlyDictionary<string,string> values,
        IEnumerable<Stm32OfficialParameter> definitions,bool confirmed)
    {
        if(!confirmed)return false;
        var rawKeys=new[]{"RCC."+key,"RCC."+key+".Ext"};
        var declared=rawKeys.Where(values.ContainsKey).Select(k=>values[k]).ToArray();
        if(declared.Length>0)return declared.All(FalseValue); // both explicit values must agree
        // An official, already-verified non-TrustZone layout with the database's
        // unconditional false declaration establishes this omitted lock as unavailable.
        // Never extrapolate that exception to a secure or unknown project context.
        return ExplicitNonTrustZone(values)&&definitions.Any(p=>p.Name.Equals(key,StringComparison.OrdinalIgnoreCase)&&
            p.Conditions.Count==0&&FalseValue(p.DefaultValue));
    }

    public static bool IsEditLocked(Stm32OfficialClockNode node,IReadOnlyDictionary<string,string> values,
        IEnumerable<Stm32OfficialParameter> definitions,bool confirmed,out string reason)
    {
        foreach(var key in LockKeys(node))
            if(!RawLockFalse(key,values,definitions,confirmed))
            {reason="原厂安全锁启用或当前状态未经确认："+key+"；此项只读。";return true;}
        if(!SecurityAccessConfirmed(node,values,confirmed))
        {
            reason="该节点带有原厂安全资源标记，当前访问权限未经确认；此项只读。";
            return true;
        }
        reason="";return false;
    }

    private static IEnumerable<string> ParameterKeys(Stm32OfficialClockNode node)=>
        node.Parameter.Split([',','/'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);

    public static bool IsTargetLocked(Stm32OfficialClockGraph graph,Stm32OfficialClockNode output,
        IReadOnlyDictionary<string,string> values,IEnumerable<Stm32OfficialParameter> definitions,bool confirmed,out string reason)
    {
        var byId=graph.Nodes.ToDictionary(n=>n.Id,StringComparer.OrdinalIgnoreCase);
        var queue=new Queue<Stm32OfficialClockNode>();queue.Enqueue(output);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while(queue.Count>0)
        {
            var node=queue.Dequeue();if(!seen.Add(node.Id))continue;
            if(IsEditLocked(node,values,definitions,confirmed,out reason))return true;
            // A solver may choose any upstream path. If a lock on that path cannot be
            // confirmed open, do not advertise a writable frequency target.
            foreach(var input in node.Inputs)
                if(byId.TryGetValue(input.From,out var predecessor))queue.Enqueue(predecessor);
        }
        reason="";return false;
    }

    /// <summary>Do not edit a partially bound composite or an unverified wide fractional encoding.
    /// A simple raw numerator with the independently verified standard 8192 denominator is supported.</summary>
    public static bool HasUnverifiedCompositeWrite(Stm32OfficialClockNode node,string field)
    {
        foreach(var reference in node.Parameter.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
        {
            var parts=reference.Split('/',StringSplitOptions.TrimEntries);
            if(parts.Length<2||!parts[0].Equals(field,StringComparison.OrdinalIgnoreCase))continue;
            if(parts.Length!=2||!decimal.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out var denominator)||denominator<=0||denominator>8192)
                return true;
        }
        return false;
    }

    internal static string? CheckActionLocks(Stm32OfficialClockGraph graph,Stm32OfficialAction action,
        IReadOnlyDictionary<string,string> values,IEnumerable<Stm32OfficialParameter> definitions)
    {
        var locked=graph.Nodes.Where(n=>IsEditLocked(n,values,definitions,true,out _)).ToArray();
        var lockKeys=graph.Nodes.SelectMany(n=>LockKeys(n).Concat(SecureKeys(n))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(TryExpected(action,out var field,out _)&&lockKeys.Contains(field))
            return "时钟事务不能改写原厂安全锁或安全属性字段。";
        if(action.Kind==Stm32OfficialActionKind.ClockResolve&&locked.Length>0)
            return "工程存在已锁或未经确认的原厂安全时钟，不能自动重解整棵树。";
        var targets=graph.Nodes.Where(n=>n.Id.Equals(action.Target,StringComparison.OrdinalIgnoreCase)||
            (TryExpected(action,out var name,out _)&&ParameterKeys(n).Contains(name,StringComparer.OrdinalIgnoreCase))).ToArray();
        foreach(var n in targets)
            if(IsEditLocked(n,values,definitions,true,out var reason)||
               (action.Kind==Stm32OfficialActionKind.Clock && (action.Target.Equals("hclk",StringComparison.OrdinalIgnoreCase)||n.Kind.Equals("activeoutput",StringComparison.OrdinalIgnoreCase))&&
                IsTargetLocked(graph,n,values,definitions,true,out reason)))
                return reason;
        if(action.Kind==Stm32OfficialActionKind.Clock&&action.Target.Equals("hclk",StringComparison.OrdinalIgnoreCase)&&targets.Length==0&&locked.Length>0)
            return "不能确认该目标频率的安全锁上游范围。";
        return null;
    }

    internal static string? VerifyLockedFields(Stm32OfficialClockGraph graph,
        IReadOnlyDictionary<string,string> before,IReadOnlyDictionary<string,string> after,IEnumerable<Stm32OfficialParameter> definitions)
    {
        foreach(var key in graph.Nodes.SelectMany(LockKeys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            bool unlockedBefore=RawLockFalse(key,before,definitions,true),unlockedAfter=RawLockFalse(key,after,definitions,true);
            if(unlockedBefore!=unlockedAfter)return "原厂安全锁状态变化："+key+"，工程未修改。";
            if(!unlockedBefore)
                foreach(var suffix in new[]{"",".Ext"})
                {
                    var a=before.GetValueOrDefault("RCC."+key+suffix);
                    var b=after.GetValueOrDefault("RCC."+key+suffix);
                    if(a!=b)return "原厂安全锁状态未保持："+key+"，工程未修改。";
                }
        }
        foreach(var key in graph.Nodes.SelectMany(SecureKeys).Distinct(StringComparer.OrdinalIgnoreCase))
        foreach(var suffix in new[]{"",".Ext"})
            if(before.GetValueOrDefault("RCC."+key+suffix)!=after.GetValueOrDefault("RCC."+key+suffix))
                return "原厂安全资源标记发生变化："+key+"，工程未修改。";
        foreach(var node in graph.Nodes)
            if(SecurityAccessConfirmed(node,before,true)!=SecurityAccessConfirmed(node,after,true))
                return "原厂安全资源上下文未经一致确认："+node.Id+"，工程未修改。";
        foreach(var node in graph.Nodes.Where(n=>IsEditLocked(n,before,definitions,true,out _)))
        foreach(var key in ParameterKeys(node))
        {
            var a=Raw(before,key);var b=Raw(after,key);
            if(a!=b&&!(a is not null&&b is not null&&Equal(a,b)))
                return "该事务会改变受安全锁限制的时钟节点："+node.Id+"，工程未修改。";
        }
        return null;
    }

    internal static bool Equal(string? left,string? right)
    {
        if(left is null||right is null)return false;
        if(string.Equals(left.Trim(),right.Trim(),StringComparison.OrdinalIgnoreCase))return true;
        return decimal.TryParse(left,NumberStyles.Float,CultureInfo.InvariantCulture,out var l)&&
               decimal.TryParse(right,NumberStyles.Float,CultureInfo.InvariantCulture,out var r)&&l==r;
    }

    internal static bool TryExpected(Stm32OfficialAction action,out string field,out string value)
    {
        field="";value="";
        if(action.Kind==Stm32OfficialActionKind.Clock && action.Name.Length!=0&&action.Extra.Length!=0)
        { field=action.Name;value=action.Extra;return true; }
        if(action.Kind==Stm32OfficialActionKind.IpParameter && action.Target.Equals("RCC",StringComparison.OrdinalIgnoreCase)
            && action.Name.Length!=0&&action.Value.Length!=0)
        { field=action.Name;value=action.Value;return true; }
        return false;
    }

    /// <summary>Use the explicitly active oscillator's own simple official condition where
    /// the device defines one. A crystal's fixed range must not inherit a bypass range.</summary>
    public static IReadOnlyList<Stm32OfficialParameter> ActiveOscillatorDefinitions(
        IEnumerable<Stm32OfficialParameter> parameters,string field,IReadOnlyDictionary<string,string> values)
    {
        var definitions=parameters.Where(p=>p.Name.Equals(field,StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach(var osc in new[]{"HSE","LSE"})
        {
            if(!field.Equals(osc+"_VALUE",StringComparison.OrdinalIgnoreCase))continue;
            string? state=Raw(values,osc+"State");
            string? active=state?.Equals("RCC_"+osc+"_ON",StringComparison.OrdinalIgnoreCase)==true?osc+"Oscillator":
                state?.Equals("RCC_"+osc+"_BYPASS",StringComparison.OrdinalIgnoreCase)==true?osc+"Bypass":null;
            if(active is null)break;
            var exact=definitions.Where(p=>p.Conditions.Count==1&&p.Conditions[0].Trim().Trim('(',')')
                .Equals(active,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(exact.Length>0)return exact;
        }
        return definitions;
    }

    internal static bool IsDeclaredValue(IEnumerable<Stm32OfficialParameter> parameters,string field,string expected)
    {
        // Several mode-specific declarations may share a name. The official engine determines
        // which condition applies; locally reject only values outside all declared variants.
        var definitions=parameters.Where(p=>string.Equals(p.Name,field,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(definitions.Length==0)return false;
        foreach(var p in definitions)
        {
            if(p.Choices.Count!=0)
            {
                if(p.Choices.Any(c=>Equal(c.Value,expected)))return true;
                continue;
            }
            bool numeric=p.Type.Contains("int",StringComparison.OrdinalIgnoreCase) ||
                p.Type.Equals("float",StringComparison.OrdinalIgnoreCase) ||p.Type.Equals("double",StringComparison.OrdinalIgnoreCase)||
                decimal.TryParse(p.Minimum,NumberStyles.Float,CultureInfo.InvariantCulture,out _)||
                decimal.TryParse(p.Maximum,NumberStyles.Float,CultureInfo.InvariantCulture,out _);
            if(!numeric)return true;
            if(!decimal.TryParse(expected,NumberStyles.Float,CultureInfo.InvariantCulture,out var n))continue;
            if(p.Type.Contains("int",StringComparison.OrdinalIgnoreCase)&&n!=decimal.Truncate(n))continue;
            if(decimal.TryParse(p.Minimum,NumberStyles.Float,CultureInfo.InvariantCulture,out var lo)&&n<lo)continue;
            if(decimal.TryParse(p.Maximum,NumberStyles.Float,CultureInfo.InvariantCulture,out var hi)&&n>hi)continue;
            return true;
        }
        return false;
    }

    // The installed official CLI explicitly reports an effective default even when its
    // canonical IOC omits RTCClockSelection. Accept that omission ONLY with a unique
    // unconditional declaration and the exact independently queried value after reload.
    internal static bool CanQueryOmittedRtcDefault(Stm32OfficialAction action,
        IEnumerable<Stm32OfficialParameter> parameters)
    {
        if(!TryExpected(action,out var field,out var expected)||!field.Equals("RTCClockSelection",StringComparison.OrdinalIgnoreCase))
            return false;
        var definitions=parameters.Where(p=>p.Name.Equals(field,StringComparison.OrdinalIgnoreCase)).ToArray();
        return definitions.Length==1&&definitions[0].Conditions.Count==0&&
            Equal(definitions[0].DefaultValue,expected)&&definitions[0].Choices.Any(c=>Equal(c.Value,expected));
    }

    internal static bool ExactIpParameterResponse(IReadOnlyList<string>? lines,string field,string expected)
    {
        if(lines is null)return false;
        string command="get ip parameters RCC "+field;
        var normalized=lines.Select(l=>l.Trim()).Where(l=>l.Length>0).ToArray();
        var indexes=normalized.Select((line,index)=>(line,index)).Where(x=>x.line.Equals(command,StringComparison.OrdinalIgnoreCase))
            .Select(x=>x.index).ToArray();
        if(indexes.Length!=1||indexes[0]+2>=normalized.Length)return false;
        int i=indexes[0];
        return normalized[i+1].Equals("RCC: "+field+"=\""+expected+"\"",StringComparison.OrdinalIgnoreCase)&&
            normalized[i+2].Equals("OK",StringComparison.OrdinalIgnoreCase);
    }

    internal static bool RtcClockEnabled(IReadOnlyDictionary<string,string> values) =>
        Raw(values,"RTCEnable") is string enabled && (enabled.Equals("true",StringComparison.OrdinalIgnoreCase)||enabled=="1");

    internal static bool AcceptOmittedRtcDefault(Stm32OfficialAction action,IEnumerable<Stm32OfficialParameter> parameters,
        IReadOnlyDictionary<string,string> values,IReadOnlyList<string>? queryLines)
    {
        return CanQueryOmittedRtcDefault(action,parameters)&&TryExpected(action,out var field,out var expected)&&
            !values.ContainsKey("RCC."+field)&&!values.ContainsKey("RCC."+field+".Ext")&&RtcClockEnabled(values)&&
            ExactIpParameterResponse(queryLines,field,expected);
    }

    internal static string? Verify(Stm32OfficialAction action,IReadOnlyDictionary<string,string> values)
    {
        if(!TryExpected(action,out var field,out var expected))return null;
        var actual=Raw(values,field);
        return Equal(actual,expected)?null:$"RCC.{field} was not confirmed by CubeMX (requested {expected}, returned {actual??"not present"}).";
    }
}
