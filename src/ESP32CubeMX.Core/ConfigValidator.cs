using System.Globalization;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public static class ConfigValidator
{
    public static IReadOnlyList<Diagnostic> Validate(ProjectConfig project)
    {
        var result = new List<Diagnostic>();
        void Error(string message) => result.Add(new("错误", message));
        void Warn(string message) => result.Add(new("警告", message));
        var chip = ChipCatalog.Get(project.Target);
        if (!Regex.IsMatch(project.Name, @"^[A-Za-z][A-Za-z0-9_\-]{0,63}$")) Error("工程名应以英文字母开头，只含字母、数字、_ 或 -。");
        if (!ProjectFrameworks.IsKnown(project.Framework)) Error("开发框架必须是 ESP-IDF 或 PlatformIO。");
        else if (project.Framework == ProjectFrameworks.PlatformIO && !ProjectFrameworks.SupportsPlatformIO(project.Target))
            Error("PlatformIO 官方平台暂未提供当前芯片的开发板定义，请改用 ESP-IDF。");
        else if (!IdfVersionSupport.TryResolve(project, out _, out string versionError)) Error(versionError);
        if (!chip.CpuFrequenciesMHz.Contains(project.CpuFrequencyMHz)) Error("CPU 频率不受该目标支持。");
        if (project.FlashSizeMb is not (2 or 4 or 8 or 16 or 32)) Error("Flash 容量必须为 2、4、8、16 或 32 MB。");
        if (project.EnableWifi && !chip.Wifi) Error("当前芯片没有原生 Wi-Fi。");
        if (project.EnableBluetooth && !chip.Bluetooth) Error("当前芯片没有原生蓝牙。");
        if (project.Peripherals.Select(p => p.Instance).Distinct().Count() != project.Peripherals.Count) Error("外设实例配置重复。");
        foreach (var group in project.Pins.GroupBy(pin => pin.Pin).Where(group => group.Count() > 1)) Error($"GPIO{group.Key} 被重复分配。");
        foreach (var group in project.Pins.Where(pin => !pin.Function.StartsWith("GPIO_")).GroupBy(pin => pin.Function).Where(group => group.Count() > 1)) Error($"信号 {group.Key} 被重复分配。");
        foreach (var pin in project.Pins)
        {
            if (!PackageCatalog.IsExposed(project, pin.Pin)) { Error($"GPIO{pin.Pin} 在当前封装或模组中未引出。"); continue; }
            var definition = chip.Pins.FirstOrDefault(p => p.Number == pin.Pin);
            if (definition is null) { Error($"GPIO{pin.Pin} 在当前芯片上不存在。"); continue; }
            if (definition.Reserved || IsMemoryReserved(project, pin.Pin)) { Error($"GPIO{pin.Pin} 被 Flash/PSRAM 保留。"); continue; }
            if (!definition.Functions.Contains(pin.Function)) Error($"GPIO{pin.Pin} 不支持 {pin.Function}。");
            if (pin.PullUp && pin.PullDown) Error($"GPIO{pin.Pin} 不能同时启用上下拉。");
            if (!definition.HasPull && (pin.PullUp || pin.PullDown)) Error($"GPIO{pin.Pin} 没有内部上下拉。");
            if (pin.Function.StartsWith("ADC") && (pin.PullUp || pin.PullDown)) Error($"GPIO{pin.Pin} 的模拟采样不应启用内部上下拉。");
            if (definition.Note.Contains("启动")) Warn($"GPIO{pin.Pin} 是启动采样引脚，请检查外部上电电平。");
            if (definition.Note.Contains("USB")) Warn($"GPIO{pin.Pin} 复用会影响 USB 功能。");
            if (pin.Function.StartsWith("UART0_")) Warn("UART0 可能与默认日志串口共用，请核对控制台设置。");
            if (project.EnableWifi && pin.Function.StartsWith("ADC2_") && project.Target == "esp32") Warn("ESP32 ADC2 与 Wi-Fi 共用，采样可能被无线通信影响。");
            if (project.Target == "esp32c3" && pin.Function.StartsWith("ADC2_")) Error("ESP32-C3 ADC2 存在硬件限制，首版仅生成 ADC1。");
        }

        foreach (var peripheral in EffectivePeripherals(project))
        {
            if (!Regex.IsMatch(peripheral.Instance, "^" + Regex.Escape(peripheral.Kind) + @"\d+$"))
            {
                Error($"外设实例名 {peripheral.Instance} 与类型 {peripheral.Kind} 不匹配。");
                continue;
            }
            var signals = project.Pins.Where(p => p.Function.StartsWith(peripheral.Instance + "_")).Select(p => p.Function[(peripheral.Instance.Length + 1)..]).ToHashSet();
            bool Has(string name) => signals.Contains(name);
            switch (peripheral.Kind)
            {
                case "UART":
                    if (!chip.Peripherals.Contains(peripheral.Instance)) Error($"不支持 {peripheral.Instance}。");
                    if (!Has("RX") && !Has("TX")) Error($"{peripheral.Instance} 至少需要 TX 或 RX。");
                    CheckNumber(peripheral, "BaudRate", 115200, 300, 5000000, Error);
                    CheckNumber(peripheral, "DataBits", 8, 5, 8, Error);
                    CheckNumber(peripheral, "Parity", 0, 0, 2, Error);
                    CheckNumber(peripheral, "StopBits", 1, 1, 2, Error);
                    break;
                case "I2C":
                    if (!chip.Peripherals.Contains(peripheral.Instance) || !Has("SDA") || !Has("SCL")) Error($"{peripheral.Instance} 需要 SDA 和 SCL。");
                    CheckNumber(peripheral, "SpeedHz", 100000, 10000, 400000, Error);
                    CheckNumber(peripheral, "DeviceAddress", 80, 8, 119, Error);
                    break;
                case "SPI":
                    if (!chip.Peripherals.Contains(peripheral.Instance) || !Has("SCLK") || (!Has("MOSI") && !Has("MISO"))) Error($"{peripheral.Instance} 需要 SCLK 及 MOSI 或 MISO。");
                    CheckNumber(peripheral, "ClockHz", 1000000, 1000, 40000000, Error);
                    CheckNumber(peripheral, "Mode", 0, 0, 3, Error);
                    break;
                case "ADC":
                    if (!Regex.IsMatch(peripheral.Instance, @"^ADC[12]$") || !signals.Any(s => Regex.IsMatch(s, @"^CH\d+$"))) Error($"{peripheral.Instance} 需要 ADC 通道。");
                    break;
                case "LEDC":
                    if (!Has("PWM")) Error($"{peripheral.Instance} 需要 PWM 输出引脚。");
                    CheckNumber(peripheral, "FrequencyHz", 1000, 1, 20000000, Error);
                    CheckNumber(peripheral, "ResolutionBits", 10, 1, 14, Error);
                    CheckNumber(peripheral, "DutyPercent", 50, 0, 100, Error);
                    if (Number(peripheral, "FrequencyHz", 1000) * Math.Pow(2, Number(peripheral, "ResolutionBits", 10)) > 40000000) Error($"{peripheral.Instance} 的频率与分辨率组合过高。");
                    break;
                case "GPTimer":
                    if (!Regex.IsMatch(peripheral.Instance, @"^GPTimer[01]$")) Error("首版支持 GPTimer0 和 GPTimer1。");
                    CheckNumber(peripheral, "ResolutionHz", 1000000, 1000, 40000000, Error);
                    CheckNumber(peripheral, "PeriodUs", 1000000, 100, 1000000000, Error);
                    break;
                default: Error($"未知外设类型 {peripheral.Kind}。"); break;
            }
        }
        foreach (var pair in EffectivePeripherals(project).Where(p => p.Kind == "LEDC" && p.Instance.StartsWith("LEDC") && int.TryParse(p.Instance[4..], out _)).GroupBy(p => int.Parse(p.Instance[4..]) / 2))
            if (pair.Select(p => (Number(p,"FrequencyHz",1000), Number(p,"ResolutionBits",10))).Distinct().Count() > 1) Error($"LEDC 定时器 {pair.Key} 的两个通道必须有相同频率及分辨率。");
        foreach (var task in project.Tasks)
        {
            if (!Regex.IsMatch(task.Name, @"^[A-Za-z_][A-Za-z0-9_]{0,30}$") || task.Priority is < 0 or > 24 || task.StackSize < 1024 || task.Core < -1 || task.Core >= chip.CoreCount) Error($"FreeRTOS 任务参数无效: {task.Name}。");
        }
        if (project.Tasks.Select(t => t.Name).Distinct().Count() != project.Tasks.Count) Error("FreeRTOS 任务名称重复。");
        foreach (var item in project.Kconfig)
        {
            if (!Regex.IsMatch(item.Key, @"^CONFIG_[A-Z0-9_]+$") || !Regex.IsMatch(item.Value, "^(y|n|-?[0-9]+|0x[0-9a-fA-F]+|\"[^\"\\\\\r\n]*\")$")) Error($"Kconfig 参数 {item.Key} 格式无效。");
            if (item.Key.StartsWith("CONFIG_ESP_DEFAULT_CPU_FREQ_MHZ") || item.Key.StartsWith("CONFIG_ESPTOOLPY_FLASHSIZE") || item.Key.StartsWith("CONFIG_PARTITION_TABLE_"))
                Error($"Kconfig 参数 {item.Key} 应使用专用配置页面设置。");
        }
        ValidatePartitions(project, Error);
        return result;
    }

    public static int? SuggestPin(ProjectConfig project, string function) => ChipCatalog.Get(project.Target).Pins
        .Where(p => !p.Reserved && PackageCatalog.IsExposed(project,p.Number) && !IsMemoryReserved(project, p.Number) && p.Functions.Contains(function) && project.Pins.All(a => a.Pin != p.Number))
        .OrderBy(p => p.Note.Contains("启动") || p.Note.Contains("USB"))
        .ThenBy(p => p.Number).Select(p => (int?)p.Number).FirstOrDefault();

    public static bool IsMemoryReserved(ProjectConfig project, int pin) => project.Target == "esp32s3" && project.OctalMemory && pin is >= 33 and <= 37;

    public static IReadOnlyList<PeripheralConfig> EffectivePeripherals(ProjectConfig project)
    {
        var result = project.Peripherals.GroupBy(p => p.Instance).Select(g => g.First()).ToDictionary(p => p.Instance);
        foreach (var assignment in project.Pins.Where(p => !p.Function.StartsWith("GPIO_") && p.Function.Contains('_')))
        {
            var instance = assignment.Function.Split('_')[0];
            var kind = Regex.Replace(instance, @"\d+$", "");
            if (!result.ContainsKey(instance)) result.Add(instance, new() { Kind = kind, Instance = instance });
        }
        return result.Values.OrderBy(p => p.Instance).ToArray();
    }

    public static int Number(PeripheralConfig config, string key, int fallback) => config.Parameters.TryGetValue(key, out string? value) && int.TryParse(value, out int parsed) ? parsed : fallback;

    private static void CheckNumber(PeripheralConfig config, string key, int fallback, int min, int max, Action<string> error)
    {
        if (config.Parameters.TryGetValue(key, out string? value) && !int.TryParse(value, out _)) error($"{config.Instance} {key} 需要整数。");
        int number = Number(config,key,fallback);
        if (number < min || number > max) error($"{config.Instance} {key} 必须在 {min} 至 {max} 范围内。");
    }

    public static long ParseSize(string text)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return long.Parse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        long multiplier = text.EndsWith('K') || text.EndsWith('k') ? 1024 : text.EndsWith('M') || text.EndsWith('m') ? 1024 * 1024 : 1;
        return checked(long.Parse(multiplier == 1 ? text : text[..^1], CultureInfo.InvariantCulture) * multiplier);
    }

    public static IReadOnlyList<(PartitionConfig Partition, long Start, long Size)> LayoutPartitions(ProjectConfig project)
    {
        long next = 0x9000;
        var result = new List<(PartitionConfig,long,long)>();
        foreach (var partition in project.Partitions)
        {
            long alignment = partition.Type == "app" ? 0x10000 : 0x1000;
            long offset = string.IsNullOrWhiteSpace(partition.Offset) ? (next + alignment - 1) / alignment * alignment : ParseSize(partition.Offset);
            long size = ParseSize(partition.Size);
            result.Add((partition, offset, size));
            next = checked(offset + size);
        }
        return result;
    }

    private static void ValidatePartitions(ProjectConfig project, Action<string> error)
    {
        if (project.Partitions.Count == 0) return;
        if (project.Partitions.Select(p => p.Name).Distinct().Count() != project.Partitions.Count) error("Flash 分区名字重复。");
        if (!project.Partitions.Any(p => p.Type == "app")) error("Flash 分区表至少包含一个应用程序分区。");
        try
        {
            long next = 0x9000;
            foreach (var (partition, start, size) in LayoutPartitions(project))
            {
                if (!Regex.IsMatch(partition.Name, @"^[A-Za-z0-9_\-]{1,15}$") || partition.Type is not ("app" or "data") || !Regex.IsMatch(partition.Subtype, @"^[A-Za-z0-9_]+$") || !Regex.IsMatch(partition.Flags, @"^[A-Za-z_:]*$")) error($"分区 {partition.Name} 字段无效。");
                int alignment = partition.Type == "app" ? 0x10000 : 0x1000;
                if (start < next || size <= 0 || start % alignment != 0 || size % 0x1000 != 0 || checked(start + size) > project.FlashSizeMb * 1048576L) error($"分区 {partition.Name} 的地址、对齐或大小不合法。");
                next = checked(start + size);
            }
            if ((project.EnableWifi || project.EnableBluetooth) && !project.Partitions.Any(p => p.Name == "nvs" && p.Type == "data" && p.Subtype == "nvs")) error("启用无线通信需要名为 nvs 的 NVS 分区。");
        }
        catch (Exception ex) when (ex is FormatException or OverflowException) { error("Flash 分区地址或容量格式无效。"); }
    }
}
