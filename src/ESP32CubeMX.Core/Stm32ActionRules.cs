using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public sealed record Stm32OfficialRun(
    bool Succeeded,
    string Ioc,
    string Log,
    IReadOnlyList<string> Errors,
    string GeneratedDirectory = "",
    IReadOnlyList<string>? QueryLines = null);

public sealed record Stm32PeripheralModeRequest(string Instance,string Mode);

/// <summary>Pure identifier, grouping and historical log parsing helpers. The formatted
/// action descriptions are used only for import diagnostics and display, never executed.
/// No vendor runtime, process, script file, lease or external service is involved.</summary>
public static class Stm32ActionRules
{
    private static readonly Regex SafeTokenRegex = new(@"^[A-Za-z0-9_.\-]{1,128}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SafeIdentifierRegex = new(@"^[A-Za-z0-9_.\-+/()]{1,128}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SafeValueRegex = new(@"^[A-Za-z0-9_.\-+/():, ]{1,256}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SafeModeNameRegex=new(@"^[A-Za-z0-9_.\-+/():,\[\] ]{1,256}$",RegexOptions.Compiled|RegexOptions.CultureInvariant);
    public static bool CanAddressModeName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name==name.Trim() && SafeModeNameRegex.IsMatch(name);
    private static string RenderModeName(string name)
    {
        if(!CanAddressModeName(name))throw new InvalidOperationException($"Invalid mode name '{name}'.");
        return SafeIdentifierRegex.IsMatch(name)?name:Quote(name);
    }

    private static string Quote(string value) => "\"" + (value ?? "").Replace("\"", "\\\"") + "\"";
    public static string RenderAction(Stm32OfficialAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        static string T(string value) => (value ?? "").Trim();

        return action.Kind switch
        {
            Stm32OfficialActionKind.Mode => $"set mode {RequireIdentifier(T(action.Target), "mode target")} {RenderModeName(T(action.Name))}",
            Stm32OfficialActionKind.ModeReset => $"reset mode {RequireIdentifier(T(action.Target), "mode target")} {RenderModeName(T(action.Name))}",
            Stm32OfficialActionKind.Pin => string.IsNullOrWhiteSpace(action.Name)
                ? "reset pin " + RequireIdentifier(T(action.Target), "pin")
                : $"set pin {RequireIdentifier(T(action.Target), "pin")} {RequireIdentifier(T(action.Name), "pin signal")}",
            Stm32OfficialActionKind.GpioParameter when T(action.Name) == "GPIO_Label" && T(action.Value).Length == 0
                => $"set gpio parameters {RequireIdentifier(T(action.Target), "gpio target")} GPIO_Label \"\"",
            Stm32OfficialActionKind.GpioParameter => $"set gpio parameters {RequireIdentifier(T(action.Target), "gpio target")} {RequireIdentifier(T(action.Name), "gpio parameter")} {RequireValue(T(action.Value), "gpio value")}",
            Stm32OfficialActionKind.IpParameter => $"set ip parameters {RequireIdentifier(T(action.Target), "ip target")} {RequireIdentifier(T(action.Name), "ip parameter")} {RequireValue(T(action.Value), "ip value")}",
            Stm32OfficialActionKind.Clock => $"clock set {RequireIdentifier(T(action.Target), "clock target")} {RequireValue(T(action.Value), "clock value")}",
            Stm32OfficialActionKind.ClockResolve => "clock resolution",
            Stm32OfficialActionKind.DmaAdd => $"dma add {RequireIdentifier(T(action.Target), "dma target")}",
            Stm32OfficialActionKind.DmaDelete => $"dma delete {RequireIdentifier(T(action.Target), "dma target")}",
            Stm32OfficialActionKind.DmaFlow => $"dma set_flow {RequireIdentifier(T(action.Target), "dma target")} {RequireIdentifier(T(action.Name), "dma flow")}",
            Stm32OfficialActionKind.DmaParameter => string.IsNullOrWhiteSpace(action.Extra)
                ? $"dma set_param {RequireIdentifier(T(action.Target), "dma target")} {RequireIdentifier(T(action.Name), "dma parameter")} {RequireValue(T(action.Value), "dma value")}"
                : $"dma set_param {RequireIdentifier(T(action.Target), "dma target")} {RequireIdentifier(T(action.Name), "dma parameter")} {RequireValue(T(action.Value), "dma value")} {RequireIdentifier(T(action.Extra), "dma flow")}",
            Stm32OfficialActionKind.NvicEnable => $"NVIC enable {RequireIdentifier(T(action.Target), "nvic target")}",
            Stm32OfficialActionKind.NvicDisable => $"NVIC disable {RequireIdentifier(T(action.Target), "nvic target")}",
            Stm32OfficialActionKind.NvicPriorityGroup => $"NVIC set_prioritygroup {RequireIdentifier(T(action.Target), "nvic group")}",
            Stm32OfficialActionKind.NvicPriority => $"NVIC set_priority {RequireIdentifier(T(action.Target), "nvic target")} {RequireValue(T(action.Value), "nvic priority")}",
            Stm32OfficialActionKind.NvicSubpriority => $"NVIC set_subpriority {RequireIdentifier(T(action.Target), "nvic target")} {RequireValue(T(action.Value), "nvic subpriority")}",
            Stm32OfficialActionKind.NvicHandler => $"NVIC set_irqhandlergenerated {RequireIdentifier(T(action.Target), "nvic target")} {RequireValue(T(action.Value), "nvic handler")}",
            Stm32OfficialActionKind.NvicFreeRtos => $"NVIC set_usesfreertosfunctions {RequireIdentifier(T(action.Target), "nvic target")} {RequireValue(T(action.Value), "nvic freertos")}",
            Stm32OfficialActionKind.Driver => $"setDriver {RequireIdentifier(T(action.Target), "driver target")} {RequireIdentifier(T(action.Name), "driver name")}",
            Stm32OfficialActionKind.Context => $"set context {RequireIdentifier(T(action.Target), "context target")} {RequireIdentifier(T(action.Name), "context name")}",
            Stm32OfficialActionKind.ContextProject => $"set contextProject {RequireIdentifier(T(action.Target), "context project target")} {RequireIdentifier(T(action.Name), "context project name")}",
            Stm32OfficialActionKind.PackEnable => RenderPackEnable(action),
            Stm32OfficialActionKind.PackValidate => "pack validate",
            Stm32OfficialActionKind.UserConstant => $"set userconst {RequireIdentifier(T(action.Target), "userconst target")} {RequireValue(T(action.Value), "userconst value")}",
            Stm32OfficialActionKind.ClearPinout => "clearpinout",
            _ => throw new InvalidOperationException($"Unsupported action kind '{action.Kind}'.")
        };
    }

    private static string RenderPackEnable(Stm32OfficialAction action)
    {
        var parts = (action.Extra ?? "").Split('|');
        if (parts.Length is < 2 or > 3)
            throw new InvalidOperationException("PackEnable requires Extra as 'class|group[|variant]'.");
        var packClass = parts[0].Trim();
        var group = parts[1].Trim();
        var variant = parts.Length == 3 ? parts[2].Trim() : "";
        if (!SafeTokenRegex.IsMatch(packClass) || !SafeTokenRegex.IsMatch(group))
            throw new InvalidOperationException("PackEnable class/group must be simple identifiers.");
        if (variant.Length > 0 && !SafeTokenRegex.IsMatch(variant))
            throw new InvalidOperationException("PackEnable variant must be a simple identifier.");
        var command = $"pack enable {RequireIdentifier(action.Target.Trim(), "pack vendor")} {RequireIdentifier(action.Name.Trim(), "pack name")} {RequireValue(action.Value.Trim(), "pack version")} {packClass} {group}";
        return variant.Length > 0 ? command + " " + variant : command;
    }

    public static bool CanAddressPinToken(string value) => !string.IsNullOrWhiteSpace(value) && SafeIdentifierRegex.IsMatch(value);

    private static string RequireIdentifier(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || !SafeIdentifierRegex.IsMatch(value))
            throw new InvalidOperationException($"Invalid {label} '{value}'.");
        return value;
    }

    private static string RequireValue(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || !SafeValueRegex.IsMatch(value))
            throw new InvalidOperationException($"Invalid {label} '{value}'.");
        return value;
    }

    public static bool CanBatchMode(Stm32OfficialIp ip)
    {
        static bool Specialized(string name)
        {
            if(name.StartsWith("DMA2D",StringComparison.OrdinalIgnoreCase))return false;
            // Match System Core category and exclude middleware whose official enable may involve
            // package/license/resource dependencies rather than an ordinary on-chip peripheral.
            return new[]{"GPIO","SYS","RCC","PWR","NVIC","DMA","BDMA","MDMA","GPDMA","LPDMA","CORTEX","EXTI",
                "DBG","DEBUG","MEMORYMAP","CACHE","ICACHE","DCACHE","GTZC","SAU","MPU","FLASH","HSEM","BSEC",
                "FREERTOS","THREADX","AZURE","USB_DEVICE","USB_HOST","USBX","FATFS","FILEX",
                "LWIP","NETX","TOUCHGFX","MBEDTLS","OPENAMP","PDM2PCM","X-CUBE"}.Any(prefix=>name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase));
        }
        return CanAddressPinToken(ip.Instance)&&!Specialized(ip.Name)&&!Specialized(ip.Instance);
    }
    private static bool TryBeforeAfterModeResponse(IReadOnlyList<string>? lines,string instance,IReadOnlyList<string> offered,
        out IReadOnlyList<string> before,out IReadOnlyList<string> after)
    {
        before=[];after=[];
        if(lines is null)return false;
        string command="get mode active "+instance;
        var indices=lines.Select((line,index)=>(line,index)).Where(x=>x.line.Trim().Equals(command,StringComparison.OrdinalIgnoreCase))
            .Select(x=>x.index).ToArray();
        if(indices.Length!=2)return false;
        return TryActiveModeResponse(lines.Skip(indices[0]).Take(indices[1]-indices[0]).ToArray(),instance,offered,out before)&&
               TryActiveModeResponse(lines.Skip(indices[1]).ToArray(),instance,offered,out after);
    }

    // Mode response is parsed separately from general CLI status/log messages; an empty list is
    // only accepted if CubeMX actually produced an active-mode response for the requested instance.
    private static bool TryActiveModeResponse(IReadOnlyList<string>? lines,string instance,IReadOnlyList<string> offered,out IReadOnlyList<string> modes)
    {
        modes=[];
        if(lines is null)return false;
        string command="get mode active "+instance;
        var read=new List<string>();
        bool started=false;
        foreach(var raw in lines)
        {
            var line=raw.Trim();
            if(!started)
            {
                if(string.Equals(line,command,StringComparison.OrdinalIgnoreCase))started=true;
                continue;
            }
            if(string.Equals(line,"OK",StringComparison.OrdinalIgnoreCase))
            { modes=read.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();return true; }
            if(line.StartsWith("KO",StringComparison.OrdinalIgnoreCase) ||
               line.StartsWith("get ",StringComparison.OrdinalIgnoreCase) ||
               line.StartsWith("config ",StringComparison.OrdinalIgnoreCase) || line.StartsWith("set ",StringComparison.OrdinalIgnoreCase) ||
               line.StartsWith("reset ",StringComparison.OrdinalIgnoreCase) || line.Equals("exit",StringComparison.OrdinalIgnoreCase))return false;
            if(!line.StartsWith("Mode: active",StringComparison.OrdinalIgnoreCase))continue;
            var parts=line.Split('|',StringSplitOptions.TrimEntries);
            if(parts.Length<4 || !parts[0].Equals("Mode: active",StringComparison.OrdinalIgnoreCase) ||
               !parts[1].Equals(instance,StringComparison.OrdinalIgnoreCase) ||
               !CanAddressModeName(parts[2]))return false;
            // An unlisted (context-dependent) active mode may be shown, but the reset path
            // will explicitly reject it rather than guessing how to disable it.
            read.Add(parts[2]);
        }
        return false;
    }
}
