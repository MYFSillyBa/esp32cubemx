namespace ESP32CubeMX.Core;

public sealed record PeripheralResourceUsage(string Instance,string Dma,string Interrupt,string Detail);

public static class ResourceAllocation
{
    public static (int Tx,int Rx,int MaximumPairs) GdmaDemand(ProjectConfig project)
    {
        var soc=HardwareDatabase.Get(project.Target);
        int max=soc.Count("GDMA_NUM_GROUPS_MAX")*soc.Count("GDMA_PAIRS_PER_GROUP_MAX"),tx=0,rx=0;
        if(!soc.Supports("GDMA"))return (0,0,0);
        foreach(var p in ConfigValidator.EffectivePeripherals(project))
        {
            int N(string key,int fallback=0)=>ConfigValidator.Number(p,key,fallback);
            switch(p.Kind)
            {
                case "UART" when N("DmaMode")>0:tx++;rx++;break;
                case "SPI" when N("Dma",1)==1:tx++;rx++;break;
                case "ADC" when N("Continuous")==1:rx++;break;
                case "RMTTX" when N("Dma")==1:tx++;break;
                case "RMTRX" when N("Dma")==1:rx++;break;
                case "I2S":if(N("Direction")!=1)tx++;if(N("Direction")!=0)rx++;break;
                case "PARLIO":tx++;break;
            }
        }
        return (tx,rx,max);
    }

    public static IReadOnlyList<PeripheralResourceUsage> Describe(ProjectConfig project)
    {
        var usage=new List<PeripheralResourceUsage>();
        int gpioCount=project.Pins.Count(p=>p.Function=="GPIO_Interrupt");
        if(gpioCount>0)usage.Add(new("GPIO","—",Priority(project.GpioInterruptPriority),$"{gpioCount} 个引脚，共享 GPIO ISR 服务"));
        foreach(var config in ConfigValidator.EffectivePeripherals(project))
        {
            int N(string parameter,int fallback=0)=>ConfigValidator.Number(config,parameter,fallback);
            string dma="—",detail="";
            string irq=config.Kind is "LEDC" or "DAC" or "ULP" or "LP_UART" or "LP_I2C"?"—":config.Parameters.ContainsKey("InterruptPriority")||PeripheralCatalog.Definitions.GetValueOrDefault(config.Kind)?.Parameters.Any(p=>p.Key=="InterruptPriority")==true?Priority(N("InterruptPriority")):"驱动管理";
            switch(config.Kind)
            {
                case "UART" when N("DmaMode")>0:
                    dma=N("DmaMode") switch {1=>"UHCI TX",2=>"UHCI RX",_=>"UHCI TX / RX"};
                    detail=$"驱动分配 1 对通道 · TX {N("DmaMaxTransmit",4096)} B / RX {N("DmaReceiveMemory",8192)} B";
                    irq="UHCI 驱动分配";break;
                case "UART":
                    detail=$"FIFO 缓冲 TX {N("TxBuffer")} B / RX {N("RxBuffer",1024)} B";break;
                case "SPI" when N("Dma",1)==1:dma="TX / RX 自动";detail=$"最大传输 {N("TransferSize",4096)} B";break;
                case "ADC" when N("Continuous")==1:dma="RX";detail=$"数据池 {N("PoolBytes",4096)} B / 帧 {N("FrameBytes",256)} B";break;
                case "RMTTX" when N("Dma")==1:dma="TX";break;
                case "RMTRX" when N("Dma")==1:dma="RX";break;
                case "I2S":dma=N("Direction") switch {0=>"TX",1=>"RX",_=>"TX / RX"};detail=$"{N("DmaDescriptors",6)} 个描述符 × {N("DmaFrames",240)} 帧";break;
                case "SDIO":dma="TX / RX";detail=$"{N("BufferCount",4)} × {N("BufferSize",256)} B 接收缓冲";break;
                case "PARLIO":dma="TX";detail=$"最大传输 {N("TransferSize",4096)} B";break;
                case "Camera" or "MIPI_CSI":dma="RX 驱动管理";break;
                case "LCD" or "MIPI_DSI":dma="TX 驱动管理";break;
                case "Ethernet" or "SDMMC" or "USB" or "USBDevice" or "PPA" or "JpegDecode" or "JpegEncode" or "H264":dma="专用驱动管理";break;
            }
            usage.Add(new(config.Instance,dma,irq,detail));
        }
        return usage;
    }

    private static string Priority(int value)=>value==0?"自动":$"Level {value}";
}
