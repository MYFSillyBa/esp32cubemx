using System.Reflection;
using System.Text.Json;

namespace ESP32CubeMX.Core;

public sealed class Stm32SignalInfo
{
    public string Name { get; init; } = "";
    public int Af { get; init; }
    public bool IsAnalog => Name.StartsWith("ADC1_",StringComparison.Ordinal);
}

public sealed class Stm32PinInfo
{
    public int Number { get; init; }
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";
    public string Port { get; init; } = "";
    public int Bit { get; init; }
    public Stm32SignalInfo[] Signals { get; init; } = [];
    public bool IsIo => Type == "I/O";
    public string GpioName => Port.Length == 1 ? "P" + Port + Bit : Name;
}

public sealed class Stm32Mcu
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string ReferenceName { get; init; } = "";
    public string Family { get; init; } = "";
    public string Line { get; init; } = "";
    public string Package { get; init; } = "";
    public string Core { get; init; } = "";
    public int FlashKb { get; init; }
    public int RamKb { get; init; }
    public int CcmRamKb { get; init; }
    public int MaxCpuMHz { get; init; }
    public string Source { get; init; } = "";
    public string SourceSha256 { get; init; } = "";
    public Stm32PinInfo[] Pins { get; init; } = [];

    public Stm32PinInfo? FindPin(string name)=>Pins.FirstOrDefault(p=>string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase)||string.Equals(p.GpioName,name,StringComparison.OrdinalIgnoreCase));
}

public sealed record Stm32PinFunction(string Name,bool IsAnalog,int Af);

public static class Stm32Catalog
{
    public const string DefaultTarget="stm32f407vg";
    public static IReadOnlyDictionary<string,Stm32Mcu> Mcus { get; } = Read();
    public static Stm32Mcu Get(string target)=>Mcus.TryGetValue(target,out var mcu)?mcu:throw new ArgumentException($"未知 STM32 芯片 {target}。");
    public static Stm32Mcu Default=>Get(DefaultTarget);

    /// <summary>Functions which this workspace can configure and generate code for on a given pin.</summary>
    public static IReadOnlyList<Stm32PinFunction> Functions(Stm32Mcu mcu,Stm32PinInfo pin)
    {
        if(!pin.IsIo)return [];
        var list=new List<Stm32PinFunction>{new("GPIO_Input",false,0),new("GPIO_Output",false,0),new("GPIO_OpenDrain",false,0),new("GPIO_Interrupt",false,0)};
        foreach(var signal in pin.Signals)
        {
            // A few pads have the same signal twice through different aliases; keep one entry per function name.
            if(list.Any(f=>f.Name==signal.Name))continue;
            bool analog=signal.Name.StartsWith("ADC1_",StringComparison.Ordinal);
            list.Add(new(signal.Name,analog,signal.Af));
        }
        return list;
    }
    public static bool IsAllowed(Stm32Mcu mcu,Stm32PinInfo pin,string function)=>Functions(mcu,pin).Any(f=>f.Name==function);
    public static int AlternateFunction(Stm32Mcu mcu,Stm32PinInfo pin,string function)=>pin.Signals.FirstOrDefault(s=>s.Name==function)?.Af??0;

    private static IReadOnlyDictionary<string,Stm32Mcu> Read()
    {
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("ESP32CubeMX.Core.Database.stm32f407vg.json")
            ?? throw new InvalidDataException("找不到 STM32 芯片数据库 stm32f407vg.json。");
        var mcu=JsonSerializer.Deserialize<Stm32Mcu>(stream,ProjectStore.Json)
            ?? throw new InvalidDataException("STM32 芯片数据库为空。");
        return new Dictionary<string,Stm32Mcu>(StringComparer.OrdinalIgnoreCase){[mcu.Id]=mcu};
    }
}
