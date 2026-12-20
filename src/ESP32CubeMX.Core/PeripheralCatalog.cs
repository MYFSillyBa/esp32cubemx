namespace ESP32CubeMX.Core;

public sealed record PeripheralParameter(string Key, string Label, int Default, int Minimum, int Maximum);
public sealed record PeripheralSignal(string Name, bool Output, bool Required = true);
public sealed record PeripheralDefinition(string Kind, string Category, string Mode, string Component,
    PeripheralParameter[] Parameters, PeripheralSignal[] Signals, bool CanGenerate = true, string MinimumSdk = "5.2");

public static class PeripheralCatalog
{
    private static PeripheralParameter P(string key, string label, int value, int min, int max) => new(key,label,value,min,max);
    private static PeripheralSignal S(string name, bool output, bool required = true) => new(name,output,required);
    public static IReadOnlyDictionary<string, PeripheralDefinition> Definitions { get; } = new PeripheralDefinition[]
    {
        new("UART","通信","异步 UART","uart",[P("BaudRate","波特率",115200,300,5000000),P("DataBits","数据位",8,5,8),P("Parity","校验 (0 无 / 1 偶 / 2 奇)",0,0,2),P("StopBits","停止位",1,1,2),P("RxBuffer","接收缓冲区 (B)",1024,256,65536),P("TxBuffer","发送缓冲区 (B，0 禁用)",0,0,65536),P("Rs485","RS485 半双工",0,0,1),P("DmaMode","DMA 方向 (0 关闭 / 1 TX / 2 RX / 3 TX+RX)",0,0,3),P("DmaTxQueueDepth","DMA 发送事务队列",4,1,32),P("DmaMaxTransmit","DMA 单次最大发送 (B)",4096,64,65536),P("DmaReceiveMemory","DMA 接收内部内存 (B)",8192,256,65536),P("DmaBurstSize","DMA 突发大小 (B，0/4/8/16/32)",32,0,32),P("DmaRxEnd","DMA 接收结束条件 (0 空闲 / 1 Break / 2 长度)",0,0,2),P("DmaRxPacketSize","DMA 定长接收字节数",256,1,4095),P("InterruptPriority","UART 中断优先级 (0 自动)",0,0,3)],[S("TX",true),S("RX",false),S("RTS",true,false),S("CTS",false,false)]),
        new("I2C","通信","I²C 主机 / 从机","i2c",[P("Role","角色 (0 主机 / 1 从机)",0,0,1),P("SpeedHz","总线频率 (Hz)",100000,10000,400000),P("DeviceAddress","设备地址",80,8,119),P("GlitchFilter","毛刺滤波周期",7,0,15),P("SlaveBuffer","从机发送缓冲区 (B)",128,16,4096)],[S("SDA",true),S("SCL",true)]),
        new("SPI","通信","SPI 主机 / 从机","spi",[P("Role","角色 (0 主机 / 1 从机)",0,0,1),P("ClockHz","时钟频率 (Hz)",1000000,1000,40000000),P("Mode","SPI 模式",0,0,3),P("QueueSize","事务队列",4,1,64),P("TransferSize","最大传输 (B)",4096,64,65536),P("Dma","自动 DMA (0/1)",1,0,1)],[S("SCLK",true),S("MOSI",true),S("MISO",false),S("CS",true),S("CS1",true,false),S("CS2",true,false),S("CS3",true,false)]),
        new("ADC","模拟","单次 / 连续采样","adc",[P("Attenuation","衰减 (0 / 1 / 2 / 3)",3,0,3),P("Continuous","连续采样 (0/1)",0,0,1),P("SampleRate","采样率 (Hz)",20000,100,2000000),P("Calibration","启用电压校准 (0/1)",0,0,1),P("PoolBytes","DMA 数据池 (B)",4096,256,65536),P("FrameBytes","DMA 帧 (B)",256,16,4096)],[]),
        new("DAC","模拟","单次电压输出","dac",[P("Value","输出值 (0–255)",0,0,255)],[S("OUT",true)]),
        new("Temperature","模拟","内部温度传感器","tsens",[P("Minimum","温度范围下限 (°C)",-10,-40,100),P("Maximum","温度范围上限 (°C)",80,0,125)],[]),
        new("LEDC","定时与控制","PWM 输出","ledc",[P("FrequencyHz","PWM 频率 (Hz)",1000,1,20000000),P("ResolutionBits","分辨率 (bit)",10,1,20),P("DutyPercent","占空比 (%)",50,0,100),P("TimerIndex","定时器 (-1 自动)",-1,-1,3)],[S("PWM",true)]),
        new("GPTimer","定时与控制","硬件定时器","gptimer",[P("ResolutionHz","计数频率 (Hz)",1000000,1000,40000000),P("PeriodUs","周期 (μs)",1000000,100,1000000000),P("AutoReload","自动重载 (0/1)",1,0,1),P("InterruptPriority","中断优先级 (0 自动)",0,0,3)],[]),
        new("PCNT","定时与控制","脉冲计数 / 正交编码器","pcnt",[P("LowLimit","计数下限",-1000,-32768,-1),P("HighLimit","计数上限",1000,1,32767),P("FilterNs","毛刺过滤 (ns，0 禁用)",0,0,10000),P("Quadrature","正交编码器 (0/1)",0,0,1),P("InterruptPriority","中断优先级 (0 自动)",0,0,3)],[S("EDGE",false),S("LEVEL",false,false)]),
        new("RMTTX","定时与控制","RMT 发送","rmt",[P("ResolutionHz","分辨率 (Hz)",1000000,1000,40000000),P("QueueSize","发送队列",4,1,64),P("Invert","电平反相 (0/1)",0,0,1),P("Dma","DMA 发送 (0/1)",0,0,1),P("MemorySymbols","内存符号数 (0 自动)",0,0,4096),P("InterruptPriority","中断优先级 (0 自动)",0,0,3)],[S("OUT",true)]),
        new("RMTRX","定时与控制","RMT 接收","rmt",[P("ResolutionHz","分辨率 (Hz)",1000000,1000,40000000),P("Invert","电平反相 (0/1)",0,0,1),P("Dma","DMA 接收 (0/1)",0,0,1),P("MemorySymbols","内存符号数 (0 自动)",0,0,4096),P("InterruptPriority","中断优先级 (0 自动)",0,0,3)],[S("IN",false)]),
        new("MCPWM","定时与控制","PWM / 互补输出","mcpwm",[P("FrequencyHz","PWM 频率 (Hz)",1000,20,100000),P("DutyPercent","占空比 (%)",50,1,99),P("Complementary","互补输出 (0/1)",0,0,1),P("DeadTimeTicks","死区时间 (μs)",1,0,1000)],[S("PWM",true),S("PWM_B",true,false)]),
        new("SDM","定时与控制","Sigma-Delta 输出","sdm",[P("SampleRateHz","调制频率 (Hz)",1000000,1000,10000000),P("Duty","密度 (-128–127)",0,-128,127)],[S("OUT",true)]),
        new("I2S","通信","标准 I²S 收发","i2s",[P("Direction","方向 (0 TX / 1 RX / 2 全双工)",0,0,2),P("SampleRate","采样率 (Hz)",44100,8000,192000),P("Bits","数据位宽 (16/24/32)",16,16,32),P("DmaDescriptors","DMA 描述符数量",6,2,32),P("DmaFrames","每个 DMA 缓冲帧数",240,8,511)],[S("BCLK",true),S("WS",true),S("DOUT",true),S("DIN",false,false),S("MCLK",true,false)]),
        new("EspTimer","系统","软件周期定时器","esp_timer",[P("PeriodUs","周期 (μs)",1000000,50,1000000000)],[]),
        new("TWAI","通信","CAN / CAN FD","twai",[P("BitRate","仲裁比特率 (kbit/s)",500,25,1000),P("DataRate","FD 数据比特率 (kbit/s，0 CAN 2.0)",0,0,8000),P("ListenOnly","只听模式 (0/1)",0,0,1)],[S("TX",true),S("RX",false)],true,"5.5"),
        new("Touch","模拟","电容触摸感应","touch_sens",[P("Threshold","触发阈值",1000,1,65535)],[],true,"5.5"),
        new("AnalogComparator","模拟","模拟比较器","ana_cmpr",[P("ExternalReference","外部参考 (0/1)",0,0,1),P("ReferencePercent","参考电压 (10% VDD 步进)",5,0,7),P("CrossType","触发 (0 关闭 / 1 上升 / 2 下降 / 3 双向)",3,0,3),P("DebounceUs","去抖时间 (μs)",0,0,100000),P("InterruptPriority","中断优先级",0,0,3)],[S("IN",false),S("REF",false,false)],true,"5.3"),
        new("SDMMC","通信","SD/MMC 主机","sdmmc",[P("Width","数据宽度 (1/4)",1,1,4),P("ClockKHz","最高总线频率 (kHz)",20000,400,40000)],[S("CLK",true),S("CMD",true),S("D0",true),S("D1",true,false),S("D2",true,false),S("D3",true,false),S("CD",false,false),S("WP",false,false)]),
        new("SDIO","通信","SDIO 从机","sdio",[P("SendQueue","发送队列",8,1,64),P("BufferSize","接收缓冲区字节数",256,16,4092),P("BufferCount","接收缓冲区数量",4,1,16),P("PacketMode","包模式 (0 流 / 1 包)",1,0,1),P("HighSpeed","高速能力 (0/1)",1,0,1)],[S("CLK",false),S("CMD",true),S("D0",true),S("D1",true),S("D2",true),S("D3",true)]),
        new("USB","通信","USB Host","usb",[P("Priority","事件任务优先级",5,1,24),P("StackSize","事件任务栈 (B)",4096,2048,16384)],[]),
        new("USBDevice","通信","USB Device CDC ACM","esp_tinyusb",[],[],true,"5.2"),
        new("USBSerialJTAG","系统","USB Serial/JTAG","usb_serial_jtag",[P("RxBuffer","接收缓冲区 (B)",256,64,16384),P("TxBuffer","发送缓冲区 (B)",256,64,16384)],[]),
        new("Ethernet","通信","RMII 以太网 MAC","esp_eth",[P("Phy","PHY (0 Generic / 1 LAN87xx / 2 IP101 / 3 RTL8201 / 4 DP83848)",0,0,4),P("PhyAddress","PHY 地址 (-1 自动)",-1,-1,31),P("InterruptPriority","中断优先级 (0 自动)",0,0,3),P("Start","初始化后启动网络 (0/1)",1,0,1)],[S("MDC",true),S("MDIO",true),S("REFCLK",false),S("TXEN",true),S("TXD0",true),S("TXD1",true),S("CRSDV",false),S("RXD0",false),S("RXD1",false),S("RESET",true,false)],true,"5.5"),
        new("PARLIO","通信","并行发送","parlio",[P("Width","数据宽度 (1/2/4/8/16)",1,1,16),P("ClockHz","输出频率 (Hz)",1000000,1000,40000000),P("QueueSize","事务队列",4,1,64),P("TransferSize","最大传输 (B)",4096,64,65536)],[S("CLK",true),S("D0",true),.. Enumerable.Range(1,15).Select(n=>S("D"+n,true,false)),S("VALID",true,false)]),
        new("ETM","系统","GPIO 事件 → GPIO 动作","etm",[P("Edge","输入边沿 (1 上升 / 2 下降 / 3 双边)",1,1,3),P("Action","输出动作 (1 置位 / 2 清零 / 3 翻转)",3,1,3)],[S("IN",false),S("OUT",true)],true,"5.2"),
        new("DMA","系统","通用 DMA","gdma",[],[],false),
        new("ULP","系统","低功耗协处理器","ulp",[P("PeriodUs","执行周期 (μs)",100000,1000,1000000000),P("WakeEvery","每 N 次唤醒主核 (0 禁用)",0,0,65535),P("ReserveBytes","预留低功耗内存 (B)",4096,1024,8192)],[]),
        new("LCD","多媒体","RGB565 并行显示","esp_lcd",[P("Width","水平分辨率",320,16,1920),P("Height","垂直分辨率",240,16,1080),P("PixelClock","像素时钟 (Hz)",8000000,1000000,40000000),P("Hsync","HSYNC 脉冲",10,1,255),P("Hbp","水平后沿",20,1,511),P("Hfp","水平前沿",10,1,511),P("Vsync","VSYNC 脉冲",2,1,255),P("Vbp","垂直后沿",8,1,255),P("Vfp","垂直前沿",4,1,255),P("PclkNeg","下降沿输出 (0/1)",0,0,1),P("Psram","PSRAM 帧缓冲 (0/1)",0,0,1)],[S("PCLK",true),S("HSYNC",true),S("VSYNC",true),S("DE",true),..Enumerable.Range(0,16).Select(n=>S("D"+n,true)),S("DISP",true,false)],true,"5.3"),
        new("Camera","多媒体","DVP 摄像头控制器","esp_driver_cam",[P("Width","水平分辨率",320,16,1920),P("Height","垂直分辨率",240,16,1080),P("XclkHz","传感器时钟 (Hz)",20000000,1000000,40000000),P("Format","数据格式 (0 RGB565 / 1 YUV422 / 2 JPEG)",0,0,2),P("ByteSwap","字节交换",0,0,1)],[S("PCLK",false),S("VSYNC",false),S("DE",false),..Enumerable.Range(0,8).Select(n=>S("D"+n,false)),S("XCLK",true,false)],true,"5.5"),
        new("MIPI_DSI","多媒体","MIPI DSI 显示总线","esp_lcd",[P("Lanes","数据通道",2,1,2),P("LaneMbps","每通道速率 (Mbps)",500,80,1500),P("Dpi","创建 RGB565 DPI 面板",0,0,1),P("Width","水平分辨率",800,16,1920),P("Height","垂直分辨率",480,16,1080),P("PixelClockMHz","像素时钟 (MHz)",30,1,100),P("Hsync","HSYNC 脉冲",10,1,255),P("Hbp","水平后沿",20,1,511),P("Hfp","水平前沿",20,1,511),P("Vsync","VSYNC 脉冲",2,1,255),P("Vbp","垂直后沿",8,1,255),P("Vfp","垂直前沿",8,1,255)],[],true,"5.5"),
        new("MIPI_CSI","多媒体","MIPI CSI 摄像头控制器","esp_driver_cam",[P("Width","水平分辨率",640,16,1920),P("Height","垂直分辨率",480,16,1080),P("Lanes","数据通道",2,1,2),P("LaneMbps","每通道速率 (Mbps)",500,80,1500),P("InputBits","RAW 输入位宽 (8/10)",8,8,10),P("QueueSize","缓存队列",1,1,8)],[],true,"5.5"),
        new("ISP","多媒体","CSI 图像信号处理","esp_driver_isp",[P("Width","水平分辨率",640,16,1920),P("Height","垂直分辨率",480,16,1080),P("ClockHz","ISP 时钟 (Hz)",80000000,1000000,160000000),P("InputBits","Bayer RAW 位宽 (8/10)",8,8,10),P("InterruptPriority","中断优先级",0,0,3)],[],true,"5.5"),
        new("PPA","多媒体","像素处理","esp_driver_ppa",[P("Operation","操作 (0 缩放旋转 / 1 混合 / 2 填充)",0,0,2),P("QueueSize","最大挂起事务",1,1,16)],[],true,"5.3"),
        new("JpegDecode","多媒体","JPEG 硬件解码","esp_driver_jpeg",[P("TimeoutMs","超时 (ms)",100,1,10000),P("InterruptPriority","中断优先级 (0 自动)",0,0,3)],[],true,"5.3"),
        new("JpegEncode","多媒体","JPEG 硬件编码","esp_driver_jpeg",[P("TimeoutMs","超时 (ms)",100,1,10000),P("InterruptPriority","中断优先级 (0 自动)",0,0,3)],[],true,"5.3"),
        new("H264","多媒体","H.264 硬件编码","esp_h264",[P("Width","图像宽度",640,16,1920),P("Height","图像高度",480,16,1088),P("Fps","帧率",30,1,60),P("Gop","GOP 长度",30,1,300),P("Bitrate","码率 (bit/s)",1000000,10000,20000000),P("QpMin","最小 QP",26,0,51),P("QpMax","最大 QP",30,0,51)],[],true,"5.5"),
        new("LP_UART","低功耗","LP UART","ulp",[P("BaudRate","波特率",115200,1200,115200),P("DataBits","数据位",8,5,8),P("Parity","校验 (0 无 / 1 偶 / 2 奇)",0,0,2),P("StopBits","停止位",1,1,2)],[S("TX",true),S("RX",false)],true,"5.5"),
        new("LP_I2C","低功耗","LP I2C 主机","ulp",[P("SpeedHz","总线频率 (Hz)",100000,10000,400000)],[S("SDA",true),S("SCL",true)],true,"5.5"),
        new("IEEE802154","无线","IEEE 802.15.4 原生收发器","ieee802154",[P("Channel","信道",15,11,26),P("PanId","PAN ID",4660,0,65535),P("ShortAddress","短地址",1,0,65535)],[]),
        new("Thread","无线","OpenThread 原生设备","openthread",[P("FullDevice","完整设备 FTD (0/1)",1,0,1),P("Channel","信道",15,11,26),P("PanId","PAN ID",4660,0,65534),P("AutoStart","按工程 Dataset 启动网络 (0/1)",0,0,1)],[]),
        new("Zigbee","无线","Zigbee HA On/Off 设备","zigbee",[P("Role","角色 (0 终端 / 1 路由 / 2 协调器)",0,0,2),P("Channel","信道",15,11,26),P("Endpoint","HA 端点",10,1,240),P("Commissioning","自动入网或组网 (0/1)",0,0,1)],[],true,"5.2"),
    }.ToDictionary(d=>d.Kind);

    public static IReadOnlyDictionary<string,int> Instances(string target)
    {
        var soc = HardwareDatabase.Get(target);
        int C(string key) => soc.Count(key);
        int Available(string feature, int count = 1) => soc.Supports(feature) ? count : 0;
        int I2cCount = Math.Max(0,C("I2C_NUM") - (soc.Supports("LP_I2C") ? 1 : 0));
        var counts = new Dictionary<string,int>
        {
            ["UART"]=C("UART_HP_NUM"), ["I2C"]=I2cCount, ["SPI"]=Math.Max(0,C("SPI_PERIPH_NUM")-1),
            ["ADC"]=C("ADC_PERIPH_NUM"), ["DAC"]=C("DAC_CHAN_NUM"), ["LEDC"]=C("LEDC_CHANNEL_NUM"),
            ["GPTimer"]=Available("GPTIMER", target=="esp32s31"?4:Math.Max(1,C("TIMER_GROUP_TOTAL_TIMERS"))),
            ["Temperature"]=Available("TEMP_SENSOR"), ["PCNT"]=Available("PCNT",target=="esp32s31"?2:Math.Max(1,C("PCNT_GROUPS")*C("PCNT_UNITS_PER_GROUP"))),
            ["RMTTX"]=Available("RMT",Math.Max(1,C("RMT_GROUPS")*C("RMT_TX_CANDIDATES_PER_GROUP"))), ["RMTRX"]=Available("RMT",Math.Max(1,C("RMT_GROUPS")*C("RMT_RX_CANDIDATES_PER_GROUP"))),
            ["MCPWM"]=Available("MCPWM",Math.Max(1,C("MCPWM_GROUPS"))), ["SDM"]=Available("SDM",Math.Max(1,C("SDM_CHANNELS_PER_GROUP"))), ["I2S"]=Available("I2S",target=="esp32s31"?2:Math.Max(1,C("I2S_NUM"))), ["TWAI"]=Available("TWAI",Math.Max(1,C("TWAI_CONTROLLER_NUM"))),
            ["EspTimer"]=1, ["Touch"]=Available("TOUCH_SENSOR"), ["AnalogComparator"]=Available("ANA_CMPR",Math.Max(1,C("ANA_CMPR_NUM"))),
            ["SDMMC"]=Available("SDMMC_HOST"), ["SDIO"]=Available("SDIO_SLAVE"), ["USB"]=Available("USB_OTG"),["USBDevice"]=Available("USB_OTG"), ["USBSerialJTAG"]=Available("USB_SERIAL_JTAG"),
            ["Ethernet"]=Available("EMAC"), ["PARLIO"]=Available("PARLIO"), ["ETM"]=Available("ETM"), ["DMA"]=Available("GDMA"), ["ULP"]=Available("ULP"),
            ["LCD"]=Available("LCDCAM"), ["Camera"]=Available("LCDCAM_CAM"), ["MIPI_DSI"]=Available("MIPI_DSI"), ["MIPI_CSI"]=Available("MIPI_CSI"),
            ["ISP"]=Available("ISP"), ["PPA"]=Available("PPA"), ["JpegDecode"]=Available("JPEG_DECODE"), ["JpegEncode"]=Available("JPEG_ENCODE"), ["H264"]=target=="esp32p4"?1:0, ["LP_UART"]=Math.Max(Available("LP_UART"),Available("ULP_LP_UART")), ["LP_I2C"]=Available("LP_I2C"), ["IEEE802154"]=Available("IEEE802154"), ["Thread"]=Available("IEEE802154"),["Zigbee"]=Available("IEEE802154")
        };
        return counts.Where(p=>p.Value>0).ToDictionary(p=>p.Key,p=>p.Value);
    }

    public static string[] Names(string target,string kind)
    {
        int count = Instances(target).GetValueOrDefault(kind);
        int start = kind is "ADC" or "DAC" ? 1 : kind == "SPI" ? 2 : 0;
        return Enumerable.Range(start,count).Select(i=>kind+i).ToArray();
    }

    public static bool IsAvailable(string target, string kind, string instance) => Names(target,kind).Contains(instance);

    public static bool SupportsUartDma(ProjectConfig project)=>
        HardwareDatabase.Get(project.Target).Supports("UHCI")&&IdfVersionSupport.TryResolve(project,out var profile,out _)&&profile.Numeric>=new Version(5,5);

    public static int UartDmaControllers(string target)
    {
        var hardware=HardwareDatabase.Get(target);
        return hardware.Supports("UHCI")?Math.Max(1,hardware.Count("UHCI_NUM")):0;
    }
    public static IReadOnlyList<string> RequiredSignals(PeripheralConfig config)
    {
        if(!Definitions.TryGetValue(config.Kind,out var definition))return [];
        var signals=definition.Signals.Where(s=>s.Required).Select(s=>s.Name).ToList();
        int N(string key,int fallback)=>ConfigValidator.Number(config,key,fallback);
        if(config.Kind=="AnalogComparator"&&N("ExternalReference",0)==1)signals.Add("REF");
        if(config.Kind=="MCPWM"&&N("Complementary",0)==1)signals.Add("PWM_B");
        if(config.Kind=="UART"&&N("Rs485",0)==1)signals.Add("RTS");
        if(config.Kind=="UART"&&N("DmaMode",0)>0)
        {
            signals.Remove("TX");signals.Remove("RX");
            if((N("DmaMode",0)&1)!=0)signals.Add("TX");
            if((N("DmaMode",0)&2)!=0)signals.Add("RX");
        }
        if(config.Kind=="PCNT"&&N("Quadrature",0)==1)signals.Add("LEVEL");
        if(config.Kind=="I2S")
        {
            if(N("Direction",0)==1)signals.Remove("DOUT");
            if(N("Direction",0)!=0)signals.Add("DIN");
        }
        if(config.Kind is "SDMMC" or "PARLIO")signals.AddRange(Enumerable.Range(0,Math.Clamp(N("Width",1),1,16)).Select(n=>"D"+n));
        return signals.Distinct().Select(s=>config.Instance+"_"+s).ToArray();
    }

    public static bool CanGenerate(string target, string kind, IdfVersionProfile profile)
    {
        if (!Definitions.TryGetValue(kind,out var definition) || !definition.CanGenerate || !Instances(target).ContainsKey(kind)) return false;
        if (!IdfVersionSupport.TryParse(definition.MinimumSdk,out var minVersion)||profile.Numeric < minVersion) return false;
        if (kind is "RMTTX" or "RMTRX" && HardwareDatabase.Get(target).Count("RMT_MEM_WORDS_PER_CHANNEL")==0) return false;
        if(kind=="Touch"&&HardwareDatabase.Get(target).Touch.Length==0)return false;
        if(kind=="SDMMC"&&target!="esp32"&&HardwareDatabase.Get(target).Count("SDMMC_USE_GPIO_MATRIX")==0)return false;
        if(kind=="ETM"&&HardwareDatabase.Get(target).Count("GPIO_SUPPORT_ETM")==0)return false;
        if(kind=="LCD"&&!HardwareDatabase.Get(target).Supports("LCD_RGB"))return false;
        if(kind=="AnalogComparator"&&!HardwareDatabase.Get(target).FixedSignals.ContainsKey("AnalogComparator0_IN"))return false;
        if(kind=="SDIO"&&!HardwareDatabase.Get(target).FixedSignals.ContainsKey("SDIO0_CLK"))return false;
        if(kind=="Ethernet"&&(target is not ("esp32" or "esp32p4")||!HardwareDatabase.Get(target).FixedSignals.ContainsKey("Ethernet0_REFCLK")))return false;
        if(kind=="Zigbee"&&(target is not ("esp32c6" or "esp32h2")||profile.IsSixOrNewer))return false;
        if(kind is "LP_UART" or "LP_I2C" && target is not ("esp32c5" or "esp32c6" or "esp32p4"))return false;
        return true;
    }

    public static string UlpArchitecture(string target)
    {
        var soc=HardwareDatabase.Get(target);
        if(soc.Supports("LP_CORE"))return "LP_CORE";
        if(soc.Supports("RISCV_COPROC"))return "RISCV";
        return "FSM";
    }

    public static int? FixedLpPin(string target,string kind,string name) => (target,kind,name) switch
    {
        ("esp32p4","LP_UART","TX")=>14,("esp32p4","LP_UART","RX")=>15,
        ("esp32c5" or "esp32c6","LP_UART","TX")=>5,("esp32c5" or "esp32c6","LP_UART","RX")=>4,
        ("esp32p4","LP_I2C","SDA")=>5,("esp32p4","LP_I2C","SCL")=>4,
        ("esp32c5","LP_I2C","SDA")=>2,("esp32c5","LP_I2C","SCL")=>3,
        ("esp32c6","LP_I2C","SDA")=>6,("esp32c6","LP_I2C","SCL")=>7,
        _=>null
    };
}
