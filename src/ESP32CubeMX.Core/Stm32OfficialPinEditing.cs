using System.Globalization;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

/// <summary>A legal signal for this physical pin. Value is the official IOC spelling, not display text.</summary>
public sealed record Stm32PinChoice(string Value, string Caption, string Family, int? Alternate = null, string GpioMode = "")
{
    public override string ToString() => Caption;
}

public static class Stm32OfficialPinEditing
{
    private static readonly StringComparer Eq = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex PadNumber = new(@"^P[A-Z]+(?<bit>\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public static IReadOnlyList<Stm32PinChoice> Choices(Stm32OfficialPin pin, string? current = null)
    {
        var choices = new List<Stm32PinChoice> { new("", "未分配", "") };
        var seen = new HashSet<string>(Eq) { "" };
        void Add(string value, string caption, string group, int? af = null, string mode = "")
        {
            if (seen.Add(value)) choices.Add(new(value, caption, group, af, mode));
        }
        var bit = PadNumber.Match(pin.Name).Groups["bit"].Value;
        foreach (var gpio in pin.Signals.Where(s => Eq.Equals(s.Name, "GPIO")))
        foreach (var mode in gpio.IoModes.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var val = mode.ToUpperInvariant() switch
            {
                "INPUT" => "GPIO_Input", "OUTPUT" => "GPIO_Output", "ANALOG" => "GPIO_Analog",
                "EVENTOUT" => "EVENTOUT",
                "EXTI" when bit.Length != 0 => "GPIO_EXTI" + bit,
                "LPINPUT" => "LPGPIO_Input", "LPOUTPUT" => "LPGPIO_Output",
                "EXTI1" when bit.Length != 0 => "GPIO_EXTI1_" + bit,
                "EXTI2" when bit.Length != 0 => "GPIO_EXTI2_" + bit,
                _ => ""
            };
            if (val.Length == 0) continue;
            Add(val, val, "GPIO", null, mode);
        }
        foreach (var s in pin.Signals.Where(s => !Eq.Equals(s.Name, "GPIO")).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            Add(s.Name, s.Name + (s.Alternate is int af ? $" · AF{af}" : ""), s.Name.Split('_')[0], s.Alternate);
        // Never drop a previously saved, official signal just because an older mode XML does not list it.
        if (!string.IsNullOrWhiteSpace(current)) Add(current, current + "（当前配置）", "当前配置");
        return choices;
    }

    public static IReadOnlyDictionary<string,string> Assignments(Stm32OfficialProject project)
    {
        string baseline = string.IsNullOrWhiteSpace(project.VerifiedIoc) ? project.InitialIoc : project.VerifiedIoc;
        var map = new Dictionary<string,string>(Stm32IocDocument.ActivePins(baseline), Eq);
        var doc=Stm32IocDocument.Parse(baseline);
        foreach(var p in map.Keys.ToArray())
            if(map[p].StartsWith("GPXTI",StringComparison.OrdinalIgnoreCase))
                map[p]=SharedSignals(map[p],doc).FirstOrDefault()??map[p];
        foreach (var action in project.Actions)
        {
            if (action.Kind == Stm32OfficialActionKind.ClearPinout) map.Clear();
            else if (action.Kind == Stm32OfficialActionKind.Pin && action.Target.Length != 0)
            {
                if (action.Name.Length == 0) map.Remove(action.Target);
                else map[action.Target] = action.Name;
            }
        }
        return map;
    }

    public static string Parameter(Stm32OfficialProject project, string pin, string name, string fallback = "")
    {
        // Look backwards first: edits not yet validated must already be visible in the inspector.
        for (int i=project.Actions.Count-1; i>=0; --i)
        {
            var a=project.Actions[i];
            if (a.Kind == Stm32OfficialActionKind.ClearPinout) return fallback;
            if (!Eq.Equals(a.Target,pin)) continue;
            if (a.Kind == Stm32OfficialActionKind.GpioParameter && Eq.Equals(a.Name,name)) return a.Value;
            if (a.Kind == Stm32OfficialActionKind.Pin && string.IsNullOrEmpty(a.Name)) return fallback;
        }
        var raw=string.IsNullOrEmpty(project.VerifiedIoc)?project.InitialIoc:project.VerifiedIoc;
        return Stm32IocDocument.GetValue(Stm32IocDocument.Parse(raw), pin+"."+name) ?? fallback;
    }

    public static IReadOnlyDictionary<string,string> Labels(Stm32OfficialProject project)
    {
        string raw=string.IsNullOrEmpty(project.VerifiedIoc)?project.InitialIoc:project.VerifiedIoc;
        var result=new Dictionary<string,string>(Eq);
        const string suffix=".GPIO_Label";
        foreach(var (k,v) in Stm32IocDocument.Parse(raw))
            if(k.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)) result[k[..^suffix.Length]]=v;
        foreach(var a in project.Actions)
            if(a.Kind==Stm32OfficialActionKind.ClearPinout)result.Clear();
            else if(a.Kind==Stm32OfficialActionKind.Pin&&a.Name.Length==0)result.Remove(a.Target);
            else if(a.Kind==Stm32OfficialActionKind.GpioParameter&&Eq.Equals(a.Name,"GPIO_Label"))result[a.Target]=a.Value;
        return result;
    }


    public static bool MatchesSnapshotSignal(string expected, string actual, IReadOnlyDictionary<string,string> ioc)
    {
        if(Eq.Equals(expected,actual))return true;
        if(!actual.StartsWith("GPXTI",StringComparison.OrdinalIgnoreCase)||!expected.StartsWith("GPIO_EXTI",StringComparison.OrdinalIgnoreCase))return false;
        return SharedSignals(actual,ioc).Contains(expected,Eq);
    }

    private static IEnumerable<string> SharedSignals(string shared,IReadOnlyDictionary<string,string> ioc)
    {
        var prefix="SH."+shared+".";
        return ioc.Where(k=>k.Key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&
                    int.TryParse(k.Key.AsSpan(prefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out _))
            .SelectMany(k=>k.Value.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries));
    }

    public static bool Locked(Stm32OfficialProject project, string pin) =>
        project.PinEditLocks?.Any(s => Eq.Equals(s,pin)) == true;

    public static void SetLocked(Stm32OfficialProject project,string pin,bool locked)
    {
        project.PinEditLocks ??= [];
        project.PinEditLocks.RemoveAll(s => Eq.Equals(s,pin));
        if(locked) project.PinEditLocks.Add(pin);
    }

    // The official CLI is line-oriented. Never strip whitespace/brackets from a real pin or
    // substitute an unverified short name: aliasing two different pads would silently misroute.
    public static bool Addressable(string target,string signal="") =>
        Stm32CubeMxEngine.CanAddressPinToken(target) && (signal.Length==0 || Stm32CubeMxEngine.CanAddressPinToken(signal));

    public static bool ValidLabel(string text) => text.Length == 0 ||
        Regex.IsMatch(text, @"^[A-Za-z_][A-Za-z0-9_]{0,127}$", RegexOptions.CultureInvariant);

    /// <summary>Exclusive peripheral signals must never move silently from another pin. GPIO and
    /// EVENTOUT are intentionally shared. EXTI line sharing is left to CubeMX's device validation.</summary>
    public static string? OwnerOf(IReadOnlyDictionary<string,string> map,string pin,Stm32PinChoice choice) =>
        choice.Value.Length==0 || choice.Family=="GPIO" ? null :
        map.FirstOrDefault(x=>!Eq.Equals(x.Key,pin) && Eq.Equals(x.Value,choice.Value)).Key;

    public static bool Same(string? left,string? right) => Eq.Equals(left,right);
}
