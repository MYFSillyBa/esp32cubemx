namespace ESP32CubeMX.Core;

public sealed record PinDefinition(int Number, string Name, bool CanInput, bool CanOutput,
    bool HasPull, bool Reserved, string Note, IReadOnlyList<string> Functions);

public sealed record ChipDefinition(string Target, string Name, string Description, IReadOnlyList<PinDefinition> Pins,
    IReadOnlyList<string> Peripherals, int[] CpuFrequenciesMHz, int CoreCount, bool Wifi, bool Bluetooth,
    string Documentation);

public static class ChipCatalog
{
    // ESP-IDF 5.5.4 soc_caps.h, adc_channel.h, Kconfig.cpu; GPIO restrictions from the respective programming guides.
    public static IReadOnlyList<ChipDefinition> All { get; } =
    [
        Build("esp32", "ESP32", "Xtensa · Wi-Fi / BT Classic / BLE", 40, [20,24,28,29,30,31], [34,35,36,37,38,39],
            [6,7,8,9,10,11,16,17], [0,2,5,12,15], [], [36,37,38,39,32,33,34,35], [4,0,2,15,13,12,14,27,25,26], 3,2,2,8,[80,160,240],2,true,true),
        Build("esp32s2", "ESP32-S2", "Xtensa · Wi-Fi / USB OTG",47,[22,23,24,25],[46],Span(26,32),[0,45,46],[19,20],Span(1,10),Span(11,20),2,2,2,8,[80,160,240],1,true,false),
        Build("esp32s3", "ESP32-S3", "Xtensa 双核 · Wi-Fi / BLE / USB",49,[22,23,24,25],[],Span(26,32),[0,3,45,46],[19,20],Span(1,10),Span(11,20),3,2,2,8,[80,160,240],2,true,true),
        Build("esp32c2", "ESP32-C2", "RISC-V · Wi-Fi / BLE",21,[],[],Span(11,17),[8,9],[],Span(0,4),[],2,1,1,6,[40,80,120],1,true,true),
        Build("esp32c3", "ESP32-C3", "RISC-V · Wi-Fi / BLE / USB-JTAG",22,[],[],Span(12,17),[2,8,9],[18,19],Span(0,4),[5],2,1,1,6,[80,160],1,true,true),
        Build("esp32c5", "ESP32-C5", "RISC-V · 双频 Wi-Fi 6 / BLE",29,[],[],Span(16,22),[2,7,25,27,28],[13,14],Span(1,6),[],2,1,1,6,[80,160,240],1,true,true),
        Build("esp32c6", "ESP32-C6", "RISC-V · Wi-Fi 6 / BLE / 802.15.4",31,[],[],Span(24,30),[4,5,8,9,15],[12,13],Span(0,6),[],2,1,1,6,[80,120,160],1,true,true),
        Build("esp32c61", "ESP32-C61", "RISC-V · Wi-Fi 6 / BLE",30,[],[],[14,15,16,17,19,20,21],[7,8,9],[12,13],[1,3,4,5],[],3,1,1,6,[80,160],1,true,true),
        Build("esp32h2", "ESP32-H2", "RISC-V · BLE / 802.15.4",28,[],[],Span(15,21),[2,3,8,9,25],[26,27],Span(1,5),[],2,2,1,6,[48,64,96],1,false,true),
        Build("esp32p4", "ESP32-P4", "RISC-V 双核 · 高性能多媒体",55,[],[],[],Span(34,38),[],Span(16,23),Span(49,54),5,2,2,8,[400],2,false,false)
    ];

    public static ChipDefinition Get(string target) => All.FirstOrDefault(chip => chip.Target == target)
        ?? throw new ArgumentException($"暂不支持芯片 {target}。");

    private static int[] Span(int first, int last) => Enumerable.Range(first, last - first + 1).ToArray();

    private static ChipDefinition Build(string target, string name, string description, int count, int[] unavailable,
        int[] inputOnly, int[] reserved, int[] straps, int[] usb, int[] adc1, int[] adc2,
        int uart, int i2c, int spi, int pwm, int[] clocks, int cores, bool wifi, bool bluetooth)
    {
        var peripherals = new List<string> { "GPIO", "GPTimer", "LEDC", "ADC", "FreeRTOS" };
        for (int i = 0; i < uart; i++) peripherals.Add($"UART{i}");
        for (int i = 0; i < i2c; i++) peripherals.Add($"I2C{i}");
        for (int i = 2; i < spi + 2; i++) peripherals.Add($"SPI{i}");
        var pins = new List<PinDefinition>();
        for (int i = 0; i < count; i++)
        {
            if (unavailable.Contains(i)) continue;
            bool output = !inputOnly.Contains(i);
            bool pull = target != "esp32" || i < 34;
            var functions = new List<string> { "GPIO_Input", "GPIO_Interrupt" };
            if (output) functions.AddRange(["GPIO_Output", "GPIO_OpenDrain", "GPIO_InputOutput"]);
            for (int port = 0; port < uart; port++)
            {
                if (output) functions.AddRange([$"UART{port}_TX", $"UART{port}_RTS"]);
                functions.AddRange([$"UART{port}_RX", $"UART{port}_CTS"]);
            }
            if (output) for (int port = 0; port < i2c; port++) functions.AddRange([$"I2C{port}_SDA", $"I2C{port}_SCL"]);
            for (int port = 2; port < spi + 2; port++)
            {
                if (output) functions.AddRange([$"SPI{port}_MOSI", $"SPI{port}_SCLK", $"SPI{port}_CS"]);
                functions.Add($"SPI{port}_MISO");
            }
            if (output) for (int ch = 0; ch < pwm; ch++) functions.Add($"LEDC{ch}_PWM");
            if (Array.IndexOf(adc1, i) is int a1 && a1 >= 0) functions.Add($"ADC1_CH{a1}");
            if (Array.IndexOf(adc2, i) is int a2 && a2 >= 0) functions.Add($"ADC2_CH{a2}");
            string note = string.Join(" · ", new[] { reserved.Contains(i) ? "Flash/PSRAM 保留" : "", straps.Contains(i) ? "启动采样引脚" : "", usb.Contains(i) ? "USB 接口复用" : "", !output ? "仅输入" : "", !pull ? "无内部上下拉" : "" }.Where(s => s.Length > 0));
            pins.Add(new(i, $"GPIO{i}", true, output, pull, reserved.Contains(i), note, reserved.Contains(i) ? [] : functions));
        }
        return new(target, name, description, pins, peripherals, clocks, cores, wifi, bluetooth,
            $"https://docs.espressif.com/projects/esp-idf/en/release-v5.5/{target}/api-reference/peripherals/gpio.html");
    }
}
