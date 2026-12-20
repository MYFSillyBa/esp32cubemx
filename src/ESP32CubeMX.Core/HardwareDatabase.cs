using System.Reflection;
using System.Text.Json;

namespace ESP32CubeMX.Core;

public sealed record AdcMapping(int Unit, int Channel, int Gpio);
public sealed record TouchMapping(int Channel,int Gpio);
public sealed record SiliconVariant(string Template,string Name,int IntegratedFlashMb,int IntegratedPsramMb,bool OctalMemoryRequired,bool OctalFlashRequired=false);

public sealed class SocHardware
{
    public string Source { get; init; } = "";
    public Dictionary<string, string> Hashes { get; init; } = [];
    public Dictionary<string, long> Caps { get; init; } = [];
    public int[] Pins { get; init; } = [];
    public int[] InputOnly { get; init; } = [];
    public AdcMapping[] Adc { get; init; } = [];
    public TouchMapping[] Touch { get; init; } = [];
    public int[] RtcPins { get; init; } = [];
    public int[] DeepWakePins { get; init; } = [];
    public Dictionary<string, int> Matrix { get; init; } = [];
    public string[] ClockSources { get; init; } = [];
    public Dictionary<string,string[]> PeripheralClocks { get; init; } = [];
    public Dictionary<string, string> IoMux { get; init; } = [];
    public Dictionary<string,int[]> FixedSignals { get; init; } = [];

    public int Count(string name) => checked((int)Caps.GetValueOrDefault("SOC_" + name));
    public bool Supports(string name) => Count(name + "_SUPPORTED") != 0;
}

public static class HardwareDatabase
{
    public static IReadOnlyDictionary<string, SocHardware> Socs { get; } = Read<Dictionary<string, SocHardware>>("soc.json");
    public static IReadOnlyList<DevicePackage> Packages { get; } = Read<DevicePackage[]>("packages.json");
    public static IReadOnlyList<SiliconVariant> Variants { get; } = Read<SiliconVariant[]>("variants.json");
    public static IReadOnlyDictionary<string,ClockTreeMetadata> ClockTrees { get; }=Read<Dictionary<string,ClockTreeMetadata>>("clock-trees.json");
    public static SocHardware Get(string target) => Socs.TryGetValue(target, out var soc)
        ? soc : throw new ArgumentException($"未知芯片 {target}。");

    private static T Read<T>(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ESP32CubeMX.Core.Database." + name)
            ?? throw new InvalidDataException($"找不到硬件数据库 {name}。");
        return JsonSerializer.Deserialize<T>(stream, ProjectStore.Json)
            ?? throw new InvalidDataException($"硬件数据库 {name} 内容为空。");
    }
}
