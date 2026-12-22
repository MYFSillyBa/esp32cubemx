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
    public bool EnablePsram { get; set; }
    public bool EnableWifi { get; set; }
    public bool EnableBluetooth { get; set; }
    public string SdkPath { get; set; } = "";
    public List<PinAssignment> Pins { get; set; } = [];
    public List<PeripheralConfig> Peripherals { get; set; } = [];
    public List<PartitionConfig> Partitions { get; set; } = [];
    public List<TaskConfig> Tasks { get; set; } = [];
    public List<RtosObjectConfig> RtosObjects { get; set; } = [];
    public List<ComponentDependency> Components { get; set; } = [];
    public PowerConfig Power { get; set; } = new();
    public WirelessConfig Wireless { get; set; } = new();
    public bool EnableNvs { get; set; }
    public int GpioInterruptPriority { get; set; }
    public WatchdogConfig Watchdog { get; set; } = new();
    public Dictionary<string, string> Kconfig { get; set; } = [];
    public SchematicSyncState? SchematicSync { get; set; }
    public List<DatasheetReference> Datasheets { get; set; } = [];
    public List<BoardDeviceConfig> BoardDevices { get; set; } = [];
    public List<ApplicationAction> ApplicationActions { get; set; } = [];
    public FirmwareProgram? Firmware { get; set; }
    public VerificationConfig Verification { get; set; } = new();
}

public sealed class PinAssignment
{
    public int Pin { get; set; }
    public string Function { get; set; } = "GPIO_Input";
    public string Label { get; set; } = "";
    public bool Locked { get; set; }
    public bool PullUp { get; set; }
    public bool PullDown { get; set; }
    public bool InitialHigh { get; set; }
    public int DriveStrength { get; set; } = -1;
    public string InterruptMode { get; set; } = "Both";
    public bool Hold { get; set; }
}

public sealed class PeripheralConfig
{
    public string Kind { get; set; } = "";
    public string Instance { get; set; } = "";
    public string ClockSource { get; set; } = "";
    public Dictionary<string, string> Parameters { get; set; } = [];
    public List<BusDeviceConfig> Devices { get; set; } = [];
}

public sealed class BusDeviceConfig
{
    public string Name { get; set; } = "device1";
    public int Address { get; set; } = 81;
    public int SpeedHz { get; set; } = 100000;
    public int Mode { get; set; }
    public int ChipSelect { get; set; } = 1;
    public bool TenBitAddress { get; set; }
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
    public int PeriodMs { get; set; }
    public int DeadlineMs { get; set; }
    public int WorstExecutionUs { get; set; }
    public int BlockingUs { get; set; }
    public int ReleaseJitterUs { get; set; }
}

public sealed class RtosObjectConfig
{
    public string Name { get; set; } = "queue0";
    public string Kind { get; set; } = "Queue";
    public int Length { get; set; } = 8;
    public int ItemSize { get; set; } = 4;
    public int InitialCount { get; set; }
    public int PeriodMs { get; set; } = 1000;
    public bool AutoReload { get; set; } = true;
    public bool StartImmediately { get; set; }
}

public sealed class ComponentDependency
{
    public string Name { get; set; } = "espressif/";
    public string Version { get; set; } = "*";
}

public sealed class PowerConfig
{
    public bool DynamicFrequency { get; set; }
    public int MinimumMHz { get; set; } = 80;
    public bool AutomaticLightSleep { get; set; }
    public string SleepMode { get; set; } = "None";
    public long WakeupMicroseconds { get; set; } = 1000000;
    public int WakeupGpio { get; set; } = -1;
    public bool WakeOnHigh { get; set; }
    public int MipiLdoChannel { get; set; } = -1;
    public int MipiLdoVoltageMv { get; set; } = 2500;
    public double ActiveMa { get; set; } = 100;
    public double SleepMa { get; set; } = 0.01;
    public double DutyPercent { get; set; } = 10;
    public double BatteryMah { get; set; } = 1000;
}

public sealed class WatchdogConfig
{
    public bool Configure { get; set; }
    public bool InterruptEnabled { get; set; } = true;
    public int InterruptTimeoutMs { get; set; } = 300;
    public bool TaskEnabled { get; set; } = true;
    public int TaskTimeoutSeconds { get; set; } = 5;
    public bool TaskPanic { get; set; }
}

public sealed class WirelessConfig
{
    public string WifiMode { get; set; } = "STA";
    public string StaSsid { get; set; } = "";
    public string StaPassword { get; set; } = "";
    public string ApSsid { get; set; } = "ESP32";
    public string ApPassword { get; set; } = "";
    public int ApChannel { get; set; } = 1;
    public int ApConnections { get; set; } = 4;
    public string BluetoothMode { get; set; } = "BLE";
    public string BluetoothName { get; set; } = "ESP32CubeMX";
    public bool BleAdvertise { get; set; }
    public bool BleGattService { get; set; }
    public string BleServiceUuid { get; set; } = "91bcbe00-4a22-4f49-bb30-eaac1091ac01";
    public string BleCharacteristicUuid { get; set; } = "91bcbe00-4a22-4f49-bb30-eaac1091ac02";
}

public sealed record Diagnostic(string Severity, string Message, string Category = "配置", string Suggestion = "");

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
