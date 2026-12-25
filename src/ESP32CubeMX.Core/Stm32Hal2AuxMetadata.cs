using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public sealed record Stm32Hal2ResourceRef(string Name,string Type,bool? Optional,JsonElement Raw);
public sealed record Stm32Hal2DmaChannel(string Name,string EntityType,JsonElement Features);
public sealed record Stm32Hal2DmaInstance(string Name,string Type,string EntityType,string DigitalName,
    IReadOnlyList<Stm32Hal2DmaChannel> Channels,JsonElement Features,JsonElement MasterPorts);
public sealed record Stm32Hal2DmaLink(string DmaInstance,string Event,string SourceInstance,string SignalId,string Type);
public sealed record Stm32Hal2Dma(string SchemaVersion,string Version,IReadOnlyList<Stm32Hal2DmaInstance> Instances,IReadOnlyList<Stm32Hal2DmaLink> Links);

public sealed record Stm32Hal2Interrupt(string Name,string Type,string Description,IReadOnlyList<string> Acronyms,
    IReadOnlyList<Stm32Hal2ResourceRef> Instances,int? Priority,bool? Settable,bool? UsedAtReset,
    bool? Secure,bool? NonSecure,string Comment,int? DocumentedIrqNumber)
{
    // IRQ number is carried only in the ST descriptor's $comment, not a separate
    // machine-readable IRQ declaration. Keep it nullable/read-only and retain source.
}
public sealed record Stm32Hal2NvicInstance(string Instance,string CpuInstance,string CoreType,int? PriorityBits,
    bool? PriorityGrouping,IReadOnlyList<Stm32Hal2Interrupt> Interrupts);
public sealed record Stm32Hal2Nvic(string SchemaVersion,string Version,IReadOnlyList<Stm32Hal2NvicInstance> Instances);

public sealed record Stm32Hal2ExtiSource(string Instance,string Type,string Pin,string Source);
public sealed record Stm32Hal2ExtiLine(string LineId,bool? Configurable,string ConnectedNvic,IReadOnlyList<Stm32Hal2ExtiSource> Sources);
public sealed record Stm32Hal2Exti(string SchemaVersion,string Version,IReadOnlyList<Stm32Hal2ExtiLine> Lines)
{
    // A physical package pad must first be verified against the exact pinout and then
    // the line mapping. Source records name a canonical port pin, not necessarily the
    // package alias. This does NOT implement EXTI triggering or security.
    public IReadOnlyList<string> LinesForPad(Stm32Hal2DiePad pad)
    {
        if(!pad.IsGpio||pad.Port.Length==0||pad.Index is not int index)return [];
        string canonical="P"+pad.Port+index.ToString(CultureInfo.InvariantCulture);
        return Lines.Where(l=>l.Sources.Any(s=>s.Type=="gpio"&&s.Pin==canonical)).Select(l=>l.LineId).ToArray();
    }
}

public sealed record Stm32Hal2DeviceRestrictions(string OrderCode,IReadOnlyList<string> RemovedPeripherals,
    IReadOnlyList<string> RemovedMiddlewares,IReadOnlyList<string> RemovedUtilities);
public sealed class Stm32Hal2Limitations
{
    public string SchemaVersion { get; }
    public string Version { get; }
    public IReadOnlyDictionary<string,Stm32Hal2DeviceRestrictions> OrderCodes { get; }
    internal Stm32Hal2Limitations(string schema,string version,IReadOnlyDictionary<string,Stm32Hal2DeviceRestrictions> orderCodes)
    {SchemaVersion=schema;Version=version;OrderCodes=orderCodes;}
    /// <summary>Null means no exact record, NOT that a SKU has no limitations.</summary>
    public Stm32Hal2DeviceRestrictions? For(string orderCode)=>OrderCodes.GetValueOrDefault(orderCode);
}
public sealed record Stm32Hal2ConfigurationElement(string Name,string Description,string Category,string ConfigurationType,
    bool? Configurable,IReadOnlyList<Stm32Hal2ResourceRef> AssociatedPeripherals,JsonElement DocLink,JsonElement Functions,
    JsonElement ConfigurableElements,JsonElement DeniedElements,JsonElement Raw);
public sealed record Stm32Hal2ConfigurationMapping(string SchemaVersion,string Version,string Series,
    IReadOnlyList<Stm32Hal2ConfigurationElement> Elements);

public static partial class Stm32Hal2Metadata
{
    private static bool? Bool(JsonElement obj,string key)=>Optional(obj,key).ValueKind switch{
        JsonValueKind.True=>true,JsonValueKind.False=>false,_=>null};
    private static Stm32Hal2ResourceRef RefItem(JsonElement x)=>new(Text(x,"name"),Str(x,"type"),Bool(x,"optional"),x.Clone());
    public static Stm32Hal2Dma LoadDma(string path)
    {using var s=File.OpenRead(path);using var d=JsonDocument.Parse(s);return ReadDma(d.RootElement);}
    public static Stm32Hal2Exti LoadExti(string path)
    {using var s=File.OpenRead(path);using var d=JsonDocument.Parse(s);return ReadExti(d.RootElement);}
    public static Stm32Hal2Nvic LoadNvic(string path)
    {using var s=File.OpenRead(path);using var d=JsonDocument.Parse(s);return ReadNvic(d.RootElement);}
    public static Stm32Hal2Limitations LoadLimitations(string path)
    {using var s=File.OpenRead(path);using var d=JsonDocument.Parse(s);return ReadLimitations(d.RootElement);}
    public static Stm32Hal2ConfigurationMapping LoadConfigurationMapping(string path)
    {using var s=File.OpenRead(path);using var d=JsonDocument.Parse(s);return ReadConfigurationMapping(d.RootElement);}
    public static Stm32Hal2Dma ReadDma(JsonElement root)
    {
        string schema=Schema(root);
        var instances=Items(root,"instances",true).Select(x=>new Stm32Hal2DmaInstance(Text(x,"name"),Text(x,"peripheralType"),
            Str(x,"entityType"),Str(x,"digitalName"),Items(x,"channels",true).Select(c=>new Stm32Hal2DmaChannel(Text(c,"name"),
                Str(c,"entityType"),Keep(c,"features"))).ToArray(),Keep(x,"features"),Keep(x,"master_ports"))).ToArray();
        Distinct(instances.Select(i=>i.Name),"DMA controller");
        Distinct(instances.SelectMany(i=>i.Channels).Select(c=>c.Name),"DMA channel");
        var links=Items(root,"interconnect",true).Select(c=>new Stm32Hal2DmaLink(Text(c,"dmaInstance"),Text(c,"event"),Text(c,"instance"),
            Str(c,"signal_id"),Text(c,"type"))).ToArray();
        var names=instances.Select(i=>i.Name).ToHashSet(StringComparer.Ordinal);
        foreach(var l in links)if(!names.Contains(l.DmaInstance))throw new InvalidDataException("Unknown DMA controller "+l.DmaInstance);
        return new(schema,Str(root,"version"),instances,links);
    }
    private static int? IrqComment(string comment)
    {
        var m=Regex.Match(comment,@"(?:^|,\s*)irq_number=(-?\d+)\s*$",RegexOptions.CultureInvariant);
        return m.Success&&int.TryParse(m.Groups[1].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int num)?num:null;
    }
    public static Stm32Hal2Nvic ReadNvic(JsonElement root)
    {
        string schema=Schema(root);
        var instances=Items(root,"instances",true).Select(x=>new Stm32Hal2NvicInstance(Text(x,"instance"),Text(x,"cpu_instance"),Text(x,"core_type"),
            Number(x,"priority_bits"),Bool(x,"priority_grouping"),Items(x,"interrupts",true).Select(r=>{
                var access=Optional(r,"access");string comment=Str(r,"$comment");
                // Identical exception names in secure and non-secure contexts are meaningful.
                // Do not deduplicate or merge by name/IRQ number.
                return new Stm32Hal2Interrupt(Text(r,"name"),Text(r,"type"),Str(r,"description"),Strings(r,"acronyms"),
                    Items(r,"instances").Select(RefItem).ToArray(),Number(r,"priority"),Bool(r,"settable"),Bool(r,"used_at_reset"),
                    Bool(access,"secure"),Bool(access,"non_secure"),comment,IrqComment(comment));
            }).ToArray())).ToArray();
        Distinct(instances.Select(i=>i.Instance),"NVIC instance");
        return new(schema,Str(root,"version"),instances);
    }
    public static Stm32Hal2Exti ReadExti(JsonElement root)
    {
        string schema=Schema(root);
        var lines=Items(root,"lines",true).Select(l=>new Stm32Hal2ExtiLine(Text(l,"line_id"),Bool(l,"configurable"),Str(l,"connected_nvic"),
            Items(l,"interconnect",true).Select(s=>new Stm32Hal2ExtiSource(Text(s,"instance"),Text(s,"type"),Str(s,"pin"),Str(s,"source"))).ToArray())).ToArray();
        Distinct(lines.Select(l=>l.LineId),"EXTI line");
        return new(schema,Str(root,"version"),lines);
    }
    public static Stm32Hal2Limitations ReadLimitations(JsonElement root)
    {
        string schema=Schema(root);
        var rows=Require(root,"limitations",JsonValueKind.Object).EnumerateObject().ToArray();
        Distinct(rows.Select(r=>r.Name),"order code");
        return new(schema,Str(root,"version"),rows.ToDictionary(r=>r.Name,r=>new Stm32Hal2DeviceRestrictions(r.Name,
            Strings(r.Value,"removed_peripherals",true),Strings(r.Value,"removed_middlewares",true),Strings(r.Value,"removed_utilities",true)),StringComparer.Ordinal));
    }
    public static Stm32Hal2ConfigurationMapping ReadConfigurationMapping(JsonElement root)
    {
        string schema=Schema(root);
        return new(schema,Str(root,"version"),Text(root,"series"),Items(root,"configurable_elements",true).Select(e=>
            new Stm32Hal2ConfigurationElement(Text(e,"name"),Str(e,"description"),Str(e,"category"),Str(e,"configurationType"),
                Bool(e,"configurable"),Items(e,"associatedPeripherals").Select(RefItem).ToArray(),Keep(e,"docLink"),
                Keep(e,"functions"),Keep(e,"configurableElements"),Keep(e,"deniedElements"),e.Clone())).ToArray());
    }
}
