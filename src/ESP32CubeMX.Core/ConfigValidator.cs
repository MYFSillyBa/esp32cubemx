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
        if(!string.IsNullOrWhiteSpace(project.PackageId)&&!PackageCatalog.ForTarget(project.Target).Any(p=>p.Id==project.PackageId))Error("指定封装不属于当前芯片。");
        if(!PackageCatalog.ForProject(project).HasVerifiedPinout) Error("所选芯片尚缺经过核实的物理引脚功能资料。");
        if (!Regex.IsMatch(project.Name, @"^[A-Za-z][A-Za-z0-9_\-]{0,63}$")) Error("工程名应以英文字母开头，只含字母、数字、_ 或 -。");
        if (!ProjectFrameworks.IsKnown(project.Framework)) Error("开发框架必须是 ESP-IDF 或 PlatformIO。");
        else if (project.Framework == ProjectFrameworks.PlatformIO && !ProjectFrameworks.SupportsPlatformIO(project.Target))
            Error("PlatformIO 官方平台暂未提供当前芯片的开发板定义，请改用 ESP-IDF。");
        else if (!IdfVersionSupport.TryResolve(project, out _, out string versionError)) Error(versionError);
        if (!chip.CpuFrequenciesMHz.Contains(project.CpuFrequencyMHz)) Error("CPU 频率不受该目标支持。");
        if (project.FlashSizeMb is not (2 or 4 or 8 or 16 or 32)) Error("Flash 容量必须为 2、4、8、16 或 32 MB。");
        var package=PackageCatalog.ForProject(project);
        if(package.IntegratedFlashMb>0&&project.FlashSizeMb!=package.IntegratedFlashMb)Error($"{package.Name} 内置 {package.IntegratedFlashMb} MB Flash。");
        if (project.EnableWifi && !chip.Wifi) Error("当前芯片没有原生 Wi-Fi。");
        if (project.EnableBluetooth && !chip.Bluetooth) Error("当前芯片没有原生蓝牙。");
        if(project.GpioInterruptPriority is <0 or >3) Error("GPIO 中断优先级应为 0–3。");
        if (project.Peripherals.Select(p => p.Instance).Distinct().Count() != project.Peripherals.Count) Error("外设实例配置重复。");
        if(EffectivePeripherals(project).Count(p=>p.Kind is "IEEE802154" or "Thread" or "Zigbee")>1)Error("IEEE 802.15.4、Thread 和 Zigbee 共用同一无线控制器，请选择其中一种协议栈。");
        if(EffectivePeripherals(project).Count(p=>p.Kind is "USB" or "USBDevice")>1)Error("USB Host 和 USB Device 共用当前配置的 OTG 控制器。");
        if(project.Target=="esp32s3"&&EffectivePeripherals(project).Any(p=>p.Kind=="USBDevice")&&EffectivePeripherals(project).Any(p=>p.Kind=="USBSerialJTAG"))Error("ESP32-S3 USB Device 和 USB Serial/JTAG 共用内部 PHY。");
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
            if(pin.DriveStrength is < -1 or > 3)Error($"GPIO{pin.Pin} 驱动强度无效。");
            if(pin.InterruptMode is not ("Both" or "Rising" or "Falling" or "Low" or "High"))Error($"GPIO{pin.Pin} 中断触发类型无效。");
            if (!definition.HasPull && (pin.PullUp || pin.PullDown)) Error($"GPIO{pin.Pin} 没有内部上下拉。");
            if ((pin.Function.StartsWith("ADC")||pin.Function.StartsWith("DAC")||pin.Function.StartsWith("Touch")) && (pin.PullUp || pin.PullDown)) Error($"GPIO{pin.Pin} 的模拟功能不应启用内部上下拉。");
            if (definition.Note.Contains("启动")) Warn($"GPIO{pin.Pin} 是启动采样引脚，请检查外部上电电平。");
            if (definition.Note.Contains("USB")&&!DedicatedPinFunctions.IsUsb(pin.Function)) Warn($"GPIO{pin.Pin} 复用会影响 USB 功能。");
            if(DedicatedPinFunctions.IsDedicated(pin.Function)&&(pin.PullUp||pin.PullDown))Error($"GPIO{pin.Pin} 的专用硬件功能不支持内部上下拉。");
            if (pin.Function.StartsWith("UART0_")) Warn("UART0 可能与默认日志串口共用，请核对控制台设置。");
            if (project.EnableWifi && pin.Function.StartsWith("ADC2_") && project.Target == "esp32") Warn("ESP32 ADC2 与 Wi-Fi 共用，采样可能被无线通信影响。");
            if (project.Target == "esp32c3" && pin.Function.StartsWith("ADC2_")) Error("ESP32-C3 ADC2 存在硬件限制，首版仅生成 ADC1。");
        }

        bool hasCrystal=project.Pins.Any(p=>DedicatedPinFunctions.IsCrystal(p.Function));
        if(hasCrystal)
        {
            if(!project.Pins.Any(p=>p.Function==DedicatedPinFunctions.CrystalPlus)||!project.Pins.Any(p=>p.Function==DedicatedPinFunctions.CrystalMinus))
                Error("外部 32.768 kHz 晶振需要同时配置正、负两个引脚。");
            if(project.Kconfig.Any(p=>p.Key.StartsWith("CONFIG_RTC_CLK_SRC_")&&p.Key!="CONFIG_RTC_CLK_SRC_EXT_CRYS"&&p.Value=="y"))
                Error("外部 32.768 kHz 晶振与附加 Kconfig 中的 RTC 时钟源冲突。");
        }
        if(project.Pins.Any(p=>DedicatedPinFunctions.IsUsb(p.Function))&&
           (!project.Pins.Any(p=>p.Function==DedicatedPinFunctions.UsbPlus)||!project.Pins.Any(p=>p.Function==DedicatedPinFunctions.UsbMinus)))
            Error("USB 数据线需要同时配置 D+ 和 D- 两个引脚。");

        foreach (var peripheral in EffectivePeripherals(project))
        {
            if (!Regex.IsMatch(peripheral.Instance, "^" + Regex.Escape(peripheral.Kind) + @"\d+$"))
            {
                Error($"外设实例名 {peripheral.Instance} 与类型 {peripheral.Kind} 不匹配。");
                continue;
            }
            if(!PeripheralCatalog.Definitions.TryGetValue(peripheral.Kind,out var schema) || !PeripheralCatalog.IsAvailable(project.Target,peripheral.Kind,peripheral.Instance))
            {
                Error($"当前芯片不支持 {peripheral.Instance}。");
                continue;
            }
            if(IdfVersionSupport.TryResolve(project,out var sdk,out _) && !PeripheralCatalog.CanGenerate(project.Target,peripheral.Kind,sdk)) Error($"{peripheral.Instance} 的当前 SDK 生成适配尚未开放。");
            foreach(var parameter in schema.Parameters) CheckNumber(peripheral,parameter.Key,parameter.Default,parameter.Minimum,parameter.Maximum,Error);
            if(peripheral.ClockSource.Length>0&&!ClockCatalog.Options(project,peripheral.Kind).Contains(peripheral.ClockSource))Error($"{peripheral.Instance} 的时钟源不受当前 SDK 支持。");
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
                    int dmaMode=Number(peripheral,"DmaMode",0);
                    if(dmaMode>0)
                    {
                        if(!PeripheralCatalog.SupportsUartDma(project))Error($"{peripheral.Instance} UART DMA 需要支持 UHCI 的芯片及 ESP-IDF 5.5 或更高版本。");
                        if((dmaMode&1)!=0&&!Has("TX"))Error($"{peripheral.Instance} DMA 发送需要 TX 引脚。");
                        if((dmaMode&2)!=0&&!Has("RX"))Error($"{peripheral.Instance} DMA 接收需要 RX 引脚。");
                        if(Number(peripheral,"Rs485",0)==1)Error($"{peripheral.Instance} 当前 UHCI 生成模式不支持 RS485 半双工。");
                        if(Number(peripheral,"InterruptPriority",0)!=0)Error($"{peripheral.Instance} UHCI DMA 的中断由驱动分配，请选择自动优先级。");
                        if(Number(peripheral,"DmaBurstSize",32) is not (0 or 4 or 8 or 16 or 32))Error($"{peripheral.Instance} DMA 突发大小应为 0、4、8、16 或 32 字节。");
                        if(project.EnableBluetooth)Error($"{peripheral.Instance} UART DMA 与蓝牙共享 HCI 硬件，请停用其中一项。");
                    }
                    break;
                case "I2C":
                    if (!chip.Peripherals.Contains(peripheral.Instance) || !Has("SDA") || !Has("SCL")) Error($"{peripheral.Instance} 需要 SDA 和 SCL。");
                    CheckNumber(peripheral, "SpeedHz", 100000, 10000, 400000, Error);
                    CheckNumber(peripheral, "DeviceAddress", 80, 8, 119, Error);
                    if(Number(peripheral,"Role",0)==1 && (!HardwareDatabase.Get(project.Target).Supports("I2C")||HardwareDatabase.Get(project.Target).Count("I2C_SUPPORT_SLAVE")==0||!IdfVersionSupport.TryResolve(project,out var i2cProfile,out _)||i2cProfile.Numeric<new Version(5,5)))Error($"{peripheral.Instance} 的从机模式需要支持该模式的芯片和 ESP-IDF 5.5 或更高版本。");
                    break;
                case "SPI":
                    if (!chip.Peripherals.Contains(peripheral.Instance) || !Has("SCLK") || (!Has("MOSI") && !Has("MISO"))) Error($"{peripheral.Instance} 需要 SCLK 及 MOSI 或 MISO。");
                    CheckNumber(peripheral, "ClockHz", 1000000, 1000, 40000000, Error);
                    CheckNumber(peripheral, "Mode", 0, 0, 3, Error);
                    if(Number(peripheral,"Role",0)==1)
                    {
                        if(peripheral.ClockSource.Length>0)Error($"{peripheral.Instance} 从机时钟由外部 SCLK 提供，请清空内部时钟源选择。");
                        var miso=project.Pins.FirstOrDefault(p=>p.Function==peripheral.Instance+"_MISO");
                        if(miso is not null&&!chip.Pins.Any(p=>p.Number==miso.Pin&&p.CanOutput))Error($"{peripheral.Instance} 从机 MISO 需要可输出 GPIO。");
                        if(!Has("CS"))Error($"{peripheral.Instance} 从机需要片选引脚。");
                    }
                    break;
                case "ADC":
                    if (!Regex.IsMatch(peripheral.Instance, @"^ADC[12]$") || !signals.Any(s => Regex.IsMatch(s, @"^CH\d+$"))) Error($"{peripheral.Instance} 需要 ADC 通道。");
                    if(Number(peripheral,"Continuous",0)==1)
                    {
                        var hardware=HardwareDatabase.Get(project.Target);
                        if(!hardware.Supports("ADC_DMA")||peripheral.Instance!="ADC1")Error("当前连续采样适配需要支持 ADC DMA 的 ADC1。");
                        int rate=Number(peripheral,"SampleRate",20000), minimum=hardware.Count("ADC_SAMPLE_FREQ_THRES_LOW"),maximum=hardware.Count("ADC_SAMPLE_FREQ_THRES_HIGH");
                        if((minimum>0&&rate<minimum)||(maximum>0&&rate>maximum))Error($"{peripheral.Instance} 连续采样频率超出硬件范围。");
                        int align=Math.Max(1,hardware.Count("ADC_DIGI_DATA_BYTES_PER_CONV"));
                        if(Number(peripheral,"FrameBytes",256)>Number(peripheral,"PoolBytes",4096)||Number(peripheral,"FrameBytes",256)%align!=0||Number(peripheral,"PoolBytes",4096)%align!=0)Error("ADC DMA 数据池和帧大小必须正确对齐，且帧大小不能超过数据池。");
                    }
                    break;
                case "LEDC":
                    if (!Has("PWM")) Error($"{peripheral.Instance} 需要 PWM 输出引脚。");
                    CheckNumber(peripheral, "FrequencyHz", 1000, 1, 20000000, Error);
                    CheckNumber(peripheral, "ResolutionBits", 10, 1, Math.Max(1,HardwareDatabase.Get(project.Target).Count("LEDC_TIMER_BIT_WIDTH")), Error);
                    CheckNumber(peripheral, "DutyPercent", 50, 0, 100, Error);
                    if (Number(peripheral, "FrequencyHz", 1000) * Math.Pow(2, Number(peripheral, "ResolutionBits", 10)) > 80000000) Error($"{peripheral.Instance} 的频率与分辨率组合过高。");
                    break;
                case "GPTimer":
                    CheckNumber(peripheral, "ResolutionHz", 1000000, 1000, 40000000, Error);
                    CheckNumber(peripheral, "PeriodUs", 1000000, 100, 1000000000, Error);
                    break;
                case "I2S":
                    if(Number(peripheral,"Bits",16) is not (16 or 24 or 32)) Error("I2S 位宽应为 16、24 或 32。");
                    if(!Has("BCLK")||!Has("WS"))Error("I2S 需要 BCLK 与 WS。");
                    int direction=Number(peripheral,"Direction",0);
                    if(direction!=1&&!Has("DOUT"))Error("I2S 发送模式需要 DOUT。");
                    if(direction!=0&&!Has("DIN"))Error("I2S 接收模式需要 DIN。");
                    if(Number(peripheral,"DmaFrames",240)*2*(Number(peripheral,"Bits",16)==16?2:4)>4092)Error("I2S 单个 DMA 缓冲区超过 4092 字节。");
                    break;
                default:
                    foreach(var signal in schema.Signals.Where(s=>s.Required))if(!Has(signal.Name))Error($"{peripheral.Instance} 缺少 {signal.Name} 引脚。");
                    if(!schema.CanGenerate) Error($"{peripheral.Instance} 尚无代码生成适配。");
                    break;
            }
            if(peripheral.Kind=="Temperature" && Number(peripheral,"Minimum",-10)>=Number(peripheral,"Maximum",80))Error("温度范围下限必须小于上限。");
            if(peripheral.Kind=="UART" && Number(peripheral,"Rs485",0)==1 && !Has("RTS"))Error($"{peripheral.Instance} RS485 需要 RTS。");
            if(peripheral.Kind=="TWAI" && Number(peripheral,"BitRate",500) is not (25 or 50 or 100 or 125 or 250 or 500 or 800 or 1000))Error("TWAI 比特率不在可用列表中。");
            if(peripheral.Kind=="TWAI"&&Number(peripheral,"DataRate",0)>0&&(!HardwareDatabase.Get(project.Target).Supports("TWAI_FD")||Number(peripheral,"DataRate",0)<Number(peripheral,"BitRate",500)))Error("当前芯片不支持此 CAN FD 数据速率。");
            if(peripheral.Kind=="USBSerialJTAG"&&project.Pins.Any(p=>!DedicatedPinFunctions.IsUsb(p.Function)&&chip.Pins.Any(pin=>pin.Number==p.Pin&&pin.Note.Contains("USB"))))Error("USB Serial/JTAG 与当前 GPIO 配置冲突。");
            if(peripheral.Kind=="USB"&&project.Pins.Any(p=>chip.Pins.Any(pin=>pin.Number==p.Pin&&pin.Note.Contains("USB"))))Error("USB Host 与当前 GPIO 配置冲突。");
            if(peripheral.Kind=="USBDevice"&&project.Pins.Any(p=>!DedicatedPinFunctions.IsUsb(p.Function)&&chip.Pins.Any(pin=>pin.Number==p.Pin&&pin.Note.Contains("USB"))))Error("USB Device 与当前 GPIO 配置冲突。");
            if(peripheral.Kind=="H264"&&(Number(peripheral,"QpMin",26)>Number(peripheral,"QpMax",30)||Number(peripheral,"Width",640)%16!=0||Number(peripheral,"Height",480)%16!=0))Error("H.264 硬件编码需要 16 像素对齐的尺寸及有效 QP 范围。");
            if(peripheral.Kind is "LP_UART" or "LP_I2C" && !EffectivePeripherals(project).Any(p=>p.Kind=="ULP"))Error("LP 外设需要启用 ULP / LP Core。");
            if(peripheral.Kind=="ULP"&&Number(peripheral,"ReserveBytes",4096)%4!=0)Error("ULP 内存大小必须为 4 字节倍数。");
            if(peripheral.Kind=="ULP"&&project.Target is "esp32" or "esp32s2" or "esp32s3"&&Number(peripheral,"ReserveBytes",4096)>8176)Error("当前芯片可预留的 RTC 慢速内存最多 8176 字节。");
            if(peripheral.Kind=="USB"&&project.Target=="esp32s3"&&EffectivePeripherals(project).Any(p=>p.Kind=="USBSerialJTAG"))Error("ESP32-S3 USB Host 和 USB Serial/JTAG 共用内部 PHY。");
            if(peripheral.Kind=="Touch"&&!signals.Any(s=>s.StartsWith("CH")))Error("触摸传感器至少需要一个有效通道。");
            if(peripheral.Kind=="AnalogComparator"&&Number(peripheral,"ExternalReference",0)==1&&!Has("REF"))Error("模拟比较器需要外部参考引脚。");
            if(peripheral.Kind=="SDIO"&&Number(peripheral,"BufferSize",256)%4!=0)Error("SDIO DMA 缓冲区大小必须为 4 字节倍数。");
            if(peripheral.Kind=="Ethernet"&&IdfVersionSupport.TryResolve(project,out var ethProfile,out _)&&ethProfile.IsSixOrNewer&&Number(peripheral,"Phy",0)!=0)Error("ESP-IDF 6.x 的内置以太网模板目前使用 Generic PHY，请将 PHY 参数设置为 0。");
            if(peripheral.Kind=="PCNT"&&Number(peripheral,"Quadrature",0)==1&&!Has("LEVEL"))Error("PCNT 正交编码器需要 A/B 两相信号（EDGE/LEVEL）。");
            if(peripheral.Kind is "RMTTX" or "RMTRX")
            {
                var hardware=HardwareDatabase.Get(project.Target);int words=hardware.Count("RMT_MEM_WORDS_PER_CHANNEL"),requested=Number(peripheral,"MemorySymbols",0);
                if(Number(peripheral,"Dma",0)==1&&hardware.Count("RMT_SUPPORT_DMA")==0)Error("当前芯片的 RMT 不支持 DMA。");
                if(requested>0&&(requested<words||requested%2!=0||Number(peripheral,"Dma",0)==0&&requested!=words))Error("RMT 内存符号数应符合硬件块大小，扩大缓冲区需要 DMA 模式。");
            }
            if(peripheral.Kind=="Thread"&&Number(peripheral,"AutoStart",0)==1&&(!project.Kconfig.TryGetValue("CONFIG_OPENTHREAD_NETWORK_MASTERKEY",out var key)||!Regex.IsMatch(key,"^\"[0-9a-fA-F]{32}\"$")))Error("自动启动 Thread 网络前请在 SDK 配置中填写 128 位网络密钥。");
            if(peripheral.Kind is "MIPI_CSI" or "ISP" && Number(peripheral,"InputBits",8) is not (8 or 10))Error("MIPI CSI / ISP RAW 位宽仅支持 8 或 10 位配置。");
            if(peripheral.Kind=="ISP")
            {
                var csi=EffectivePeripherals(project).FirstOrDefault(p=>p.Kind=="MIPI_CSI");
                if(csi is null)Error("CSI ISP 需要启用 MIPI CSI 摄像头控制器。");
                else if(Number(csi,"Width",640)!=Number(peripheral,"Width",640)||Number(csi,"Height",480)!=Number(peripheral,"Height",480)||Number(csi,"InputBits",8)!=Number(peripheral,"InputBits",8))Error("CSI 与 ISP 的分辨率、RAW 位宽必须一致。");
            }
            if(peripheral.Kind=="LCD"&&Number(peripheral,"Psram",0)==1&&!project.EnablePsram)Error("RGB LCD 使用 PSRAM 帧缓冲需要启用 PSRAM。");
            if(peripheral.Kind=="MCPWM"&&Number(peripheral,"Complementary",0)==1)
            {
                if(!Has("PWM_B"))Error("互补 PWM 需要 PWM_B 引脚。");
                double period=1000000.0/Math.Max(1,Number(peripheral,"FrequencyHz",1000)),duty=Number(peripheral,"DutyPercent",50)/100.0;
                if(Number(peripheral,"DeadTimeTicks",1)>=period*Math.Min(duty,1-duty))Error("MCPWM 死区时间超过有效脉宽。");
            }
            if(peripheral.Kind is "PARLIO" or "SDMMC")
            {
                int width=Number(peripheral,"Width",1),max=peripheral.Kind=="SDMMC"?4:HardwareDatabase.Get(project.Target).Count("PARLIO_TX_UNIT_MAX_DATA_WIDTH");
                if(width>max||width is not (1 or 2 or 4 or 8 or 16)||peripheral.Kind=="SDMMC"&&width==2)Error($"{peripheral.Instance} 数据总线宽度不支持。");
                else for(int bit=0;bit<width;bit++)if(!Has("D"+bit))Error($"{peripheral.Instance} 缺少 D{bit} 信号。");
            }
            if(peripheral.Devices.Count>0)
            {
                if(peripheral.Kind is not ("I2C" or "SPI")||Number(peripheral,"Role",0)!=0)Error("总线设备列表仅适用于 I2C/SPI 主机模式。");
                if(peripheral.Devices.Select(d=>d.Name).Distinct().Count()!=peripheral.Devices.Count)Error($"{peripheral.Instance} 设备名称重复。");
                foreach(var device in peripheral.Devices)
                {
                    if(!Regex.IsMatch(device.Name,@"^[A-Za-z_][A-Za-z0-9_]{0,30}$")||device.SpeedHz<1000)Error($"{peripheral.Instance} 总线设备参数无效。");
                    if(peripheral.Kind=="I2C" && (device.Address<(device.TenBitAddress?0:8)||device.Address>(device.TenBitAddress?1023:119)||device.SpeedHz>400000||device.TenBitAddress&&HardwareDatabase.Get(project.Target).Count("I2C_SUPPORT_10BIT_ADDR")==0))Error($"{device.Name} I2C 地址或速度无效。");
                    if(peripheral.Kind=="SPI" && (device.SpeedHz>40000000||device.Mode is <0 or >3||device.ChipSelect<1||device.ChipSelect>3||device.ChipSelect>=HardwareDatabase.Get(project.Target).Count("SPI_MAX_CS_NUM")||!Has("CS"+device.ChipSelect)))Error($"{device.Name} SPI 参数或片选信号无效。");
                }
                if(peripheral.Kind=="I2C"&&(peripheral.Devices.Any(d=>!d.TenBitAddress&&d.Address==Number(peripheral,"DeviceAddress",80))||peripheral.Devices.Select(d=>(d.Address,d.TenBitAddress)).Distinct().Count()!=peripheral.Devices.Count))Error($"{peripheral.Instance} I2C 地址冲突。");
                if(peripheral.Kind=="SPI"&&peripheral.Devices.Select(d=>d.ChipSelect).Distinct().Count()!=peripheral.Devices.Count)Error($"{peripheral.Instance} SPI 片选冲突。");
            }
        }
        foreach (var pair in EffectivePeripherals(project).Where(p => p.Kind == "LEDC" && p.Instance.StartsWith("LEDC") && int.TryParse(p.Instance[4..], out _)).GroupBy(LedcTimer))
            if (pair.Select(p => (Number(p,"FrequencyHz",1000), Number(p,"ResolutionBits",10),p.ClockSource)).Distinct().Count() > 1) Error($"LEDC 定时器 {pair.Key} 的通道必须有相同频率、分辨率及时钟源。");
        int rmtChannels=HardwareDatabase.Get(project.Target).Count("RMT_CHANNELS_PER_GROUP")*HardwareDatabase.Get(project.Target).Count("RMT_GROUPS");
        if(rmtChannels>0&&EffectivePeripherals(project).Count(p=>p.Kind is "RMTTX" or "RMTRX")>rmtChannels)Error("RMT 发送与接收通道共享硬件资源，当前配置超出总通道数。");
        var uartDmaCount=EffectivePeripherals(project).Count(p=>p.Kind=="UART"&&Number(p,"DmaMode",0)>0);
        int uhciControllers=PeripheralCatalog.UartDmaControllers(project.Target);
        if(uhciControllers>0&&uartDmaCount>uhciControllers)Error("UART DMA 请求超过芯片可用 UHCI 控制器数量。");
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
        SystemConfiguration.Validate(project,Error);
        result.AddRange(HardwareRuleChecker.Validate(project));
        result.AddRange(BoardSupport.Validate(project));
        result.AddRange(FirmwareProgramRules.Validate(project));
        result.AddRange(RtosTiming.Validate(project));
        result.AddRange(HardwareVerification.Validate(project));
        return result;
    }

    public static int? SuggestPin(ProjectConfig project, string function) => PinAllocator.Candidates(project,function)
        .Where(pin=>project.Pins.All(a=>a.Pin!=pin)).Select(pin=>(int?)pin).FirstOrDefault();

    public static bool IsMemoryReserved(ProjectConfig project, int pin) =>
        (project.Target == "esp32s3" && (project.OctalMemory||PackageCatalog.ForProject(project).OctalMemoryRequired) && pin is >= 33 and <= 37) ||
        (project.Target=="esp32" && pin is 16 or 17 && PackageCatalog.ForProject(project).Name.Contains("WROVER",StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<PeripheralConfig> EffectivePeripherals(ProjectConfig project)
    {
        var result = project.Peripherals.GroupBy(p => p.Instance).Select(g => g.First()).ToDictionary(p => p.Instance);
        foreach (var assignment in project.Pins.Where(p => !p.Function.StartsWith("GPIO_") && p.Function.Contains('_')&&!DedicatedPinFunctions.IsDedicated(p.Function)))
        {
            var match = Regex.Match(assignment.Function,@"^(.+?\d+)_(.+)$");
            var instance = match.Success?match.Groups[1].Value:assignment.Function.Split('_')[0];
            var kind = Regex.Replace(instance, @"\d+$", "");
            if (!result.ContainsKey(instance)) result.Add(instance, new() { Kind = kind, Instance = instance });
        }
        if(project.Pins.Any(p=>DedicatedPinFunctions.IsUsb(p.Function))&&!result.Values.Any(p=>p.Kind is "USB" or "USBDevice" or "USBSerialJTAG"))
        {
            string kind=PeripheralCatalog.Names(project.Target,"USBSerialJTAG").Length>0?"USBSerialJTAG":"USBDevice";
            if(PeripheralCatalog.Names(project.Target,kind).FirstOrDefault() is string instance)result.Add(instance,new(){Kind=kind,Instance=instance});
        }
        return result.Values.OrderBy(p => p.Instance).ToArray();
    }

    public static int Number(PeripheralConfig config, string key, int fallback) => config.Parameters.TryGetValue(key, out string? value) && int.TryParse(value, out int parsed) ? parsed : fallback;
    public static int LedcTimer(PeripheralConfig p)=>Number(p,"TimerIndex",-1) is int selected&&selected>=0?selected:int.Parse(p.Instance[4..])/2;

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
        foreach (var partition in EffectivePartitions(project))
        {
            long alignment = partition.Type == "app" ? 0x10000 : 0x1000;
            long offset = string.IsNullOrWhiteSpace(partition.Offset) ? (next + alignment - 1) / alignment * alignment : ParseSize(partition.Offset);
            long size = ParseSize(partition.Size);
            result.Add((partition, offset, size));
            next = checked(offset + size);
        }
        return result;
    }

    public static IReadOnlyList<PartitionConfig> EffectivePartitions(ProjectConfig project)
    {
        if(project.Partitions.Count>0||!EffectivePeripherals(project).Any(p=>p.Kind=="Zigbee"))return project.Partitions;
        return [new(){Name="nvs",Subtype="nvs",Offset="0x9000",Size="24K"},new(){Name="phy_init",Subtype="phy",Size="4K"},new(){Name="factory",Type="app",Subtype="factory",Size="1M"},new(){Name="zb_storage",Subtype="fat",Size="16K"},new(){Name="zb_fct",Subtype="fat",Size="4K"}];
    }

    private static void ValidatePartitions(ProjectConfig project, Action<string> error)
    {
        var partitions=EffectivePartitions(project);
        if (partitions.Count == 0) return;
        if (partitions.Select(p => p.Name).Distinct().Count() != partitions.Count) error("Flash 分区名字重复。");
        if (!partitions.Any(p => p.Type == "app")) error("Flash 分区表至少包含一个应用程序分区。");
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
            bool zigbee=EffectivePeripherals(project).Any(p=>p.Kind=="Zigbee");
            if ((project.EnableWifi || project.EnableBluetooth || project.EnableNvs ||zigbee||EffectivePeripherals(project).Any(p=>p.Kind=="Thread")) && !partitions.Any(p => p.Name == "nvs" && p.Type == "data" && p.Subtype == "nvs")) error("初始化存储和无线通信需要名为 nvs 的 NVS 分区。");
            if(zigbee&&(!partitions.Any(p=>p.Name=="zb_storage"&&p.Type=="data"&&p.Subtype=="fat"&&ParseSize(p.Size)>=16384)||!partitions.Any(p=>p.Name=="zb_fct"&&p.Type=="data"&&p.Subtype=="fat")))error("Zigbee 需要 zb_storage (至少 16 KiB) 与 zb_fct FAT 数据分区。");
        }
        catch (Exception ex) when (ex is FormatException or OverflowException) { error("Flash 分区地址或容量格式无效。"); }
    }
}
