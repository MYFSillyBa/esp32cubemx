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
        new("UART","通信","异步 UART","uart",[P("BaudRate","波特率",115200,300,5000000),P("DataBits","数据位",8,5,8),P("Parity","校验 (0 无 / 1 偶 / 2 奇)",0,0,2),P("StopBits","停止位",1,1,2),P("RxBuffer","接收缓冲区 (B)",1024,256,65536),P("TxBuffer","发送缓冲区 (B，0 禁用)",0,0,65536),P("Rs485","RS485 半双工",0,0,1)],[S("TX",true),S("RX",false),S("RTS",true,false),S("CTS",false,false)]),
        new("I2C","通信","I²C 主机 / 从机","i2c",[P("Role","角色 (0 主机 / 1 从机)",0,0,1),P("SpeedHz","总线频率 (Hz)",100000,10000,400000),P("DeviceAddress","设备地址",80,8,119),P("GlitchFilter","毛刺滤波周期",7,0,15),P("SlaveBuffer","从机发送缓冲区 (B)",128,16,4096)],[S("SDA",true),S("SCL",true)]),
        new("SPI","通信","SPI 主机 / 从机","spi",[P("Role","角色 (0 主机 / 1 从机)",0,0,1),P("ClockHz","时钟频率 (Hz)",1000000,1000,40000000),P("Mode","SPI 模式",0,0,3),P("QueueSize","事务队列",4,1,64),P("TransferSize","最大传输 (B)",4096,64,65536),P("Dma","自动 DMA (0/1)",1,0,1)],[S("SCLK",true),S("MOSI",true),S("MISO",false),S("CS",true),S("CS1",true,false),S("CS2",true,false),S("CS3",true,false)]),
        new("ADC","模拟","单次 / 连续采样","adc",[P("Attenuation","衰减 (0 / 1 / 2 / 3)",3,0,3),P("Continuous","连续采样 (0/1)",0,0,1),P("SampleRate","采样率 (Hz)",20000,100,2000000),P("Calibration","启用电压校准 (0/1)",0,0,1)],[]),
        new("DAC","模拟","单次电压输出","dac",[P("Value","输出值 (0–255)",0,0,255)],[S("OUT",true)]),
        new("Temperature","模拟","内部温度传感器","tsens",[P("Minimum","温度范围下限 (°C)",-10,-40,100),P("Maximum","温度范围上限 (°C)",80,0,125)],[]),
        new("LEDC","定时与控制","PWM 输出","ledc",[P("FrequencyHz","PWM 频率 (Hz)",1000,1,20000000),P("ResolutionBits","分辨率 (bit)",10,1,20),P("DutyPercent","占空比 (%)",50,0,100),P("TimerIndex","定时器 (-1 自动)",-1,-1,3)],[S("PWM",true)]),
        new("GPTimer","定时与控制","硬件定时器","gptimer",[P("ResolutionHz","计数频率 (Hz)",1000000,1000,40000000),P("PeriodUs","周期 (μs)",1000000,100,1000000000),P("AutoReload","自动重载 (0/1)",1,0,1),P("InterruptPriority","中断优先级 (0 自动)",0,0,3)],[]),
        new("PCNT","定时与控制","脉冲计数器","pcnt",[P("LowLimit","计数下限",-1000,-32768,-1),P("HighLimit","计数上限",1000,1,32767),P("FilterNs","毛刺过滤 (ns，0 禁用)",0,0,10000)],[S("EDGE",false),S("LEVEL",false,false)]),
        new("RMTTX","定时与控制","RMT 发送","rmt",[P("ResolutionHz","分辨率 (Hz)",1000000,1000,40000000),P("QueueSize","发送队列",4,1,64),P("Invert","电平反相 (0/1)",0,0,1)],[S("OUT",true)]),
        new("RMTRX","定时与控制","RMT 接收","rmt",[P("ResolutionHz","分辨率 (Hz)",1000000,1000,40000000),P("Invert","电平反相 (0/1)",0,0,1)],[S("IN",false)]),
        new("MCPWM","定时与控制","PWM / 互补输出","mcpwm",[P("FrequencyHz","PWM 频率 (Hz)",1000,20,100000),P("DutyPercent","占空比 (%)",50,1,99),P("Complementary","互补输出 (0/1)",0,0,1),P("DeadTimeTicks","死区时间 (μs)",1,0,1000)],[S("PWM",true),S("PWM_B",true,false)]),
        new("SDM","定时与控制","Sigma-Delta 输出","sdm",[P("SampleRateHz","调制频率 (Hz)",1000000,1000,10000000),P("Duty","密度 (-128–127)",0,-128,127)],[S("OUT",true)]),
        new("I2S","通信","标准 I²S 收发","i2s",[P("Direction","方向 (0 TX / 1 RX / 2 全双工)",0,0,2),P("SampleRate","采样率 (Hz)",44100,8000,192000),P("Bits","数据位宽 (16/24/32)",16,16,32)],[S("BCLK",true),S("WS",true),S("DOUT",true),S("DIN",false,false),S("MCLK",true,false)]),
        new("EspTimer","系统","软件周期定时器","esp_timer",[P("PeriodUs","周期 (μs)",1000000,50,1000000000)],[]),
        new("TWAI","通信","CAN / CAN FD","twai",[P("BitRate","仲裁比特率 (kbit/s)",500,25,1000),P("DataRate","FD 数据比特率 (kbit/s，0 CAN 2.0)",0,0,8000),P("ListenOnly","只听模式 (0/1)",0,0,1)],[S("TX",true),S("RX",false)],true,"5.5"),
        new("Touch","模拟","电容触摸感应","touch_sens",[P("Threshold","触发阈值",1000,1,65535)],[],true,"5.5"),
        new("AnalogComparator","模拟","模拟比较器","ana_cmpr",[],[],false),
        new("SDMMC","通信","SD/MMC 主机","sdmmc",[P("Width","数据宽度 (1/4)",1,1,4),P("ClockKHz","最高总线频率 (kHz)",20000,400,40000)],[S("CLK",true),S("CMD",true),S("D0",true),S("D1",true,false),S("D2",true,false),S("D3",true,false),S("CD",false,false),S("WP",false,false)]),
        new("SDIO","通信","SDIO 从机","sdio",[],[],false),
        new("USB","通信","USB Host","usb",[P("Priority","事件任务优先级",5,1,24),P("StackSize","事件任务栈 (B)",4096,2048,16384)],[]),
        new("USBSerialJTAG","系统","USB Serial/JTAG","usb_serial_jtag",[P("RxBuffer","接收缓冲区 (B)",256,64,16384),P("TxBuffer","发送缓冲区 (B)",256,64,16384)],[]),
        new("Ethernet","通信","以太网 MAC","esp_eth",[],[],false),
        new("PARLIO","通信","并行发送","parlio",[P("Width","数据宽度 (1/2/4/8/16)",1,1,16),P("ClockHz","输出频率 (Hz)",1000000,1000,40000000),P("QueueSize","事务队列",4,1,64),P("TransferSize","最大传输 (B)",4096,64,65536)],[S("CLK",true),S("D0",true),.. Enumerable.Range(1,15).Select(n=>S("D"+n,true,false)),S("VALID",true,false)]),
        new("ETM","系统","GPIO 事件 → GPIO 动作","etm",[P("Edge","输入边沿 (1 上升 / 2 下降 / 3 双边)",1,1,3),P("Action","输出动作 (1 置位 / 2 清零 / 3 翻转)",3,1,3)],[S("IN",false),S("OUT",true)],true,"5.2"),
        new("DMA","系统","通用 DMA","gdma",[],[],false),
        new("ULP","系统","低功耗协处理器","ulp",[],[],false),
        new("LCD","多媒体","RGB565 并行显示","esp_lcd",[P("Width","水平分辨率",320,16,1920),P("Height","垂直分辨率",240,16,1080),P("PixelClock","像素时钟 (Hz)",8000000,1000000,40000000),P("Hsync","HSYNC 脉冲",10,1,255),P("Hbp","水平后沿",20,1,511),P("Hfp","水平前沿",10,1,511),P("Vsync","VSYNC 脉冲",2,1,255),P("Vbp","垂直后沿",8,1,255),P("Vfp","垂直前沿",4,1,255),P("PclkNeg","下降沿输出 (0/1)",0,0,1),P("Psram","PSRAM 帧缓冲 (0/1)",0,0,1)],[S("PCLK",true),S("HSYNC",true),S("VSYNC",true),S("DE",true),..Enumerable.Range(0,16).Select(n=>S("D"+n,true)),S("DISP",true,false)],true,"5.3"),
        new("Camera","多媒体","摄像头接口","esp_driver_cam",[],[],false),
        new("MIPI_DSI","多媒体","MIPI DSI","esp_lcd",[],[],false),
        new("MIPI_CSI","多媒体","MIPI CSI","esp_driver_cam",[],[],false),
        new("ISP","多媒体","图像信号处理","esp_driver_isp",[],[],false),
        new("PPA","多媒体","像素处理","esp_driver_ppa",[P("Operation","操作 (0 缩放旋转 / 1 混合 / 2 填充)",0,0,2),P("QueueSize","最大挂起事务",1,1,16)],[],true,"5.3"),
        new("JpegDecode","多媒体","JPEG 硬件解码","esp_driver_jpeg",[P("TimeoutMs","超时 (ms)",100,1,10000),P("InterruptPriority","中断优先级 (0 自动)",0,0,3)],[],true,"5.3"),
        new("JpegEncode","多媒体","JPEG 硬件编码","esp_driver_jpeg",[P("TimeoutMs","超时 (ms)",100,1,10000),P("InterruptPriority","中断优先级 (0 自动)",0,0,3)],[],true,"5.3"),
        new("H264","多媒体","H.264 编码","esp_h264",[],[],false),
        new("LP_UART","低功耗","LP UART","lp_core",[],[],false),
        new("LP_I2C","低功耗","LP I2C","lp_core",[],[],false),
        new("IEEE802154","无线","IEEE 802.15.4 原生收发器","ieee802154",[P("Channel","信道",15,11,26),P("PanId","PAN ID",4660,0,65535),P("ShortAddress","短地址",1,0,65535)],[]),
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
            ["EspTimer"]=1, ["Touch"]=Available("TOUCH_SENSOR"), ["AnalogComparator"]=Available("ANA_CMPR"),
            ["SDMMC"]=Available("SDMMC_HOST"), ["SDIO"]=Available("SDIO_SLAVE"), ["USB"]=Available("USB_OTG"), ["USBSerialJTAG"]=Available("USB_SERIAL_JTAG"),
            ["Ethernet"]=Available("EMAC"), ["PARLIO"]=Available("PARLIO"), ["ETM"]=Available("ETM"), ["DMA"]=Available("GDMA"), ["ULP"]=Available("ULP"),
            ["LCD"]=Available("LCDCAM"), ["Camera"]=Available("LCDCAM_CAM"), ["MIPI_DSI"]=Available("MIPI_DSI"), ["MIPI_CSI"]=Available("MIPI_CSI"),
            ["ISP"]=Available("ISP"), ["PPA"]=Available("PPA"), ["JpegDecode"]=Available("JPEG_DECODE"), ["JpegEncode"]=Available("JPEG_ENCODE"), ["H264"]=Available("H264"), ["LP_UART"]=Math.Max(Available("LP_UART"),Available("ULP_LP_UART")), ["LP_I2C"]=Available("LP_I2C"), ["IEEE802154"]=Available("IEEE802154")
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
    public static bool CanGenerate(string target, string kind, IdfVersionProfile profile)
    {
        if (!Definitions.TryGetValue(kind,out var definition) || !definition.CanGenerate || !Instances(target).ContainsKey(kind)) return false;
        if (profile.Numeric < Version.Parse(definition.MinimumSdk + ".0")) return false;
        if (kind is "RMTTX" or "RMTRX" && HardwareDatabase.Get(target).Count("RMT_MEM_WORDS_PER_CHANNEL")==0) return false;
        if(kind=="Touch"&&HardwareDatabase.Get(target).Touch.Length==0)return false;
        if(kind=="SDMMC"&&target!="esp32"&&HardwareDatabase.Get(target).Count("SDMMC_USE_GPIO_MATRIX")==0)return false;
        if(kind=="USB"&&profile.IsSixOrNewer)return false;
        if(kind=="ETM"&&HardwareDatabase.Get(target).Count("GPIO_SUPPORT_ETM")==0)return false;
        if(kind=="LCD"&&!HardwareDatabase.Get(target).Supports("LCD_RGB"))return false;
        return true;
    }
}
