using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public enum PinRouteKind { Gpio, Native, Matrix, Fixed, Unknown, Invalid }

public sealed record PinRoute(PinRouteKind Kind, string Label, string Detail);

public static class PinRouting
{
    public static PinRoute Describe(ProjectConfig project, int gpio, string signal)
    {
        var route=Single(project,gpio,signal);
        if(route.Kind==PinRouteKind.Native && signal.StartsWith("SPI",StringComparison.Ordinal))
        {
            string instance=signal.Split('_')[0];
            if(project.Pins.Any(p=>p.Pin!=gpio && p.Function.StartsWith(instance+"_") &&
                (p.Function[(instance.Length+1)..] is "MOSI" or "MISO" or "SCLK") && Single(project,p.Pin,p.Function).Kind!=PinRouteKind.Native))
                return new(PinRouteKind.Matrix,"GPIO Matrix","SPI 总线存在非原生数据/时钟引脚，驱动将使用 Matrix。" );
        }
        return route;
    }

    public static bool NativeAvailable(ProjectConfig project,int gpio,string signal)=>Single(project,gpio,signal).Kind==PinRouteKind.Native;

    private static PinRoute Single(ProjectConfig project,int gpio,string signal)
    {
        var pin=ChipCatalog.Get(project.Target).Pins.FirstOrDefault(p=>p.Number==gpio);
        if(pin is null||pin.Reserved||!pin.Functions.Contains(signal)||!PackageCatalog.IsExposed(project,gpio)||ConfigValidator.IsMemoryReserved(project,gpio))
            return new(PinRouteKind.Invalid,"冲突","当前封装、引脚能力或存储限制不允许此信号。");
        var soc=HardwareDatabase.Get(project.Target);
        if(DedicatedPinFunctions.IsDedicated(signal)||soc.FixedSignals.ContainsKey(signal)||signal.StartsWith("ADC")||signal.StartsWith("DAC")||signal.StartsWith("Touch")||signal.StartsWith("GPIO_RTC_"))
            return new(PinRouteKind.Fixed,"专用/固定","由芯片硬件固定映射，仅可在对应焊盘使用。");
        if(signal.StartsWith("GPIO_"))return new(PinRouteKind.Gpio,"GPIO","普通数字 GPIO 功能。");
        var aliases=Aliases(project.Target,signal);
        var pads=soc.IoMux.Keys.Where(k=>Regex.IsMatch(k,$@"_GPIO{gpio}(?:_0)?$")).Select(k=>k[..k.LastIndexOf("_GPIO",StringComparison.Ordinal)])
            .Concat(PackageCatalog.ForProject(project).Pins.Where(p=>p.Gpio==gpio).Select(p=>"FUNC_"+p.Name)).Append("FUNC_GPIO"+gpio).Distinct().ToArray();
        string? native=soc.IoMux.Keys.FirstOrDefault(k=>pads.Any(p=>aliases.Any(a=>k==p+"_"+a||k==p+"_"+a+"_PAD")));
        if(native is not null)return new(PinRouteKind.Native,"IO MUX",$"原生路由可用：{native}。实际路由由 ESP-IDF 驱动决定。");
        var matrix=soc.Matrix.Where(k=>aliases.Any(a=>k.Key==a+"_IN_IDX"||k.Key==a+"_OUT_IDX"||k.Key==a+"_PAD_IN_IDX"||k.Key==a+"_PAD_OUT_IDX" )).ToArray();
        if(matrix.Length>0)return new(PinRouteKind.Matrix,"GPIO Matrix",string.Join(" / ",matrix.Select(m=>$"{m.Key} = {m.Value}")));
        return new(PinRouteKind.Unknown,"驱动路由","当前数据库未匹配此信号的路由索引，请核对芯片资料。" );
    }

    private static string[] Aliases(string target,string signal)
    {
        var m=Regex.Match(signal,@"^(.+?)(\d+)_(.+)$");
        if(!m.Success)return [signal];
        string kind=m.Groups[1].Value,n=m.Groups[2].Value,s=m.Groups[3].Value;
        string spi=target=="esp32"?(n=="2"?"HSPI":"VSPI"):n=="2"?"FSPI":"SPI"+n+"_";
        return kind switch
        {
            "UART"=>[$"U{n}{s}D",$"U{n}{s}",$"UART{n}_{s}D",signal],
            "I2C"=>[$"I2CEXT{n}_{s}",signal],
            "SPI"=>[spi+(s switch{"SCLK"=>"CLK","MOSI"=>"D","MISO"=>"Q","CS"=>"CS0",_=>s}),signal],
            "I2S"=>s switch{"BCLK"=>[$"I2S{n}O_BCK",$"I2S{n}I_BCK",signal],"WS"=>[$"I2S{n}O_WS",$"I2S{n}I_WS",signal],"DOUT"=>[$"I2S{n}O_SD",signal],"DIN"=>[$"I2S{n}I_SD",signal],_=>[signal]},
            "LEDC"=>[$"LEDC_LS_SIG{n}",$"LEDC_HS_SIG{n}",$"LEDC_LS_SIG_OUT{n}",signal],
            "RMTTX"=>[$"RMT_SIG_OUT{n}",signal],
            "RMTRX"=>[$"RMT_SIG_IN{n}",signal],
            "TWAI"=>[$"TWAI{n}_{s}",$"TWAI_{s}",$"CAN_{s}",signal],
            _=>[signal]
        };
    }
}
