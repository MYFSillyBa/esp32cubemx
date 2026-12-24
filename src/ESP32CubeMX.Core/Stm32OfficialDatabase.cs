using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ESP32CubeMX.Core;

public sealed record Stm32DeviceEntry(string Id, string ReferenceName, string DescriptorName, string Rpn, string Family, string Line, string Package);

public sealed record Stm32OfficialSignal(string Name, string IoModes, int? Alternate);

public sealed record Stm32OfficialPin(string Name, string Position, string Type, IReadOnlyList<Stm32OfficialSignal> Signals, string Variant = "")
{
    public bool IsIo => string.Equals(Type, "I/O", StringComparison.OrdinalIgnoreCase);
    public bool IsVirtual => string.Equals(Type, "VIRTUAL", StringComparison.OrdinalIgnoreCase)
        || Position.StartsWith("VIRTUAL", StringComparison.OrdinalIgnoreCase);
    public string DisplayLabel => string.IsNullOrWhiteSpace(Position) ? Name : $"{Name} ({Position})";
}

public sealed record Stm32OfficialIp(string Name, string Instance, string Version, string ConfigFile);

public sealed record Stm32OfficialDevice(Stm32DeviceEntry Entry, string ClockTree, IReadOnlyList<Stm32OfficialPin> Pins, IReadOnlyList<Stm32OfficialIp> Peripherals, IReadOnlyDictionary<string, string> Properties);

public sealed record Stm32OfficialChoice(string Value, string Label, string Condition);

public sealed record Stm32OfficialParameter(string Name, string Label, string Type, string DefaultValue, string Minimum, string Maximum, string Unit, string Group, bool Visible, IReadOnlyList<Stm32OfficialChoice> Choices, IReadOnlyList<string> Conditions, string Display = "", string Description = "");

public sealed record Stm32OfficialMode(string Name, string BaseMode, string HalMode, bool Abstract, IReadOnlyList<string> Parameters, IReadOnlyList<string> Signals, IReadOnlyList<string> Conditions);

public sealed record Stm32OfficialModeOption(string Name, string Label, IReadOnlyList<string> RemoveConditions, IReadOnlyList<string> Diagnostics);
public sealed record Stm32OfficialModeGroup(string Name, string Label, bool Exclusive, bool AllowDisable, IReadOnlyList<Stm32OfficialModeOption> Options);
public sealed record Stm32OfficialIpProfile(Stm32OfficialIp Ip, IReadOnlyList<Stm32OfficialMode> Modes, IReadOnlyList<Stm32OfficialParameter> Parameters, IReadOnlyList<string> Signals, string SourceFile, string? MissingReason, IReadOnlyList<string>? SelectableModes = null, IReadOnlyList<Stm32OfficialModeGroup>? ModeGroups = null);

public sealed record Stm32OfficialClockInput(string Signal, string From, string RefValue);
public sealed record Stm32OfficialClockOutput(string Signal, string To);

public sealed record Stm32OfficialClockNode(string Id, string Kind, string Parameter, string Enable, IReadOnlyList<Stm32OfficialClockInput> Inputs, IReadOnlyList<string> Outputs, int X = 0, int Y = 0, bool IsKey = false, string Orientation = "", string Condition = "", string LockParameter = "", bool IsTrustZoneResource = false, string SecureParameter = "", IReadOnlyList<Stm32OfficialClockOutput>? OutputConnections = null);

public sealed record Stm32OfficialClockLabel(string Id, string Kind, string Text, int X, int Y, string Enable, string Condition = "");

public sealed record Stm32OfficialClockButton(string Id, string Text, string Parameter, int X, int Y, string Condition = "");

public sealed record Stm32OfficialClockBackground(string Name, string ImageName, int X, int Y, string Condition = "", string? ImagePath = null);

public sealed record Stm32OfficialClockGraph(string Name, IReadOnlyList<Stm32OfficialClockNode> Nodes, string SourceFile, string? MissingReason, IReadOnlyList<Stm32OfficialClockLabel>? Labels = null, IReadOnlyList<Stm32OfficialClockButton>? Buttons = null, string? BackgroundImagePath = null, IReadOnlyList<Stm32OfficialClockBackground>? Backgrounds = null);

public sealed class Stm32OfficialDatabase
{
    private static readonly Regex CanonicalPinRegex = new("^P[A-Z][0-9]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex AfRegex = new("^GPIO_AF([0-9]+)_", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private readonly string _installationPath;
    private readonly string _mcuDir;
    private readonly string _ipDir;
    private readonly string _clockDir;
    private readonly IReadOnlyList<Stm32DeviceEntry> _entries;
    private readonly Dictionary<string, Stm32DeviceEntry> _entryById;
    private readonly Dictionary<string, Stm32DeviceEntry> _entryByDescriptor;
    private readonly ConcurrentDictionary<string, Lazy<Stm32OfficialDevice>> _deviceCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<Stm32OfficialIpProfile>> _profileCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<Stm32OfficialClockGraph>> _clockCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<Dictionary<string, int?>>> _gpioAfCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<IReadOnlyDictionary<string, string>> _ipModeIndex;
    private readonly Lazy<IReadOnlyDictionary<string, string>> _clockImages;

    private Stm32OfficialDatabase(string installationPath, string mcuDir, string ipDir, string clockDir, IReadOnlyList<Stm32DeviceEntry> entries)
    {
        _installationPath = installationPath;
        _mcuDir = mcuDir;
        _ipDir = ipDir;
        _clockDir = clockDir;
        _entries = entries;
        _entryById = new Dictionary<string, Stm32DeviceEntry>(StringComparer.OrdinalIgnoreCase);
        _entryByDescriptor = new Dictionary<string, Stm32DeviceEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            _entryById.TryAdd(entry.Id, entry);
            if (!string.IsNullOrWhiteSpace(entry.DescriptorName))
                _entryByDescriptor.TryAdd(entry.DescriptorName, entry);
        }

        _ipModeIndex = new Lazy<IReadOnlyDictionary<string, string>>(BuildIpModeIndex, LazyThreadSafetyMode.ExecutionAndPublication);
        _clockImages = new Lazy<IReadOnlyDictionary<string, string>>(IndexClockImages, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public string InstallationPath => _installationPath;
    public IReadOnlyList<Stm32DeviceEntry> Entries => _entries;

    public static string? DiscoverInstallation()
    {
        var candidates = new List<string>();

        var env = Environment.GetEnvironmentVariable("STM32CUBEMX_PATH");
        if (!string.IsNullOrWhiteSpace(env))
        {
            candidates.Add(env.Trim().Trim('"'));
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        foreach (var root in new[] { programFiles, programFilesX86 })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            candidates.Add(Path.Combine(root, "STMicroelectronics", "STM32Cube", "STM32CubeMX"));
            candidates.Add(Path.Combine(root, "STMicroelectronics", "STM32Cube", "STM32CubeMX", "STM32CubeMX.exe"));
            candidates.Add(Path.Combine(root, "STMicroelectronics", "STM32CubeMX"));
            candidates.Add(Path.Combine(root, "STMicroelectronics", "STM32CubeMX", "STM32CubeMX.exe"));
        }

        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            candidates.Add(Path.Combine(localAppData, "Programs", "STMicroelectronics", "STM32Cube", "STM32CubeMX"));
            candidates.Add(Path.Combine(localAppData, "Programs", "STMicroelectronics", "STM32CubeMX"));
        }

        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            candidates.Add(Path.Combine(userProfile, "STM32CubeMX"));
        }

        candidates.Add("/opt/st/stm32cubemx");
        candidates.Add("/usr/local/STMicroelectronics/STM32CubeMX");
        candidates.Add("/Applications/STMicroelectronics/STM32CubeMX.app/Contents/MacOS");

        foreach (var candidate in candidates)
        {
            var resolved = ResolveInstallationRoot(candidate);
            if (resolved is not null) return resolved;
        }

        return null;
    }

    public static Stm32OfficialDatabase Open(string installationPath)
    {
        if (string.IsNullOrWhiteSpace(installationPath))
            throw new ArgumentException("Installation path is required.", nameof(installationPath));

        var root = ResolveInstallationRoot(installationPath)
            ?? throw new DirectoryNotFoundException($"STM32CubeMX installation with db/mcu/families.xml was not found at '{installationPath}'.");

        var mcuDir = Path.Combine(root, "db", "mcu");
        var ipDir = Path.Combine(mcuDir, "IP");
        var clockDir = Path.Combine(root, "db", "plugins", "clock");
        var entries = ReadEntries(mcuDir);
        return new Stm32OfficialDatabase(root, mcuDir, ipDir, clockDir, entries);
    }

    public Stm32OfficialDevice LoadDevice(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Device id is required.", nameof(id));
        var key = id.Trim();
        if (!_entryById.TryGetValue(key, out var entry))
            throw new KeyNotFoundException($"STM32 device '{id}' was not found in the official database.");

        return LoadDevice(entry);
    }

    public Stm32OfficialDevice LoadDevice(Stm32DeviceEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var cacheKey = $"{entry.Id}|{entry.DescriptorName}";
        return _deviceCache.GetOrAdd(cacheKey, _ => new Lazy<Stm32OfficialDevice>(() => LoadDeviceCore(entry), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    public Stm32OfficialIpProfile LoadProfile(Stm32OfficialIp ip)
    {
        ArgumentNullException.ThrowIfNull(ip);
        var key = $"{ip.Name}|{ip.Version}|{ip.ConfigFile}";
        var cached = _profileCache.GetOrAdd(key, _ => new Lazy<Stm32OfficialIpProfile>(() => LoadProfileCore(ip), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        return ReferenceEquals(cached.Ip, ip) ? cached : cached with { Ip = ip };
    }

    /// <param name="device">MCU descriptor from this installation.</param>
    /// <param name="contextFlags">Confirmed project conditions, e.g. S_SECURE or S_LPBAM_CONF.
    /// Without a selected project context the ordinary (not LPBAM) clock page is shown.</param>
    public Stm32OfficialClockGraph LoadClock(Stm32OfficialDevice device, IReadOnlyDictionary<string, bool>? contextFlags = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        var clockTree = device.ClockTree ?? "";
        var key = string.IsNullOrWhiteSpace(clockTree) ? "<none>" : clockTree;
        var raw = _clockCache.GetOrAdd(key, _ => new Lazy<Stm32OfficialClockGraph>(() => LoadClockCore(clockTree), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        if (raw.Nodes.Count == 0) return raw;

        // Cache predicates only for this descriptor+project context. A shared XML can serve
        // different dies, packages and configurations whose mutually exclusive artwork overlaps.
        var predicates = new Dictionary<string, bool?>(StringComparer.OrdinalIgnoreCase);
        bool? Condition(string condition)
        {
            if (string.IsNullOrWhiteSpace(condition)) return true;
            if (!predicates.TryGetValue(condition, out var known))
                predicates[condition] = known = EvaluateClockCondition(condition, device, contextFlags);
            return known;
        }
        var filtered = raw.Nodes.Where(node => Condition(node.Condition) != false).ToArray();
        var byId = new Dictionary<string, Stm32OfficialClockNode>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var node in filtered)
        {
            if (byId.TryGetValue(node.Id, out var existing))
            {
                byId[node.Id] = existing with
                {
                    Kind = string.IsNullOrWhiteSpace(existing.Kind) ? node.Kind : existing.Kind,
                    Parameter = string.IsNullOrWhiteSpace(existing.Parameter) ? node.Parameter : existing.Parameter,
                    Enable = string.IsNullOrWhiteSpace(existing.Enable) ? node.Enable : existing.Enable,
                    LockParameter = MergeClockLocks(existing.LockParameter, node.LockParameter),
                    IsTrustZoneResource = existing.IsTrustZoneResource || node.IsTrustZoneResource,
                    SecureParameter = MergeClockLocks(existing.SecureParameter, node.SecureParameter),
                    OutputConnections = (existing.OutputConnections ?? []).Concat(node.OutputConnections ?? []).Distinct().ToArray(),
                    Inputs = existing.Inputs.Concat(node.Inputs).GroupBy(i => (i.Signal, i.From, i.RefValue)).Select(g => g.First()).ToArray(),
                    Outputs = existing.Outputs.Concat(node.Outputs).Distinct(StringComparer.Ordinal).ToArray()
                };
            }
            else
            {
                order.Add(node.Id);
                byId[node.Id] = node;
            }
        }
        var labels = (raw.Labels ?? []).Where(label => Condition(label.Condition) != false).ToArray();
        var buttons = (raw.Buttons ?? []).Where(button => Condition(button.Condition) != false).ToArray();
        // An unknown overlay can literally paint over the correct diagram. Use only
        // positively selected overlays and keep their XML order (multiple share a name).
        var backgrounds = (raw.Backgrounds ?? []).Where(bg => Condition(bg.Condition) == true).ToArray();
        return raw with { Nodes = order.Select(id => byId[id]).ToArray(), Labels = labels, Buttons = buttons, Backgrounds = backgrounds };
    }

    private static string MergeClockLocks(string left, string right) =>
        string.Join(",", new[] { left, right }.SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).Distinct(StringComparer.OrdinalIgnoreCase));

    private static bool? EvaluateClockCondition(string expression, Stm32OfficialDevice device, IReadOnlyDictionary<string, bool>? contextFlags)
    {
        var tokens = Regex.Matches(expression, @"!|&|\||\(|\)|[^!&|()\s]+")
            .Cast<Match>().Select(match => match.Value).ToArray();
        if (tokens.Length == 0) return null;
        int position = 0;

        bool? Or()
        {
            var value = And();
            while (position < tokens.Length && tokens[position] == "|")
            {
                position++;
                value = OrValue(value, And());
            }
            return value;
        }
        bool? And()
        {
            var value = Unary();
            while (position < tokens.Length && tokens[position] == "&")
            {
                position++;
                value = AndValue(value, Unary());
            }
            return value;
        }
        bool? Unary()
        {
            if (position >= tokens.Length) return null;
            if (tokens[position] == "!")
            {
                position++;
                var inner = Unary();
                return inner is null ? null : !inner;
            }
            if (tokens[position] == "(")
            {
                position++;
                var inner = Or();
                if (position >= tokens.Length || tokens[position++] != ")") return null;
                return inner;
            }
            return ResolveClockConditionToken(tokens[position++], device, contextFlags);
        }
        var result = Or();
        return position == tokens.Length ? result : null;
    }

    private static bool? OrValue(bool? a, bool? b) =>
        a == true || b == true ? true : a == false && b == false ? false : null;
    private static bool? AndValue(bool? a, bool? b) =>
        a == false || b == false ? false : a == true && b == true ? true : null;

    private static bool? ResolveClockConditionToken(string token, Stm32OfficialDevice device, IReadOnlyDictionary<string, bool>? contextFlags)
    {
        if (contextFlags is not null && contextFlags.TryGetValue(token, out var explicitFlag)) return explicitFlag;
        if (token.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (token.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;

        if (Regex.IsMatch(token, "^DIE[0-9A-F]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return device.Properties.TryGetValue("Die", out var die) ? die.Equals(token, StringComparison.OrdinalIgnoreCase) : null;
        if (token.Equals("S_SINGLE_CORE", StringComparison.OrdinalIgnoreCase))
            return device.Properties.ContainsKey("Core") ? !device.Properties.ContainsKey("Core[1]") : null;
        if (token.Equals("S_LPBAM_CONF", StringComparison.OrdinalIgnoreCase)) return false;
        if (token.Equals("S_SECURE", StringComparison.OrdinalIgnoreCase))
        {
            var projects = device.Properties.Where(pair => pair.Key == "ContextProject" || pair.Key.StartsWith("ContextProject[", StringComparison.Ordinal)).Select(pair => pair.Value).ToArray();
            // On e.g. STM32N6 *all* offered projects use secure contexts; on
            // optional-TrustZone devices wait for an explicit secure selection.
            return projects.Length != 0 && projects.All(value => Regex.IsMatch(value, @"\bAttributes=[^;]*\bTZ\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        }
        if (token.StartsWith("STM32", StringComparison.OrdinalIgnoreCase))
        {
            // The device descriptor provides the marketing/silicon line verbatim.
            // F0/G0/L0/WB value-line tokens use underscores in condition XML.
            if (device.Entry.Line.Replace(' ', '_').Equals(token, StringComparison.OrdinalIgnoreCase)) return true;
            if (token.EndsWith("_Value_Line", StringComparison.OrdinalIgnoreCase)) return false;
            var reference = device.Entry.ReferenceName;
            string[] alternatives;
            if (token.Contains('_'))
            {
                int split = token.IndexOf('_');
                string head = token[..split];
                string tail = token[(split + 1)..];
                // H745_755 represents H745 or H755; L4P5_Q5 represents L4P5 or
                // L4Q5. Replace the indicated suffix, not all trailing digits.
                alternatives = tail.Length > 0 && tail.Length <= head.Length
                    ? [head, head[..(head.Length-tail.Length)] + tail] : [head];
            }
            else alternatives = [token];
            foreach (var alternative in alternatives)
            {
                // Product references end with an orderable suffix (for example H743VITx).
                if (Regex.IsMatch(reference, "^" + Regex.Escape(alternative).Replace("x", "[0-9A-Za-z]").Replace("X", "[0-9A-Za-z]"), RegexOptions.IgnoreCase))
                    return true;
            }
            return false;
        }

        if (token.EndsWith("_Exist", StringComparison.OrdinalIgnoreCase))
        {
            string prefix = token[..^6];
            return device.Peripherals.Any(ip =>
                ip.Name.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                || ip.Instance.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                || (!char.IsDigit(prefix.LastOrDefault()) && ip.Instance.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && ip.Instance.Length > prefix.Length && ip.Instance.AsSpan(prefix.Length).IndexOfAnyExceptInRange('0', '9') < 0));
        }

        if (Regex.IsMatch(token, "(QFP|QFN|BGA|CSP|SOIC|SSOP|TSSOP|MSOP|DFN|WLCSP)", RegexOptions.IgnoreCase))
            return device.Entry.Package.Equals(token, StringComparison.OrdinalIgnoreCase)
                || (token.Equals("WLCSP", StringComparison.OrdinalIgnoreCase) && device.Entry.Package.StartsWith("WLCSP", StringComparison.OrdinalIgnoreCase));

        // Some older diagrams spell the existence predicate as the bare IP
        // instance (e.g. USART3 in STM32F3.xml).
        if (Regex.IsMatch(token, "^[A-Z][A-Z0-9_]*[0-9]+$", RegexOptions.CultureInvariant))
            return device.Peripherals.Any(ip => ip.Instance.Equals(token, StringComparison.OrdinalIgnoreCase));
        return null;
    }

    private static string? ResolveInstallationRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = Path.GetFullPath(path.Trim().Trim('"'));
            if (File.Exists(full))
            {
                var dir = Path.GetDirectoryName(full);
                if (dir is not null && HasFamilies(dir)) return dir;
                return null;
            }

            if (Directory.Exists(full))
            {
                if (HasFamilies(full)) return full;
                var nested = Path.Combine(full, "STM32CubeMX");
                if (HasFamilies(nested)) return nested;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }

        return null;
    }

    private static bool HasFamilies(string root)
    {
        try
        {
            return File.Exists(Path.Combine(root, "db", "mcu", "families.xml"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static IReadOnlyList<Stm32DeviceEntry> ReadEntries(string mcuDir)
    {
        var familiesPath = Path.Combine(mcuDir, "families.xml");
        var doc = LoadXml(familiesPath);
        var root = doc.Root ?? throw new InvalidDataException("families.xml has no root element.");

        var result = new List<Stm32DeviceEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var idCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var family in root.DescendantsAndSelf().Where(e => NameIs(e, "Family")))
        {
            var familyName = Attr(family, "Name");
            foreach (var mcu in family.Descendants().Where(e => NameIs(e, "Mcu")))
            {
                var subFamily = mcu.Ancestors().FirstOrDefault(a => NameIs(a, "SubFamily"));
                var lineName = subFamily is not null ? Attr(subFamily, "Name") : "";

                var descriptor = Attr(mcu, "Name");
                var refName = Attr(mcu, "RefName");
                var rpn = Attr(mcu, "RPN");
                var package = Attr(mcu, "PackageName");

                if (string.IsNullOrWhiteSpace(descriptor) && string.IsNullOrWhiteSpace(refName)) continue;

                var baseId = !string.IsNullOrWhiteSpace(refName) ? refName : descriptor;
                var referenceName = !string.IsNullOrWhiteSpace(refName) ? refName : descriptor;
                var descriptorName = !string.IsNullOrWhiteSpace(descriptor) ? descriptor : referenceName;

                var dedupKey = $"{baseId}|{descriptorName}";
                if (!seen.Add(dedupKey)) continue;

                var count = idCounts.TryGetValue(baseId, out var c) ? c : 0;
                idCounts[baseId] = count + 1;
                var id = count == 0 ? baseId : $"{baseId}#{count + 1}";

                result.Add(new Stm32DeviceEntry(id, referenceName, descriptorName, rpn, familyName, lineName, package));
            }
        }

        return result;
    }

    private Stm32OfficialDevice LoadDeviceCore(Stm32DeviceEntry entry)
    {
        var descriptorPath = ResolveDescriptorPath(entry);
        if (descriptorPath is null)
        {
            var missingProperties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["ImportError"] = $"Descriptor XML for '{entry.DescriptorName}' was not found in '{_mcuDir}'."
            };
            return new Stm32OfficialDevice(
                entry,
                "",
                Array.Empty<Stm32OfficialPin>(),
                Array.Empty<Stm32OfficialIp>(),
                missingProperties);
        }

        var doc = LoadXml(descriptorPath);
        var root = doc.Root ?? throw new InvalidDataException($"Descriptor '{descriptorPath}' has no root element.");

        var clockTree = Attr(root, "ClockTree");
        var family = Attr(root, "Family");
        var line = Attr(root, "Line");
        var package = Attr(root, "Package");

        var effectiveEntry = entry with
        {
            Family = string.IsNullOrWhiteSpace(family) ? entry.Family : family,
            Line = string.IsNullOrWhiteSpace(line) ? entry.Line : line,
            Package = string.IsNullOrWhiteSpace(package) ? entry.Package : package
        };

        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var propertyCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var attribute in root.Attributes())
        {
            if (attribute.IsNamespaceDeclaration) continue;
            properties[attribute.Name.LocalName] = attribute.Value.Trim();
        }

        foreach (var child in root.Elements())
        {
            var local = child.Name.LocalName;
            if (NameIs(child, "IP") || NameIs(child, "Pin")) continue;

            var value = child.Value.Trim();
            var attrs = child.Attributes()
                .Where(a => !a.IsNamespaceDeclaration)
                .Select(a => $"{a.Name.LocalName}={a.Value}")
                .ToArray();

            var count = propertyCounts.TryGetValue(local, out var c) ? c : 0;
            propertyCounts[local] = count + 1;
            var key = count == 0 ? local : $"{local}[{count}]";
            properties[key] = attrs.Length == 0 ? value : $"{value} | {string.Join("; ", attrs)}";
        }

        var ips = new List<Stm32OfficialIp>();
        foreach (var ipElement in root.Elements().Where(e => NameIs(e, "IP")))
        {
            var name = Attr(ipElement, "Name");
            var instance = Attr(ipElement, "InstanceName");
            var version = Attr(ipElement, "Version");
            var configFile = Attr(ipElement, "ConfigFile");
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(instance)) continue;
            ips.Add(new Stm32OfficialIp(name, instance, version, configFile));
        }

        var gpioAf = LoadGpioAlternateFunctions(ips);

        var pins = new List<Stm32OfficialPin>();
        foreach (var pinElement in root.Elements().Where(e => NameIs(e, "Pin")))
        {
            var name = Attr(pinElement, "Name");
            var position = Attr(pinElement, "Position");
            var type = Attr(pinElement, "Type");
            if (string.IsNullOrWhiteSpace(name)) continue;

            var signals = new List<Stm32OfficialSignal>();
            foreach (var signalElement in pinElement.Elements().Where(e => NameIs(e, "Signal")))
            {
                var signalName = Attr(signalElement, "Name");
                if (string.IsNullOrWhiteSpace(signalName)) continue;
                var ioModes = Attr(signalElement, "IOModes");
                int? alternate = ResolveAlternate(name, signalName, gpioAf);
                signals.Add(new Stm32OfficialSignal(signalName, ioModes, alternate));
            }

            pins.Add(new Stm32OfficialPin(name, position, type, signals, Attr(pinElement, "Variant")));
        }

        return new Stm32OfficialDevice(effectiveEntry, clockTree, pins, ips, properties);
    }

    private string? ResolveDescriptorPath(Stm32DeviceEntry entry)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(entry.DescriptorName)) candidates.Add(entry.DescriptorName);
        if (!string.IsNullOrWhiteSpace(entry.ReferenceName) && !string.Equals(entry.ReferenceName, entry.DescriptorName, StringComparison.OrdinalIgnoreCase))
            candidates.Add(entry.ReferenceName);

        foreach (var candidate in candidates)
        {
            var leaf = SafeLeaf(candidate);
            if (leaf is null) continue;
            var path = Path.Combine(_mcuDir, leaf + ".xml");
            if (File.Exists(path)) return path;
        }

        return null;
    }

    private Dictionary<string, int?> LoadGpioAlternateFunctions(IReadOnlyList<Stm32OfficialIp> ips)
    {
        var gpio = ips.FirstOrDefault(ip => string.Equals(ip.Name, "GPIO", StringComparison.OrdinalIgnoreCase));
        if (gpio is null) return new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);

        var cacheKey = $"{gpio.Name}|{gpio.Version}|{gpio.ConfigFile}";
        return _gpioAfCache.GetOrAdd(cacheKey, _ => new Lazy<Dictionary<string, int?>>(() => LoadGpioAlternateFunctionsCore(gpio), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    private Dictionary<string, int?> LoadGpioAlternateFunctionsCore(Stm32OfficialIp gpio)
    {
        var result = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
        var modesPath = FindIpModeFile(gpio);
        if (modesPath is null) return result;

        try
        {
            var doc = LoadXml(modesPath);
            var root = doc.Root;
            if (root is null) return result;

            foreach (var pin in root.Descendants().Where(e => NameIs(e, "GPIO_Pin")))
            {
                var pinName = Attr(pin, "Name");
                if (string.IsNullOrWhiteSpace(pinName)) continue;

                foreach (var pinSignal in pin.Descendants().Where(e => NameIs(e, "PinSignal")))
                {
                    var signalName = Attr(pinSignal, "Name");
                    if (string.IsNullOrWhiteSpace(signalName)) continue;

                    foreach (var specific in pinSignal.Descendants().Where(e => NameIs(e, "SpecificParameter")))
                    {
                        if (!string.Equals(Attr(specific, "Name"), "GPIO_AF", StringComparison.OrdinalIgnoreCase)) continue;
                        foreach (var possible in specific.Descendants().Where(e => NameIs(e, "PossibleValue")))
                        {
                            var value = Attr(possible, "Value");
                            if (string.IsNullOrWhiteSpace(value)) value = possible.Value.Trim();
                            var match = AfRegex.Match(value);
                            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var af)) continue;

                            var key = $"{pinName}|{signalName}";
                            result.TryAdd(key, af);
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or InvalidDataException)
        {
            return result;
        }

        return result;
    }

    private static int? ResolveAlternate(string pinName, string signalName, Dictionary<string, int?> gpioAf)
    {
        if (gpioAf.Count == 0) return null;

        var canonicalPin = CanonicalPin(pinName);
        if (canonicalPin is not null && gpioAf.TryGetValue($"{canonicalPin}|{signalName}", out var af))
            return af;

        if (gpioAf.TryGetValue($"{pinName}|{signalName}", out af))
            return af;

        return null;
    }

    private static string? CanonicalPin(string pinName)
    {
        if (string.IsNullOrWhiteSpace(pinName)) return null;
        var trimmed = pinName.Trim();
        if (CanonicalPinRegex.IsMatch(trimmed)) return trimmed;

        var dash = trimmed.IndexOf('-');
        if (dash > 0)
        {
            var prefix = trimmed[..dash];
            if (CanonicalPinRegex.IsMatch(prefix)) return prefix;
        }

        return null;
    }

    private Stm32OfficialIpProfile LoadProfileCore(Stm32OfficialIp ip)
    {
        var modesPath = FindIpModeFile(ip);
        if (modesPath is null)
        {
            return new Stm32OfficialIpProfile(
                ip,
                Array.Empty<Stm32OfficialMode>(),
                Array.Empty<Stm32OfficialParameter>(),
                Array.Empty<string>(),
                "",
                $"No mode file found for IP '{ip.Name}' version '{ip.Version}'.");
        }

        try
        {
            var doc = LoadXml(modesPath);
            var root = doc.Root ?? throw new InvalidDataException("Mode file has no root element.");

            var modes = new List<Stm32OfficialMode>();
            foreach (var modeElement in root.Descendants().Where(e => NameIs(e, "RefMode")))
            {
                var name = Attr(modeElement, "Name");
                var baseMode = Attr(modeElement, "BaseMode");
                var halMode = Attr(modeElement, "HalMode");
                var isAbstract = ParseBool(Attr(modeElement, "Abstract"));

                var parameters = new List<string>();
                var signals = new List<string>();
                var conditions = new List<string>();

                foreach (var child in modeElement.Elements())
                {
                    if (NameIs(child, "Parameter"))
                    {
                        var p = Attr(child, "Name");
                        if (!string.IsNullOrWhiteSpace(p)) parameters.Add(p);
                    }
                    else if (NameIs(child, "Signal"))
                    {
                        var s = Attr(child, "Name");
                        if (!string.IsNullOrWhiteSpace(s)) signals.Add(s);
                    }
                    else if (NameIs(child, "Condition"))
                    {
                        var c = ReadCondition(child);
                        if (!string.IsNullOrWhiteSpace(c)) conditions.Add(c);
                    }
                }

                modes.Add(new Stm32OfficialMode(name, baseMode, halMode, isAbstract, parameters, signals, conditions));
            }

            var parametersList = new List<Stm32OfficialParameter>();
            foreach (var paramElement in root.Descendants().Where(e => NameIs(e, "RefParameter")))
            {
                var name = Attr(paramElement, "Name");
                var label = Attr(paramElement, "Comment");
                var type = Attr(paramElement, "Type");
                var defaultValue = Attr(paramElement, "DefaultValue");
                var minimum = Attr(paramElement, "Min");
                var maximum = Attr(paramElement, "Max");
                var unit = Attr(paramElement, "Unit");
                var group = Attr(paramElement, "Group");
                var visibleAttr = Attr(paramElement, "Visible");
                var visible = string.IsNullOrWhiteSpace(visibleAttr) || ParseBool(visibleAttr);

                var choices = new List<Stm32OfficialChoice>();
                var conditions = new List<string>();

                foreach (var child in paramElement.Elements())
                {
                    if (NameIs(child, "PossibleValue"))
                    {
                        var value = Attr(child, "Value");
                        if (string.IsNullOrWhiteSpace(value)) value = child.Value.Trim();
                        var choiceLabel = Attr(child, "Comment");
                        var condition = ReadPossibleValueCondition(child);
                        choices.Add(new Stm32OfficialChoice(value, choiceLabel, condition));
                    }
                    else if (NameIs(child, "Condition"))
                    {
                        var c = ReadCondition(child);
                        if (!string.IsNullOrWhiteSpace(c)) conditions.Add(c);
                    }
                }

                parametersList.Add(new Stm32OfficialParameter(
                    name, label, type, defaultValue, minimum, maximum, unit, group, visible, choices, conditions, Attr(paramElement, "Display"), paramElement.Elements().FirstOrDefault(e => NameIs(e, "Description"))?.Value.Trim() ?? ""));
            }

            var signalNames = new List<string>();
            foreach (var signalElement in root.Descendants().Where(e => NameIs(e, "RefSignal")))
            {
                var s = Attr(signalElement, "Name");
                if (!string.IsNullOrWhiteSpace(s)) signalNames.Add(s);
            }

            // The selectable RCC oscillator modes are leaves of the official ModeLogicOperator tree.
            // They are not necessarily represented by a RefMode (e.g. F103 HSE crystal).
            var selectableModes = root.Descendants().Where(e => NameIs(e, "Mode") && !e.Descendants().Any(c => NameIs(c, "Mode")))
                .Select(e => Attr(e, "Name")).Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            // Retain the official hierarchy and user-facing names. Independent OR groups
            // must not be flattened into one mutually-exclusive editor (RCC HSE/LSE/MCO,
            // SYS Debug/Timebase, DEBUG and other system peripherals).
            var modeGroups=new List<Stm32OfficialModeGroup>();
            foreach(var tree in root.Descendants().Where(e=>NameIs(e,"ModeLogicOperator")&&!e.Ancestors().Any(a=>NameIs(a,"ModeLogicOperator"))))
            foreach(var group in tree.Elements().Where(e=>NameIs(e,"Mode")))
            {
                var groupName=Attr(group,"Name");
                if(string.IsNullOrWhiteSpace(groupName))continue;
                var groupLabel=Attr(group,"UserName");
                var op=group.Elements().FirstOrDefault(e=>NameIs(e,"ModeLogicOperator"));
                var leaves=group.Descendants().Where(e=>NameIs(e,"Mode")&&!e.Descendants().Any(c=>NameIs(c,"Mode"))).ToArray();
                if(leaves.Length==0)leaves=[group];
                var options=leaves.Where(e=>!string.IsNullOrWhiteSpace(Attr(e,"Name")))
                    .GroupBy(e=>Attr(e,"Name"),StringComparer.OrdinalIgnoreCase).Select(g=>
                    {
                        var caption=g.Select(e=>Attr(e,"UserName")).FirstOrDefault(v=>!string.IsNullOrWhiteSpace(v))??g.Key;
                        // Duplicate official choices may be die/context-specific alternatives;
                        // keep all remove conditions, and only later hide a choice if all are known removed.
                        var removes=g.Select(e=>string.Join("|",e.AncestorsAndSelf().TakeWhile(a=>!ReferenceEquals(a,tree)).Select(a=>Attr(a,"RemoveCondition")).Where(c=>!string.IsNullOrWhiteSpace(c)).Select(c=>"("+c+")"))).Distinct(StringComparer.Ordinal).ToArray();
                        var diagnostics=g.SelectMany(e=>e.Elements().Where(c=>NameIs(c,"Condition")).Select(c=>Attr(c,"Diagnostic")))
                            .Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToArray();
                        return new Stm32OfficialModeOption(g.Key,caption.Trim(),removes,diagnostics);
                    }).ToArray();
                if(options.Length>0)
                    modeGroups.Add(new(groupName,(string.IsNullOrWhiteSpace(groupLabel)?groupName:groupLabel).Trim(),
                        op is null||Attr(op,"Name").Equals("XOR",StringComparison.OrdinalIgnoreCase),
                        !ParseBool(Attr(group,"RemoveDisable")),options));
            }
            return new Stm32OfficialIpProfile(ip, modes, parametersList, signalNames, modesPath, null, selectableModes, modeGroups);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or InvalidDataException)
        {
            return new Stm32OfficialIpProfile(
                ip,
                Array.Empty<Stm32OfficialMode>(),
                Array.Empty<Stm32OfficialParameter>(),
                Array.Empty<string>(),
                modesPath,
                $"Failed to read mode file: {ex.Message}");
        }
    }

    private IReadOnlyDictionary<string, string> BuildIpModeIndex()
    {
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!Directory.Exists(_ipDir)) return index;
            foreach (var file in Directory.EnumerateFiles(_ipDir, "*_Modes.xml"))
            {
                var fileName = Path.GetFileName(file);
                if (!fileName.EndsWith("_Modes.xml", StringComparison.OrdinalIgnoreCase)) continue;
                var stem = fileName[..^"_Modes.xml".Length];
                var dash = stem.LastIndexOf('-');
                if (dash <= 0) continue;
                var ipName = stem[..dash];
                var version = stem[(dash + 1)..];
                var key = $"{ipName}|{version}";
                index.TryAdd(key, file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return index;
        }

        return index;
    }

    private string? FindIpModeFile(Stm32OfficialIp ip)
    {
        if (string.IsNullOrWhiteSpace(ip.Name)) return null;

        var nameLeaf = SafeLeaf(ip.Name);
        var versionLeaf = SafeLeaf(ip.Version);
        if (nameLeaf is null) return null;

        if (versionLeaf is not null)
        {
            var exact = Path.Combine(_ipDir, $"{nameLeaf}-{versionLeaf}_Modes.xml");
            if (File.Exists(exact)) return exact;
        }

        var index = _ipModeIndex.Value;
        if (versionLeaf is not null && index.TryGetValue($"{ip.Name}|{ip.Version}", out var indexed))
            return indexed;

        foreach (var kv in index)
        {
            var sep = kv.Key.IndexOf('|');
            if (sep <= 0) continue;
            var fileIpName = kv.Key[..sep];
            if (!string.Equals(fileIpName, ip.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrWhiteSpace(ip.Version) && !string.Equals(kv.Key[(sep + 1)..], ip.Version, StringComparison.OrdinalIgnoreCase)) continue;
            return kv.Value;
        }

        return null;
    }

    private IReadOnlyDictionary<string, string> IndexClockImages()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dir = Path.Combine(_clockDir, "images");
        if (!Directory.Exists(dir)) return result;
        foreach (var file in Directory.EnumerateFiles(dir).OrderBy(p => p, StringComparer.Ordinal))
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg")) continue;
            result.TryAdd(Path.GetFileName(file), file);
            var stem = Path.GetFileNameWithoutExtension(file);
            if (ext == ".png") result[stem] = file; else result.TryAdd(stem, file);
        }
        return result;
    }

    private string? ClockImage(string name)
    {
        var leaf = SafeLeaf(name);
        return leaf is not null && _clockImages.Value.TryGetValue(leaf, out var image) ? image : null;
    }

    private Stm32OfficialClockGraph LoadClockCore(string clockTree)
    {
        if (string.IsNullOrWhiteSpace(clockTree))
        {
            return new Stm32OfficialClockGraph("", Array.Empty<Stm32OfficialClockNode>(), "", "Device has no ClockTree attribute.");
        }

        var leaf = SafeLeaf(clockTree);
        if (leaf is null)
        {
            return new Stm32OfficialClockGraph(clockTree, Array.Empty<Stm32OfficialClockNode>(), "", "Invalid clock tree name.");
        }

        var path = Path.Combine(_clockDir, leaf + ".xml");
        if (!File.Exists(path))
        {
            return new Stm32OfficialClockGraph(clockTree, Array.Empty<Stm32OfficialClockNode>(), path, $"Clock tree file '{leaf}.xml' was not found.");
        }

        try
        {
            var doc = LoadXml(path);
            var root = doc.Root ?? throw new InvalidDataException("Clock tree file has no root element.");
            var trees = root.DescendantsAndSelf().Where(e => NameIs(e, "Tree")).ToList();
            if (trees.Count == 0) trees.Add(root);

            var name = Attr(trees[0], "Id");
            if (string.IsNullOrWhiteSpace(name)) name = clockTree;

            // Keep every conditional variant here. The same file is shared by
            // several device variants (for example single- and dual-core H7 or
            // package-specific F1 parts), so the per-device filter happens in
            // LoadClock(device).
            var rawNodes = new List<Stm32OfficialClockNode>();
            var rawIndex = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            foreach (var tree in trees)
            {
                foreach (var element in tree.Descendants().Where(e => NameIs(e, "Element")))
                {
                    var id = Attr(element, "id");
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    var kind = Attr(element, "type");
                    var parameter = Attr(element, "refParameter");
                    var enable = Attr(element, "refEnable");
                    var condition = ConditionText(element);
                    int.TryParse(Attr(element, "x"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var x);
                    int.TryParse(Attr(element, "y"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var y);
                    var candidate = new Stm32OfficialClockNode(id, kind, parameter, enable, [], [], x, y, ParseBool(Attr(element, "isKey")), Attr(element, "orientation"), condition, Attr(element, "refLock"), ParseBool(Attr(element, "isTZRes")), Attr(element, "refSecure"));

                    var inputs = new List<Stm32OfficialClockInput>();
                    var outputs = new List<string>();
                    var connections = new List<Stm32OfficialClockOutput>();
                    foreach (var child in element.Elements())
                    {
                        if (NameIs(child, "Input"))
                            inputs.Add(new Stm32OfficialClockInput(Attr(child, "signalId"), Attr(child, "from"), Attr(child, "refValue")));
                        else if (NameIs(child, "Output"))
                        {
                            var to = Attr(child, "to");
                            if (!string.IsNullOrWhiteSpace(to))
                            {
                                outputs.Add(to);
                                connections.Add(new Stm32OfficialClockOutput(Attr(child, "signalId"), to));
                            }
                        }
                    }
                    candidate = candidate with { Inputs = inputs, Outputs = outputs, OutputConnections = connections };

                    // Nested <Tree> blocks repeat the same element at the same
                    // position; merge only exact duplicates, never conditional variants.
                    var key = $"{id}|{x}|{y}|{condition}";
                    if (rawIndex.TryGetValue(key, out var index))
                    {
                        var existing = rawNodes[index];
                        rawNodes[index] = existing with
                        {
                            Kind = string.IsNullOrWhiteSpace(existing.Kind) ? kind : existing.Kind,
                            Parameter = string.IsNullOrWhiteSpace(existing.Parameter) ? parameter : existing.Parameter,
                            Enable = string.IsNullOrWhiteSpace(existing.Enable) ? enable : existing.Enable,
                            LockParameter = MergeClockLocks(existing.LockParameter, candidate.LockParameter),
                            IsTrustZoneResource = existing.IsTrustZoneResource || candidate.IsTrustZoneResource,
                            SecureParameter = MergeClockLocks(existing.SecureParameter, candidate.SecureParameter),
                            OutputConnections = (existing.OutputConnections ?? []).Concat(connections).Distinct().ToArray(),
                            Inputs = existing.Inputs.Concat(inputs).GroupBy(i => (i.Signal, i.From, i.RefValue)).Select(g => g.First()).ToArray(),
                            Outputs = existing.Outputs.Concat(outputs).Distinct(StringComparer.Ordinal).ToArray()
                        };
                    }
                    else
                    {
                        rawIndex[key] = rawNodes.Count;
                        rawNodes.Add(candidate);
                    }
                }
            }

            var labels = new List<Stm32OfficialClockLabel>();
            foreach (var label in root.Descendants().Where(e => NameIs(e, "Label")))
            {
                int.TryParse(Attr(label, "posX"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lx);
                int.TryParse(Attr(label, "posY"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ly);
                labels.Add(new Stm32OfficialClockLabel(Attr(label, "id"), Attr(label, "type"), Attr(label, "text"), lx, ly, Attr(label, "refEnable"), ConditionText(label)));
            }
            var buttons = root.Descendants().Where(e => NameIs(e, "BButton"))
                .Select(button => new Stm32OfficialClockButton(
                    Attr(button, "id"), Attr(button, "text"), Attr(button, "refParameter"),
                    int.TryParse(Attr(button, "x"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bx) ? bx : 0,
                    int.TryParse(Attr(button, "y"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var by) ? by : 0,
                    ConditionText(button)))
                .ToArray();
            var imageStem = Path.GetFileNameWithoutExtension(path);
            var backgroundPath = ClockImage(imageStem);
            var backgrounds = root.Descendants().Where(e => NameIs(e, "Background"))
                .Select(bg => new Stm32OfficialClockBackground(
                    Attr(bg, "name"), Attr(bg, "imageName"),
                    int.TryParse(Attr(bg, "x"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bgx) ? bgx : 0,
                    int.TryParse(Attr(bg, "y"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bgy) ? bgy : 0,
                    ConditionText(bg), ClockImage(Attr(bg, "imageName"))))
                .ToArray();
            return new Stm32OfficialClockGraph(name, rawNodes.ToArray(), path, null, labels, buttons, backgroundPath, backgrounds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or InvalidDataException)
        {
            return new Stm32OfficialClockGraph(clockTree, Array.Empty<Stm32OfficialClockNode>(), path, $"Failed to read clock tree: {ex.Message}");
        }
    }

    private static XDocument LoadXml(string path)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        };

        using var stream = File.OpenRead(path);
        using var reader = XmlReader.Create(stream, settings);
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static string? SafeLeaf(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Contains('/') || trimmed.Contains('\\') || trimmed.Contains(':')) return null;
        if (trimmed is "." or "..") return null;
        if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        if (trimmed.Contains("..", StringComparison.Ordinal)) return null;
        return trimmed;
    }

    private static bool NameIs(XElement element, string localName) =>
        string.Equals(element.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase);

    private static string Attr(XElement element, string name)
    {
        foreach (var attribute in element.Attributes())
        {
            if (attribute.IsNamespaceDeclaration) continue;
            if (string.Equals(attribute.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))
                return attribute.Value.Trim();
        }
        return "";
    }

    private static bool ParseBool(string value) =>
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1";

    private static string ConditionText(XElement element)
    {
        var condition = element.Elements().FirstOrDefault(e => NameIs(e, "Condition"));
        return condition is null ? "" : ReadCondition(condition);
    }

    private static string ReadCondition(XElement element)
    {
        var expression = Attr(element, "Expression");
        if (!string.IsNullOrWhiteSpace(expression)) return expression;
        return element.Value.Trim();
    }

    private static string ReadPossibleValueCondition(XElement possibleValue)
    {
        foreach (var child in possibleValue.Elements())
        {
            if (NameIs(child, "Condition"))
            {
                var c = ReadCondition(child);
                if (!string.IsNullOrWhiteSpace(c)) return c;
            }
        }

        var expression = Attr(possibleValue, "Condition");
        if (!string.IsNullOrWhiteSpace(expression)) return expression;

        return "";
    }
}
