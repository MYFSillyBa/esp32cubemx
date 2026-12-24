namespace ESP32CubeMX.Core;

/// <summary>Compare explicit, ordinary GPIO writes to the official saved IOC. Never rewrites an IOC.</summary>
public static class Stm32GpioReadback
{
    public static IReadOnlyList<string> Check(IEnumerable<Stm32OfficialAction> actions, string snapshot,
        IReadOnlyDictionary<string,string> values, Func<string,string,string,string?>? declaredDefault = null)
    {
        var requested = new Dictionary<string,Dictionary<string,string>>(StringComparer.Ordinal);
        foreach (var a in actions)
        {
            if (a.Kind == Stm32OfficialActionKind.ClearPinout) { requested.Clear(); continue; }
            var pin = a.Target.Trim();
            // Noncanonical pad names already use the stricter, full-name alias verification path.
            if (!Stm32CubeMxEngine.CanAddressPinToken(pin)) continue;
            if (a.Kind == Stm32OfficialActionKind.Pin && string.IsNullOrWhiteSpace(a.Name))
            { requested.Remove(pin); continue; }
            if (a.Kind != Stm32OfficialActionKind.GpioParameter || a.Name == "GPIO_Label") continue;
            if (!requested.TryGetValue(pin, out var edits)) requested[pin] = edits = new(StringComparer.Ordinal);
            edits[a.Name.Trim()] = a.Value.Trim();
        }

        var errors = new List<string>();
        if (requested.Count == 0) return errors;
        var active = Stm32IocDocument.ActivePins(snapshot);
        foreach (var (pin, edits) in requested)
        {
            if (!active.TryGetValue(pin, out var signal))
            { errors.Add($"官方快照没有分配引脚 {pin}，无法核验其 GPIO 参数。"); continue; }
            foreach (var (field, expected) in edits)
            {
                var key = pin + "." + field;
                var actual = Stm32IocDocument.GetValue(values, key);
                // CubeMX may omit a default. Never treat an unknown/ambiguous default as a match.
                actual ??= declaredDefault?.Invoke(pin, signal, field);
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                    errors.Add($"官方引脚参数 {key} 读回不一致：期望 {expected}，实际 {actual ?? "未记录，且无法确认默认值"}。");
            }
        }
        return errors;
    }

    internal static IReadOnlyList<string> Check(Stm32OfficialProject project, Stm32OfficialDevice device,
        Stm32OfficialDatabase db, string snapshot, IReadOnlyDictionary<string,string> values)
    {
        // Consult mode data only when the saved snapshot actually omits a requested field.
        var byPad = new Dictionary<string,IReadOnlyDictionary<string,string>>(StringComparer.Ordinal);
        Stm32OfficialIpProfile? profile = null;
        string? Default(string pin, string signal, string field)
        {
            if (!byPad.TryGetValue(pin, out var defaults))
            {
                var known = new Dictionary<string,string>(StringComparer.Ordinal);
                byPad[pin] = defaults = known;
                var pad = device.Pins.FirstOrDefault(p => p.Name == pin && p.IsIo && !p.IsVirtual);
                var gpio = device.Peripherals.FirstOrDefault(ip => ip.Name == "GPIO");
                if (pad is null || gpio is null) return null;
                profile ??= db.LoadProfile(gpio);
                var options = Stm32OfficialPinEditing.Choices(pad)
                    .Where(c => c.Value.Length > 0 && Stm32OfficialPinEditing.MatchesSnapshotSignal(c.Value, signal, values)).ToArray();
                if (options.Length != 1) return null;
                foreach (var spec in Stm32PinGpioFields.For(profile, options[0]))
                {
                    var name = spec.Parameter.Name;
                    // A repeated/conditional mode description is not evidence of the effective default.
                    var declarations = profile.Parameters.Where(p => p.Name == name).ToArray();
                    var candidate = spec.Parameter.DefaultValue;
                    if (candidate.Length != 0 && declarations.Any(p => p.Conditions.Count == 0) &&
                        declarations.All(p => p.DefaultValue == candidate) &&
                        spec.Choices.Any(c => c.Value == candidate && string.IsNullOrWhiteSpace(c.Condition)))
                        known[name] = candidate;
                }
            }
            return defaults.TryGetValue(field, out var value) ? value : null;
        }
        return Check(project.Actions, snapshot, values, Default);
    }
}
