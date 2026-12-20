using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ESP32CubeMX.Core;

public sealed record SchematicPin(string Number, string Name, string? Net);

public sealed record SchematicComponent(
    string Reference,
    string Name,
    string? Footprint,
    IReadOnlyList<SchematicPin> Pins,
    IReadOnlyDictionary<string, string> Attributes)
{
    public string DeviceName => Attributes.TryGetValue("DeviceName", out string? value) ? value : "";
    public string Value => Attributes.TryGetValue("Value", out string? value) ? value : "";
}

public sealed record SchematicNet(string Name, IReadOnlyList<string> Nodes);

public sealed class SchematicSnapshot
{
    public string Schema { get; init; } = SchematicSnapshotReader.Schema;
    public string ProjectId { get; init; } = "";
    public string ProjectName { get; init; } = "";
    public string SchematicUuid { get; init; } = "";
    public string ClientVersion { get; init; } = "";
    public DateTimeOffset CapturedAt { get; init; }
    public IReadOnlyList<SchematicComponent> Components { get; init; } = [];
    public IReadOnlyList<SchematicNet> Nets { get; init; } = [];
    public string Hash { get; init; } = "";
}

/// <summary>Reads the versioned JSON snapshot produced by ESP32CubeMX Connector for JLCEDA Pro.</summary>
public static class SchematicSnapshotReader
{
    public const string Schema = "esp32cubemx.jlceda-snapshot/1";

    public static SchematicSnapshot Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("原理图快照为空。");
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("原理图快照格式无效。");
        string schema = Text(root, "schema");
        if (schema != Schema) throw new InvalidDataException($"不支持此原理图快照版本：{(schema.Length == 0 ? "未声明" : schema)}。");
        JsonElement source = default;
        if (Property(root, "source", out JsonElement rawSource) && rawSource.ValueKind == JsonValueKind.Object) source = rawSource;

        List<SchematicComponent> components = ReadComponents(root);
        List<SchematicNet> nets = BuildNets(components);
        SchematicSnapshot snapshot = new()
        {
            ProjectId = source.ValueKind == JsonValueKind.Object ? Text(source, "projectId") : "",
            ProjectName = source.ValueKind == JsonValueKind.Object ? Text(source, "projectName") : "",
            SchematicUuid = source.ValueKind == JsonValueKind.Object ? Text(source, "schematicUuid") : "",
            ClientVersion = source.ValueKind == JsonValueKind.Object ? Text(source, "clientVersion") : "",
            CapturedAt = source.ValueKind == JsonValueKind.Object && DateTimeOffset.TryParse(Text(source, "capturedAt"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset captured) ? captured : DateTimeOffset.MinValue,
            Components = components,
            Nets = nets
        };
        return new SchematicSnapshot
        {
            Schema = snapshot.Schema,
            ProjectId = snapshot.ProjectId,
            ProjectName = snapshot.ProjectName,
            SchematicUuid = snapshot.SchematicUuid,
            ClientVersion = snapshot.ClientVersion,
            CapturedAt = snapshot.CapturedAt,
            Components = snapshot.Components,
            Nets = snapshot.Nets,
            Hash = ComputeHash(snapshot)
        };
    }

    private static List<SchematicComponent> ReadComponents(JsonElement root)
    {
        if (!Property(root, "components", out JsonElement rawComponents) || rawComponents.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("原理图快照缺少 components 数组。");
        List<SchematicComponent> components = [];
        HashSet<string> references = new(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement item in rawComponents.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) throw new InvalidDataException("原理图快照中的器件格式无效。");
            string reference = Text(item, "reference");
            if (reference.Length == 0) throw new InvalidDataException("原理图快照中的器件缺少位号。");
            if (!references.Add(reference)) throw new InvalidDataException($"原理图快照中的器件位号重复：{reference}。");
            List<SchematicPin> pins = [];
            if (Property(item, "pins", out JsonElement rawPins))
            {
                if (rawPins.ValueKind != JsonValueKind.Array) throw new InvalidDataException($"器件 {reference} 的引脚格式无效。");
                foreach (JsonElement rawPin in rawPins.EnumerateArray())
                {
                    if (rawPin.ValueKind != JsonValueKind.Object) continue;
                    string number = Text(rawPin, "number");
                    if (number.Length == 0) continue;
                    string name = Text(rawPin, "name");
                    string net = Text(rawPin, "net");
                    pins.Add(new(number, name.Length == 0 ? number : name, net.Length == 0 ? null : net));
                }
            }
            Dictionary<string, string> attributes = new(StringComparer.OrdinalIgnoreCase);
            if (Property(item, "attributes", out JsonElement rawAttributes) && rawAttributes.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in rawAttributes.EnumerateObject())
                {
                    if (property.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                        attributes[property.Name] = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() ?? "" : property.Value.GetRawText();
                }
            foreach(var (jsonName,attribute) in new[]{("deviceName","DeviceName"),("value","Value"),("description","Description")})
            {
                string value=Text(item,jsonName);
                if(!string.IsNullOrWhiteSpace(value)&&(!attributes.TryGetValue(attribute,out var existing)||string.IsNullOrWhiteSpace(existing)))
                    attributes[attribute]=value;
            }
            }
            pins.Sort((left, right) => ComparePinNumbers(left.Number, right.Number));
            components.Add(new(reference, Text(item, "name"), NullIfEmpty(Text(item, "footprint")), pins, attributes));
        }
        components.Sort((left, right) => CompareReferences(left.Reference, right.Reference));
        return components;
    }

    private static List<SchematicNet> BuildNets(IEnumerable<SchematicComponent> components)
    {
        Dictionary<string, SortedSet<string>> nodes = new(StringComparer.Ordinal);
        foreach (SchematicComponent component in components)
            foreach (SchematicPin pin in component.Pins)
            {
                if (string.IsNullOrEmpty(pin.Net)) continue;
                if (!nodes.TryGetValue(pin.Net, out SortedSet<string>? set)) nodes[pin.Net] = set = new(StringComparer.Ordinal);
                set.Add($"{component.Reference}.{pin.Number}");
            }
        return nodes.Select(pair => new SchematicNet(pair.Key, pair.Value.ToArray()))
            .OrderBy(net => net.Name, StringComparer.Ordinal).ToList();
    }

    private static string ComputeHash(SchematicSnapshot snapshot)
    {
        StringBuilder canonical = new();
        canonical.Append("schema=").Append(snapshot.Schema).Append('\n');
        canonical.Append("project=").Append(snapshot.ProjectId).Append('\n');
        canonical.Append("schematic=").Append(snapshot.SchematicUuid).Append('\n');
        foreach (SchematicComponent component in snapshot.Components.OrderBy(c => c.Reference, StringComparer.Ordinal))
        {
            canonical.Append("C|").Append(component.Reference).Append('|').Append(component.Name).Append('|').Append(component.Footprint ?? "").Append('\n');
            foreach (var attribute in component.Attributes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                canonical.Append("A|").Append(attribute.Key).Append('|').Append(attribute.Value).Append('\n');
            foreach (SchematicPin pin in component.Pins.OrderBy(p => p.Number, StringComparer.Ordinal))
                canonical.Append("P|").Append(pin.Number).Append('|').Append(pin.Name).Append('|').Append(pin.Net ?? "").Append('\n');
        }
        foreach (SchematicNet net in snapshot.Nets.OrderBy(n => n.Name, StringComparer.Ordinal))
            canonical.Append("N|").Append(net.Name).Append('|').Append(string.Join(",", net.Nodes.OrderBy(n => n, StringComparer.Ordinal))).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()))).ToLowerInvariant();
    }

    private static bool Property(JsonElement parent, string name, out JsonElement value)
    {
        value = default;
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out value);
    }

    private static string Text(JsonElement parent, string name)
    {
        if (!Property(parent, name, out JsonElement value) || value.ValueKind != JsonValueKind.String) return "";
        return (value.GetString() ?? "").Trim();
    }

    private static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;

    private static int ComparePinNumbers(string left, string right)
    {
        bool leftNumeric = int.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out int leftNumber);
        bool rightNumeric = int.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out int rightNumber);
        if (leftNumeric && rightNumeric) return leftNumber.CompareTo(rightNumber);
        if (leftNumeric != rightNumeric) return leftNumeric ? -1 : 1;
        return StringComparer.OrdinalIgnoreCase.Compare(left, right);
    }

    private static int CompareReferences(string left, string right) => StringComparer.OrdinalIgnoreCase.Compare(left, right);
}
