using System.Globalization;
using System.Text.Json;

namespace ESP32CubeMX.Core;

// HAL2 clocks are NOT HAL1 RCC register fields. The DFP graph is imported
// independently, using its real coordinates, topology and declared values.
// ComputedHz means the arithmetic implied by the descriptor's default controls;
// it is not a verified running clock or permission to modify a project.
public sealed record Stm32Hal2ClockChoice(string Token, decimal? Number, string Label, bool Removed);
public sealed record Stm32Hal2ClockInput(string Id, string From, string Label, string Description, bool? Available);
public sealed record Stm32Hal2ClockAction(string Type, string Condition, string Message, IReadOnlyList<Stm32Hal2ClockChoice> Choices);
public sealed record Stm32Hal2ClockEdge(string From, string To, string InputId, bool? DefaultSelected, bool InOutputTargets, bool InMuxInputs);
public sealed record Stm32Hal2ClockRoutingPoint(double X, double Y, int? Index, string Kind);
public sealed record Stm32Hal2ClockTransition(string Id, string SourceTaskId, string TargetTaskId, IReadOnlyList<Stm32Hal2ClockRoutingPoint> Points);
public sealed record Stm32Hal2ClockDiagnostic(string NodeId, string Code, string Message);

public sealed record Stm32Hal2ClockNode(
    string Id, string Kind, string Label, string Description, string Role, string Block,
    string OutputClockId, string Unit, string UnitFactor,
    double X, double Y, double Width, double Height,
    string RawDefault, string RawValue, string Orientation,
    decimal? DeclaredHz, decimal? RecordedHz, decimal? ComputedHz, decimal? Fraction,
    decimal? Minimum, decimal? Maximum,
    IReadOnlyList<string> OutputTargets, IReadOnlyList<Stm32Hal2ClockInput> MuxInputs,
    IReadOnlyList<Stm32Hal2ClockChoice> Choices, IReadOnlyList<Stm32Hal2ClockAction> Actions,
    IReadOnlyList<string> ClockedInstances, IReadOnlyList<string> FractionTargets,
    decimal? FractionDivisor, bool TrustZoneResource, bool RequiresContext,
    bool IsDecoration, string OrphanLabel)
{
    public bool CanEdit => false;
    public bool IsFrequencyOutput => Kind == "editableValue";
    public bool? NominalWithinBounds => Kind=="fractionalValue" || IsDecoration || ComputedHz is not {} f || (Minimum is null && Maximum is null) ? null : (Minimum is null || f >= Minimum) && (Maximum is null || f <= Maximum);
    public bool? MatchesDeclaredFrequency => DeclaredHz.HasValue && ComputedHz.HasValue
        ? Math.Abs(DeclaredHz.Value - ComputedHz.Value) <= 1m : null;
}

public sealed record Stm32Hal2ClockSnapshot(
    string TreeId, string SchemaVersion, string MasterVersion, string Version, string Copyright,
    IReadOnlyList<Stm32Hal2ClockNode> Nodes, IReadOnlyList<Stm32Hal2ClockEdge> Edges,
    IReadOnlyList<Stm32Hal2ClockTransition> Transitions, IReadOnlyList<Stm32Hal2ClockDiagnostic> Diagnostics)
{
    public bool CanEdit => false; // no unproved HAL2 source/voltage/constraint/IOC writes
    public string? SourceFile { get; init; } // source identity for diagnostics; never copied into the project
}

public static class Stm32Hal2Clock
{
    private static readonly StringComparer Ids = StringComparer.Ordinal;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static Stm32Hal2ClockSnapshot Load(string path)
    {
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 96 });
        return Parse(doc.RootElement) with { SourceFile = Path.GetFullPath(path) };
    }

    public static Stm32Hal2ClockSnapshot Parse(JsonElement root)
    {
        var tree = Field(root, "tree");
        var elements = Field(tree, "elements");
        if (elements.ValueKind != JsonValueKind.Array) throw new InvalidDataException("HAL2 clock descriptor has no tree.elements array.");
        var version = String(tree, "schema_version");
        if (!version.StartsWith("1.", StringComparison.Ordinal)) throw new InvalidDataException("Unsupported HAL2 clock schema: " + version);
        var notes = new List<Stm32Hal2ClockDiagnostic>();
        void Note(string id, string code, string text) => notes.Add(new(id, code, text));
        var nodes = new Dictionary<string, Stm32Hal2ClockNode>(Ids);
        foreach (var item in elements.EnumerateArray())
        {
            var id = String(item, "id");
            var kind = String(item, "type");
            if (id.Length == 0 || kind.Length == 0) throw new InvalidDataException("HAL2 clock node is missing id/type.");
            if (nodes.ContainsKey(id)) throw new InvalidDataException("Duplicate HAL2 clock node: " + id);
            var label = String(Field(item, "label"), "text");
            var position = Field(item, "position");
            var size = Field(item, "size");
            var unit = Field(item, "unit");
            var rawDef = String(item, "default");
            var rawVal = String(item, "value");
            var freq = kind is "fixedSource" or "variableSource" or "distinctFrequencieOscillator" or "editableValue";
            var decoration = kind == "RectangularShape";
            var actions = Items(item, "actions").Select(a => new Stm32Hal2ClockAction(
                String(a, "type"), String(a, "condition"), String(a, "message"), Choices(a))).ToArray();
            var inputs = Items(item, "possible_Input").Select(i => new Stm32Hal2ClockInput(
                String(i, "input_Id"), String(i, "from"), String(i, "label"), String(i, "description"), Bool(i, "available"))).ToArray();
            var tz = Bool(item, "isTrustZone") == true;
            var divisor = Field(item, "fracDivisor");
            decimal? denominator = Power(Num(Field(divisor, "base")), Num(Field(divisor, "power")));
            bool context = actions.Length != 0 || tz || kind == "distinctFrequencieOscillator";
            var node = new Stm32Hal2ClockNode(id, kind, label, String(item, "description"), String(item, "role"), String(item, "block"),
                String(item, "outputClockId"), String(unit, "text"), String(unit, "factor"),
                Coordinate(position, "x"), Coordinate(position, "y"), Coordinate(size, "width"), Coordinate(size, "height"),
                rawDef, rawVal, String(item, "orientation"),
                freq ? Num(Field(item, "default")) : null, freq ? Num(Field(item, "value")) : null, null, null,
                Num(Field(item, "min")), Num(Field(item, "max")), Strings(item, "outputTargets"), inputs,
                Choices(item), actions, Strings(item, "clocked_instance"), Strings(item, "multiplicatorFactor"),
                denominator, tz, context, decoration, String(Field(item, "orphanLink"), "label"));
            nodes.Add(id, node);
            if (!decoration && kind != "multiplexor" && rawDef != rawVal &&
                !(Number(rawDef) is {} d && Number(rawVal) is {} v && d == v))
                Note(id, "DefaultValueConflict", "Descriptor default and recorded control value differ; nominal evaluation uses default only.");
        }

        // outputTargets are the electrical graph; transitions are artwork and may
        // deliberately omit orphan-labelled wires. Mux possible_Input carries
        // its exact selector token (numeric value is an unrelated/stale index).
        var upstream = nodes.Keys.ToDictionary(id => id, _ => new HashSet<string>(Ids), Ids);
        foreach (var node in nodes.Values)
        foreach (var target in node.OutputTargets)
        {
            if (upstream.TryGetValue(target, out var incoming)) incoming.Add(node.Id);
            else Note(node.Id, "MissingOutputTarget", "Unknown output target: " + target);
        }
        var edges = new List<Stm32Hal2ClockEdge>();
        foreach (var node in nodes.Values)
        {
            var incoming = upstream[node.Id];
            if (node.Kind == "multiplexor")
            {
                foreach (var input in node.MuxInputs)
                {
                    var paired = incoming.Contains(input.From);
                    if (!paired || !nodes.ContainsKey(input.From))
                        Note(node.Id, "UnpairedMuxInput", "Mux input lacks matching source outputTargets: " + input.Id + " <- " + input.From);
                    edges.Add(new(input.From, node.Id, input.Id, Ids.Equals(input.Id, node.RawDefault), paired, true));
                }
                foreach (var from in incoming.Where(from => !node.MuxInputs.Any(i => Ids.Equals(i.From, from))))
                {
                    Note(node.Id, "UnpairedMuxTarget", "Source outputTargets has no corresponding mux input: " + from);
                    edges.Add(new(from, node.Id, "", null, true, false));
                }
            }
            else
                foreach (var from in incoming) edges.Add(new(from, node.Id, "", null, true, false));
        }

        var memo = new Dictionary<string, (decimal? Hz, decimal? Fraction, bool RequiresContext)>(Ids);
        var visiting = new HashSet<string>(Ids);
        (decimal? Hz, decimal? Fraction, bool RequiresContext) Eval(string id)
        {
            if (memo.TryGetValue(id, out var hit)) return hit;
            if (!nodes.TryGetValue(id, out var node)) return (null, null, true);
            if (!visiting.Add(id)) { Note(id, "Cycle", "Default-selected graph contains a cycle."); return (null, null, true); }
            decimal? hz = null, fraction = null;
            bool context = node.RequiresContext || notes.Any(n => n.NodeId == id && n.Code == "DefaultValueConflict");
            var raw = Number(node.RawDefault);
            var parents = upstream[id];
            bool ValidChoice(decimal x) => node.Choices.Count == 0 ||
                node.Choices.Any(c => !c.Removed && c.Number == x);
            decimal? Single(IEnumerable<string> sources)
            {
                var list = sources.Distinct(Ids).ToArray();
                if (list.Length != 1) return null;
                var data = Eval(list[0]);
                context |= data.RequiresContext;
                return data.Hz;
            }

            try
            {
                switch (node.Kind)
                {
                    case "RectangularShape":
                        break;
                    case "fixedSource": case "variableSource": case "distinctFrequencieOscillator":
                        if (raw is > 0 && ValidChoice(raw.Value) && parents.Count == 0) hz = raw;
                        break;
                    case "multiplexor":
                    {
                        var selected = node.MuxInputs.Where(i => Ids.Equals(i.Id, node.RawDefault)).ToArray();
                        if (selected.Length == 1 && parents.Contains(selected[0].From))
                        {
                            // "available" is configured at runtime; retain the original
                            // flag but never interpret a false placeholder as a clock value.
                            context |= selected[0].Available.HasValue;
                            hz = Single([selected[0].From]);
                        }
                        else Note(id, "UnresolvedMuxDefault", "No unique, connected input matching the declared default token.");
                        break;
                    }
                    case "divider":
                        if (raw is > 0 && ValidChoice(raw.Value) && Single(parents) is {} divInput) hz = divInput / raw.Value;
                        break;
                    case "fractionalValue":
                        // HAL2 DFPs put FRACN inline between M and N; the
                        // upstream Hz is carried unchanged while the fractional
                        // numerator is supplied separately to the bound N.
                        // A standalone numerator (no input) is also unambiguous.
                        if (parents.Count <= 1 && raw is >= 0 && node.FractionDivisor is > 0 &&
                            raw < node.FractionDivisor && (node.Minimum is null || raw >= node.Minimum) &&
                            (node.Maximum is null || raw <= node.Maximum))
                        {
                            fraction = raw.Value / node.FractionDivisor.Value;
                            if (parents.Count == 1) hz = Single(parents);
                        }
                        break;
                    case "multiplier":
                    {
                        var fractional = parents.Where(x => nodes[x].Kind == "fractionalValue").ToArray();
                        var realParents = parents.Except(fractional, Ids).ToArray();
                        if (raw is > 0 && ValidChoice(raw.Value) && fractional.Length <= 1)
                        {
                            decimal? correction = 0, source = null;
                            if (fractional.Length == 1)
                            {
                                var fn = nodes[fractional[0]];
                                var f = Eval(fn.Id);
                                context |= f.RequiresContext;
                                correction = fn.FractionTargets.Count == 1 && Ids.Equals(fn.FractionTargets[0], id) ? f.Fraction : null;
                                if (realParents.Length == 0 && upstream[fn.Id].Count == 1) source = f.Hz;
                                else if (realParents.Length == 1 && upstream[fn.Id].Count == 0) source = Single(realParents);
                                // Multiple independent frequency inputs are ambiguous.
                            }
                            else source = Single(realParents);
                            if (source.HasValue && correction.HasValue) hz = source.Value * (raw.Value + correction.Value);
                        }
                        break;
                    }
                    case "editableValue":
                        hz = Single(parents);
                        break;
                    default:
                        Note(id, "UnsupportedNodeType", "Unknown HAL2 clock node kind: " + node.Kind);
                        context = true;
                        break;
                }
            }
            catch (OverflowException) { Note(id, "NumericOverflow", "Default frequency arithmetic exceeded decimal range."); }
            finally { visiting.Remove(id); }

            if (!node.IsDecoration && node.Kind != "fractionalValue" && !hz.HasValue)
                Note(id, "UnresolvedFrequency", "Default frequency is not derivable from the supplied graph.");
            if (node.Kind == "fractionalValue" && !fraction.HasValue)
                Note(id, "UnresolvedFraction", "Fractional numerator/divisor or binding is not verified.");
            if (node.Kind != "fractionalValue" && hz is {} h && ((node.Minimum is {} min && h < min) || (node.Maximum is {} max && h > max)))
            {
                Note(id, "DeclaredLimitConflict", "Nominal calculation is outside the descriptor's numeric bounds.");
                context = true;
            }
            if (hz is {} computed && node.DeclaredHz is {} declared && Math.Abs(computed - declared) > 1m)
            {
                Note(id, "DeclaredFrequencyConflict", "Nominal calculation differs from the descriptor's declared frequency.");
                context = true;
            }
            return memo[id] = (hz, fraction, context);
        }

        // Iterate the stable original insertion order; do not mutate nodes while
        // calculating. Every result is independent of any saved derived field.
        var results = new List<Stm32Hal2ClockNode>(nodes.Count);
        foreach (var node in nodes.Values)
        {
            var data = Eval(node.Id);
            results.Add(node with { ComputedHz = data.Hz, Fraction = data.Fraction, RequiresContext = data.RequiresContext });
        }
        var transitions = Items(tree, "transitions").Select(t => new Stm32Hal2ClockTransition(
            String(t, "id"), String(t, "sourceTaskId"), String(t, "targetTaskId"),
            Items(t, "transitionRoutingPoint").Select(p => new Stm32Hal2ClockRoutingPoint(
                Coordinate(p, "x"), Coordinate(p, "y"), Integer(p, "pointIndex"), String(p, "kind"))).ToArray())).ToArray();

        return new(String(tree, "id"), version, String(root, "master_clock_version"), String(root, "version"), String(root, "copyright"),
            results.AsReadOnly(), edges.AsReadOnly(), transitions, notes.AsReadOnly());
    }

    private static JsonElement Field(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var value) ? value : default;
    private static IEnumerable<JsonElement> Items(JsonElement e, string key) =>
        Field(e, key) is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().ToArray() : [];
    private static string Token(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString() ?? "",
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => e.GetRawText(),
        _ => ""
    };
    private static string String(JsonElement e, string key) => Token(Field(e, key));
    private static string[] Strings(JsonElement e, string key) => Items(e, key).Select(Token).Where(x => x.Length != 0).ToArray();
    private static decimal? Number(string s) => decimal.TryParse(s, NumberStyles.Float, Invariant, out var x) ? x : null;
    private static decimal? Num(JsonElement e) => Number(Token(e));
    private static bool? Bool(JsonElement e, string key) => Field(e, key).ValueKind switch
    {
        JsonValueKind.True => true, JsonValueKind.False => false, _ => null
    };
    private static Stm32Hal2ClockChoice[] Choices(JsonElement e) => Items(e, "oneOf").Select(c =>
        new Stm32Hal2ClockChoice(String(c, "const"), Num(Field(c, "const")), String(c, "titre"), Bool(c, "isRemoved") == true)).ToArray();
    private static double Coordinate(JsonElement e, string key) =>
        double.TryParse(String(e, key), NumberStyles.Float, Invariant, out var d) && double.IsFinite(d) ? d : 0;
    private static int? Integer(JsonElement e, string key) => int.TryParse(String(e, key), NumberStyles.Integer, Invariant, out int n) ? n : null;
    private static decimal? Power(decimal? b, decimal? p)
    {
        if (b is not (> 0 and <= 16) || p is not (>= 0 and <= 32) || decimal.Truncate(p.Value) != p.Value) return null;
        try { decimal value = 1; for (int i = 0; i < (int)p.Value; i++) value *= b.Value; return value; }
        catch (OverflowException) { return null; }
    }
}