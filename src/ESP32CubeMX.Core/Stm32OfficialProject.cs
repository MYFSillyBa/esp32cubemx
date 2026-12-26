using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public enum Stm32OfficialActionKind
{
    Mode,
    Pin,
    GpioParameter,
    IpParameter,
    Clock,
    ClockResolve,
    DmaAdd,
    DmaDelete,
    DmaFlow,
    DmaParameter,
    NvicEnable,
    NvicDisable,
    NvicPriorityGroup,
    NvicPriority,
    NvicSubpriority,
    NvicHandler,
    NvicFreeRtos,
    Driver,
    Context,
    ContextProject,
    PackEnable,
    PackValidate,
    UserConstant,
    ClearPinout,
    ModeReset
}

/// <summary>
/// One native project edit, preserving historical IOC identifiers. Field usage per kind:
/// Mode/ModeReset: Target=peripheral, Name=mode name.
/// Pin: Target=pin, Name=signal (empty clears the pin).
/// GpioParameter: Target=pin, Name=parameter, Value=value.
/// IpParameter: Target=peripheral, Name=parameter, Value=value.
/// Clock: Target=clock node id, Value=value.
/// ClockResolve: no fields.
/// DmaAdd/DmaDelete: Target=request.
/// DmaFlow: Target=request, Name=flow.
/// DmaParameter: Target=request, Name=parameter, Value=value, Extra=optional flow.
/// NvicEnable/NvicDisable/NvicPriority/NvicSubpriority/NvicHandler/NvicFreeRtos: Target=IRQ number, Value=priority/bool.
/// NvicPriorityGroup: Target=group.
/// Driver: Target=peripheral, Name=HAL|LL.
/// Context: Target=context name, Name=IP.
/// ContextProject: Target=mcu reference name, Name=context.
/// PackEnable: Target=vendor, Name=pack, Value=version, Extra=class|group|variant (pipe delimited, strict).
/// PackValidate: no fields.
/// UserConstant: Target=name, Value=value.
/// ClearPinout: no fields.
/// </summary>
public sealed record Stm32OfficialAction(Stm32OfficialActionKind Kind, string Target = "", string Name = "", string Value = "", string Extra = "");

public sealed class Stm32OfficialProject
{
    public int FormatVersion { get; set; } = 2;
    public string Name { get; set; } = "STM32Project";
    public string DeviceId { get; set; } = "";
    public string ReferenceName { get; set; } = "";
    public string Toolchain { get; set; } = "CMake";
    public string FirmwarePath { get; set; } = "";
    public bool SplitPeripheralFiles { get; set; } = true;
    public string LibraryCopyMode { get; set; } = "copy only";
    public string Compiler { get; set; } = "GCC";
    // No implicit selection. This choice only shapes a new offline project; never programs an MCU.
    public Stm32TrustZoneProjectMode? TrustZoneMode { get; set; }
    // Other official choices (e.g. an N6 secure-only layout) are not an on/off switch.
    public string? ContextProjectName { get; set; }
    public string InitialIoc { get; set; } = "";
    public string VerifiedIoc { get; set; } = "";
    public List<Stm32OfficialAction> Actions { get; set; } = [];
    // Editor-only: prevent accidental reassignment, independently of CubeMX auto-routing locks.
    public List<string> PinEditLocks { get; set; } = [];
    // Provenance for transactional mode changes; never grants authority over a manually edited/locked pad.
    public List<Stm32PeripheralAutoPin> AutomaticPeripheralPins { get; set; } = [];
    public Dictionary<string,string[]> ConfirmedPeripheralModes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string VerifiedFingerprint { get; set; } = "";
    // Native denotes explicitly supported local structural/rule validation, not CubeMX certification.
    public string ValidationSource { get; set; } = "";

    // Strings and action/auto-pin records are immutable. Clone only the mutable collection
    // containers and mode arrays; avoid the JSON encode/decode performed for every editor edit.
    // Retain nulls from legacy/deserialized projects so callers see the same input semantics.
    internal Stm32OfficialProject DeepCopy()
    {
        var copy=(Stm32OfficialProject)MemberwiseClone();
        copy.Actions=Actions is null?null!:new(Actions);
        copy.PinEditLocks=PinEditLocks is null?null!:new(PinEditLocks);
        copy.AutomaticPeripheralPins=AutomaticPeripheralPins is null?null!:new(AutomaticPeripheralPins);
        copy.ConfirmedPeripheralModes=ConfirmedPeripheralModes is null?null!:
            ConfirmedPeripheralModes.ToDictionary(p=>p.Key,p=>p.Value is null?null!:(string[])p.Value.Clone(),ConfirmedPeripheralModes.Comparer);
        return copy;
    }
}

public static class Stm32OfficialProjectStore
{
    public const int CurrentFormatVersion = 2;
    public const string Extension = ".stmx";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() }
    };

    public static Stm32OfficialProject Load(string file)
    {
        if (string.IsNullOrWhiteSpace(file)) throw new ArgumentException("Project file is required.", nameof(file));
        Stm32ProjectFileFormat.Require(file,Stm32ProjectFormat.Official);
        var project = JsonSerializer.Deserialize<Stm32OfficialProject>(File.ReadAllText(file), Json)
            ?? throw new InvalidDataException("STM32 project file is empty.");
        if (project.FormatVersion != CurrentFormatVersion)
            throw new InvalidDataException($"Unsupported STM32 project format version {project.FormatVersion}.");
        project.Actions ??= [];
        return project;
    }

    public static void Save(Stm32OfficialProject project, string file)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (string.IsNullOrWhiteSpace(file)) throw new ArgumentException("Project file is required.", nameof(file));
        if(string.IsNullOrWhiteSpace(project.DeviceId)||string.IsNullOrWhiteSpace(project.ReferenceName))
            throw new InvalidDataException("工程缺少精确的 STM32 器件身份，未写入文件。");
        if(File.Exists(file)) _=Load(file);
        project.FormatVersion = CurrentFormatVersion;
        project.Actions ??= [];
        ProjectStore.WriteAtomically(file, JsonSerializer.Serialize(project, Json));
    }

    public static Stm32OfficialProject Clone(Stm32OfficialProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project.DeepCopy();
    }

    public static Stm32OfficialProject Create(Stm32DeviceEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new Stm32OfficialProject
        {
            Name = SanitizeName(entry.ReferenceName),
            DeviceId = entry.Id,
            ReferenceName = entry.ReferenceName
        };
    }

    public static Stm32OfficialProject ImportIoc(string filename, Stm32OfficialDatabase db)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (string.IsNullOrWhiteSpace(filename) || !File.Exists(filename))
            throw new FileNotFoundException("IOC file was not found.", filename);

        var text = File.ReadAllText(filename);
        var values = Stm32IocDocument.Parse(text);
        var reference = Stm32IocDocument.IdentifyReference(values)
            ?? throw new InvalidDataException("IOC file does not identify an STM32 device (Mcu.UserName/Mcu.Name).");

        var entry = db.Entries.FirstOrDefault(e =>
                string.Equals(e.ReferenceName, reference, StringComparison.OrdinalIgnoreCase)
                || string.Equals(e.DescriptorName, reference, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"Device '{reference}' is not present in the official STM32 database.");

        var project = Create(entry);
        project.InitialIoc = text;
        project.TrustZoneMode = Stm32OfficialTrustZone.ReadChoice(text);
        if (project.TrustZoneMode is null) project.ContextProjectName = Stm32OfficialTrustZone.ReadContext(text);
        // Imported IOC is only a starting point; it must be validated by STM32CubeMX before it is trusted.
        project.VerifiedIoc = "";
        project.VerifiedFingerprint = "";
        return project;
    }

    public static bool IsOfficialProject(string filename)
    {
        if (string.IsNullOrWhiteSpace(filename) || !File.Exists(filename)) return false;
        try
        {
            using var stream = File.OpenRead(filename);
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!string.Equals(property.Name, "FormatVersion", StringComparison.OrdinalIgnoreCase)) continue;
                return property.Value.ValueKind == JsonValueKind.Number
                    && property.Value.TryGetInt32(out var version)
                    && version == CurrentFormatVersion;
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return false;
        }
    }

    public static string Fingerprint(Stm32OfficialProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var builder = new StringBuilder();
        builder.Append("v").Append(CurrentFormatVersion).Append('\n');
        builder.Append("name=").Append(project.Name).Append('\n');
        builder.Append("device=").Append(project.DeviceId).Append('\n');
        builder.Append("ref=").Append(project.ReferenceName).Append('\n');
        builder.Append("toolchain=").Append(project.Toolchain).Append('\n');
        builder.Append("firmware=").Append(project.FirmwarePath).Append('\n');
        builder.Append("split=").Append(project.SplitPeripheralFiles ? '1' : '0').Append('\n');
        builder.Append("copy=").Append(project.LibraryCopyMode).Append('\n');
        builder.Append("compiler=").Append(project.Compiler).Append('\n');
        // Keep the previous fingerprint for ordinary projects without an explicit context.
        if (project.TrustZoneMode.HasValue) builder.Append("trustzone=").Append(Stm32OfficialTrustZone.ContextFor(project.TrustZoneMode.Value)).Append('\n');
        if (!string.IsNullOrEmpty(project.ContextProjectName)) builder.Append("context=").Append(project.ContextProjectName).Append('\n');
        builder.Append("initial=").Append(Sha256(project.InitialIoc ?? "")).Append('\n');
        foreach (var action in project.Actions ?? [])
        {
            builder.Append("action=").Append(action.Kind).Append('|')
                .Append(action.Target).Append('|').Append(action.Name).Append('|')
                .Append(action.Value).Append('|').Append(action.Extra).Append('\n');
        }
        return Sha256(builder.ToString());
    }

    // Ordinary validate/generate results do not include the active-mode query cache.
    // Reuse prior confirmed queries only for the exact same snapshot and revision.
    public static bool AdoptUnqueriedSnapshot(Stm32OfficialProject project, string ioc, string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(project);
        bool changed = !string.Equals(project.VerifiedIoc, ioc, StringComparison.Ordinal)
            || !string.Equals(project.VerifiedFingerprint, fingerprint, StringComparison.Ordinal);
        if (changed) project.ConfirmedPeripheralModes = new(StringComparer.OrdinalIgnoreCase);
        project.VerifiedIoc = ioc;
        project.VerifiedFingerprint = fingerprint;
        return changed;
    }

    internal static string Sha256(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? "")));

    internal static string SanitizeName(string? value)
    {
        var raw = string.IsNullOrWhiteSpace(value) ? "STM32Project" : value.Trim();
        var builder = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.') builder.Append(ch);
            else if (char.IsWhiteSpace(ch)) builder.Append('_');
        }
        var result = builder.ToString().Trim('_', '.');
        return string.IsNullOrWhiteSpace(result) ? "STM32Project" : result;
    }
}

/// <summary>
/// Reader for real STM32CubeMX .ioc files (Java properties format).
/// </summary>
public static class Stm32IocDocument
{
    private static readonly Regex PinKeyRegex = new(@"^Mcu\.Pin(?<n>[0-9]+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PinSignalKeyRegex = new(@"^Mcu\.Pin(?<n>[0-9]+)\.Signal$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PinGpioKeyRegex = new(@"^Mcu\.Pin(?<n>[0-9]+)\.GPIO(?<rest>\..+)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IReadOnlyDictionary<string, string> Parse(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(text)) return result;

        // Most native snapshots have no continuations. Work on their original text
        // directly; do not allocate a temporary string and list entry per line.
        ReadOnlySpan<char> tail = text.AsSpan();
        StringBuilder? continued = null;
        while (!tail.IsEmpty)
        {
            int end = tail.IndexOfAny('\r', '\n');
            ReadOnlySpan<char> line = end < 0 ? tail : tail[..end];
            if (end < 0) tail = default;
            else
            {
                int skip = end + 1;
                if (tail[end] == '\r' && skip < tail.Length && tail[skip] == '\n') skip++;
                tail = tail[skip..];
            }

            if (EndsWithOddBackslashes(line))
            {
                (continued ??= new StringBuilder()).Append(line[..^1]);
                continue;
            }
            if (continued is null) ReadEntry(line, result);
            else
            {
                continued.Append(line);
                ReadEntry(continued.ToString().AsSpan(), result);
                continued = null;
            }
        }
        if (continued is { Length: > 0 }) ReadEntry(continued.ToString().AsSpan(), result);
        return result;
    }
    public static IReadOnlyDictionary<string, string> ActivePins(string text)
    {
        var values = Parse(text);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Some CubeMX saves leave residual Mcu.PinN and Pin.Signal keys above the declared
        // count. They are not active pads. Older IOC files may omit a usable count.
        var counted = int.TryParse(GetValue(values, "Mcu.PinsNb")?.Trim(), NumberStyles.None,
            CultureInfo.InvariantCulture, out int pinCount);
        foreach (var pair in values)
        {
            var match = PinKeyRegex.Match(pair.Key);
            if (!match.Success) continue;
            if (counted && (!int.TryParse(match.Groups["n"].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out int n) || n >= pinCount)) continue;
            var pin = pair.Value.Trim();
            if (pin.Length == 0) continue;

            // Official CubeMX stores the signal under the referenced pin name (e.g. PA9.Signal=USART1_TX).
            // Older/alternate files may use Mcu.PinN.Signal; fall back to that.
            var signal = GetValue(values, pin + ".Signal")
                ?? GetValue(values, "Mcu.Pin" + match.Groups["n"].Value + ".Signal")
                ?? "";
            signal = signal.Trim();
            if (signal.Length == 0) continue;
            result[pin] = signal;
        }
        return result;
    }

    public static string? GetValue(IReadOnlyDictionary<string, string> values, string key)
    {
        if (values is null || string.IsNullOrEmpty(key)) return null;
        if (values.TryGetValue(key, out var direct)) return direct;
        if (values.TryGetValue(key + ".Ext", out var extended)) return extended;
        return null;
    }

    public static string? IdentifyReference(IReadOnlyDictionary<string, string> values)
    {
        foreach (var key in new[] { "Mcu.UserName", "Mcu.Name", "Mcu.CPN" })
        {
            var value = GetValue(values, key);
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        }
        return null;
    }

    public static bool MatchesReference(IReadOnlyDictionary<string, string> values, string referenceName)
    {
        if (string.IsNullOrWhiteSpace(referenceName)) return false;
        var reference = IdentifyReference(values);
        if (string.IsNullOrWhiteSpace(reference)) return false;
        return string.Equals(reference, referenceName.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool EndsWithOddBackslashes(ReadOnlySpan<char> segment)
    {
        if (segment.IsEmpty || segment[^1] != '\\') return false;
        int i = segment.Length - 1;
        while (i > 0 && segment[i - 1] == '\\') i--;
        return ((segment.Length - i) & 1) != 0;
    }

    private static void ReadEntry(ReadOnlySpan<char> physical, Dictionary<string,string> result)
    {
        var line = physical.TrimStart();
        if (line.IsEmpty || line[0] is '#' or '!') return;
        int index = 0;
        bool escaped = false;
        while (index < line.Length)
        {
            char ch = line[index];
            if (escaped) { escaped = false; index++; continue; }
            if (ch == '\\') { escaped = true; index++; continue; }
            if (ch is '=' or ':' || char.IsWhiteSpace(ch)) break;
            index++;
        }
        if (index == 0) return;
        string key = Unescape(line[..index].ToString());
        int position = index;
        while (position < line.Length && char.IsWhiteSpace(line[position])) position++;
        if (position < line.Length && line[position] is '=' or ':')
        {
            position++;
            while (position < line.Length && char.IsWhiteSpace(line[position])) position++;
        }
        result[key] = Unescape(line[position..].ToString());
    }
    private static string Unescape(string value)
    {
        if (value.IndexOf('\\') < 0) return value;
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch != '\\' || i + 1 >= value.Length) { builder.Append(ch); continue; }
            var next = value[++i];
            switch (next)
            {
                case 't': builder.Append('\t'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 'f': builder.Append('\f'); break;
                case 'u':
                    if (i + 4 < value.Length && int.TryParse(value.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                    {
                        builder.Append((char)code);
                        i += 4;
                    }
                    else builder.Append('u');
                    break;
                default: builder.Append(next); break;
            }
        }
        return builder.ToString();
    }
}
