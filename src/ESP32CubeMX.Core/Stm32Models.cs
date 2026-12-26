using System.Text.Json;

namespace ESP32CubeMX.Core;

/// <summary>Editable configuration for a native STM32 project. ESP32 keeps its ProjectConfig type.</summary>
public sealed class Stm32ProjectConfig
{
    public int FormatVersion { get; set; } = 1;
    public string Name { get; set; } = "MySTM32Project";
    public string Target { get; set; } = "stm32f407vg";
    public List<Stm32PinAssignment> Pins { get; set; } = [];
    public List<PeripheralConfig> Peripherals { get; set; } = [];
    public Stm32ClockConfig Clock { get; set; } = new();
    public string CubeF4Path { get; set; } = "";
    public bool GenerateCMake { get; set; } = true;
    public bool GenerateKeil { get; set; } = true;
}

public sealed class Stm32PinAssignment
{
    public string Pin { get; set; } = "";
    public string Function { get; set; } = "GPIO_Input";
    public string Label { get; set; } = "";
    public bool PullUp { get; set; }
    public bool PullDown { get; set; }
    public bool InitialHigh { get; set; }
    public string InterruptMode { get; set; } = "Both";
    public bool Locked { get; set; }
}

public sealed class Stm32ClockConfig
{
    /// <summary>SYSCLK source: HSI, HSE or PLL.</summary>
    public string Source { get; set; } = "PLL";
    public string PllSource { get; set; } = "HSE";
    public double HseMHz { get; set; } = 8;
    public int AdcPrescaler { get; set; } = 4;
    public int PllM { get; set; } = 8;
    public int PllN { get; set; } = 336;
    public int PllP { get; set; } = 2;
    public int PllQ { get; set; } = 7;
    public int AhbDiv { get; set; } = 1;
    public int Apb1Div { get; set; } = 4;
    public int Apb2Div { get; set; } = 2;
    public string RtcSource { get; set; } = "None";
    public int RtcHseDivider { get; set; } = 2;
}

public sealed record Stm32ClockResult(
    bool Valid, IReadOnlyList<string> Errors, double HsiHz, double HseHz, double PllInputHz, double VcoHz,
    double PllOutputHz, double PllQHz, double SysClkHz, double HclkHz, double Apb1Hz, double Apb2Hz,
    double Apb1TimerHz, double Apb2TimerHz, int FlashWaitStates, bool PllUsed, string SourceLabel)
{
    public int AdcPrescaler { get; init; }
    public string Rate(double hz) => hz<=0?"—":ClockTreeCatalog.FormatFrequency(hz);
    public double TimerHzFor(string instance)
    {
        var timer = int.TryParse(instance.AsSpan(3), out int n) ? n : 0;
        return timer is 1 or 8 or 9 or 10 or 11 ? Apb2TimerHz : Apb1TimerHz;
    }
}

public static class Stm32ProjectStore
{
    public static Stm32ProjectConfig Load(string file)
    {
        Stm32ProjectFileFormat.Require(file,Stm32ProjectFormat.Legacy);
        var project = JsonSerializer.Deserialize<Stm32ProjectConfig>(File.ReadAllText(file), ProjectStore.Json)
            ?? throw new InvalidDataException("STM32 工程文件内容为空。");
        if (project.FormatVersion != 1) throw new InvalidDataException("STM32 工程文件格式版本不受支持。");
        _ = Stm32Catalog.Get(project.Target);
        project.Clock ??= new();
        project.Pins ??= [];
        project.Peripherals ??= [];
        return project;
    }

    public static void Save(Stm32ProjectConfig project, string file)
    {
        if(project.FormatVersion!=1)throw new InvalidDataException("Unsupported STM32 project version.");
        _=Stm32Catalog.Get(project.Target);
        if(File.Exists(file)) _=Load(file);
        ProjectStore.WriteAtomically(file,JsonSerializer.Serialize(project,ProjectStore.Json));
    }

    public static Stm32ProjectConfig Clone(Stm32ProjectConfig project)=>JsonSerializer.Deserialize<Stm32ProjectConfig>(JsonSerializer.Serialize(project,ProjectStore.Json),ProjectStore.Json)!;
}
