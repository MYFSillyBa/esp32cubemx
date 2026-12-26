using System.Text.Json;
namespace ESP32CubeMX.Core;

/// <summary>Exact tested order codes with identical upstream compile, CPU, clock/IP and memory profiles.
/// The separate pin transaction still checks each actual ordered package and its SKU limitations.</summary>
internal static class Stm32Hal2GpioTargets
{
    private sealed record Row(string ppn,string order,string package,string die,string pack,string version,string template);
    private static readonly IReadOnlyDictionary<string,Row> Rows=Load();
    private static IReadOnlyDictionary<string,Row> Load()
    {
        using var stream=typeof(Stm32Hal2GpioTargets).Assembly.GetManifestResourceStream("ESP32CubeMX.Core.Database.hal2-gpio-targets.json")??
            throw new InvalidDataException("安装缺少 GPIO 型号映射。");
        return (JsonSerializer.Deserialize<Row[]>(stream)??[]).ToDictionary(x=>x.order,StringComparer.Ordinal);
    }
    internal static string? Template(string ppn,string order,string context) =>
        context=="NoTZ" && Rows.TryGetValue(order,out var r) && r.ppn==ppn ? r.template : null;
    internal static bool Matches(Stm32Hal2DeviceEntry entry,string order,string context) =>
        context=="NoTZ" && Rows.TryGetValue(order,out var r) && r.ppn==entry.Ppn && r.package==entry.Package &&
        r.die==entry.DieName && r.pack==entry.PackName && r.version==entry.PackVersion;
}
