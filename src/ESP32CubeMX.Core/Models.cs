using System.Text.Json;
using System.Text.Json.Serialization;

namespace ESP32CubeMX.Core;

public sealed class ProjectConfig
{
    public int FormatVersion { get; set; } = 1;
    public string Name { get; set; } = "MyESP32Project";
    public string Target { get; set; } = "esp32s3";
    public string Framework { get; set; } = ProjectFrameworks.EspIdf;
    public string Board { get; set; } = "通用 SoC";
    public string PackageId { get; set; } = "";
    public int CpuFrequencyMHz { get; set; } = 240;
    public int FlashSizeMb { get; set; } = 4;
    public bool OctalMemory { get; set; }
    public bool EnableWifi { get; set; }
    public bool EnableBluetooth { get; set; }
    public string SdkPath { get; set; } = "";
    public List<PinAssignment> Pins { get; set; } = [];
    public List<PeripheralConfig> Peripherals { get; set; } = [];
    public List<PartitionConfig> Partitions { get; set; } = [];
    public List<TaskConfig> Tasks { get; set; } = [];
    public Dictionary<string, string> Kconfig { get; set; } = [];
}

public sealed class PinAssignment
{
    public int Pin { get; set; }
    public string Function { get; set; } = "GPIO_Input";
    public string Label { get; set; } = "";
    public bool Locked { get; set; }
    public bool PullUp { get; set; }
    public bool PullDown { get; set; }
}

public sealed class PeripheralConfig
{
    public string Kind { get; set; } = "";
    public string Instance { get; set; } = "";
    public Dictionary<string, string> Parameters { get; set; } = [];
}

public sealed class PartitionConfig
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "data";
    public string Subtype { get; set; } = "nvs";
    public string Offset { get; set; } = "";
    public string Size { get; set; } = "24K";
    public string Flags { get; set; } = "";
}

public sealed class TaskConfig
{
    public string Name { get; set; } = "worker";
    public int Priority { get; set; } = 5;
    public int StackSize { get; set; } = 4096;
    public int Core { get; set; } = -1;
}

public sealed record Diagnostic(string Severity, string Message);

public static class ProjectStore
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public static ProjectConfig Load(string file)
    {
        var project = JsonSerializer.Deserialize<ProjectConfig>(File.ReadAllText(file), Json)
            ?? throw new InvalidDataException("工程文件内容为空。");
        if (project.FormatVersion != 1) throw new InvalidDataException("工程文件格式版本不受支持。");
        if (string.IsNullOrWhiteSpace(project.Framework)) project.Framework = ProjectFrameworks.EspIdf;
        _ = ChipCatalog.Get(project.Target);
        return project;
    }

    public static void Save(ProjectConfig project, string file) => WriteAtomically(file, JsonSerializer.Serialize(project, Json));

    internal static void WriteAtomically(string file, string text)
    {
        file = Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, text);
            File.Move(temporary, file, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
