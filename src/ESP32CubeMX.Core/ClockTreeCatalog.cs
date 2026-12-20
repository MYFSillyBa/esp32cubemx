using System.Globalization;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public sealed class ClockTreeMetadata
{
    public string Source {get;init;}="";
    public Dictionary<string,double> OscillatorHz {get;init;}=[];
    public Dictionary<string,string> Assignments {get;init;}=[];
    public string[] RtcChoices {get;init;}=[];
}

public sealed record ClockNode(string Name,double? Hertz,string Parent,string Relation,bool Approximate=false)
{
    public string Rate=>ClockTreeCatalog.FormatFrequency(Hertz,Approximate);
}
public sealed record ClockBranch(PeripheralConfig Peripheral,bool Enabled,string[] Choices,string Selected,string Source,
    double? SourceHz,string Rate,string Divider);

public sealed class ClockTreeModel
{
    public required ClockNode Cpu {get;init;}
    public required ClockNode Rtc {get;init;}
    public required IReadOnlyDictionary<string,ClockNode> Sources {get;init;}
    public required IReadOnlyList<ClockBranch> Branches {get;init;}
    public required string RtcChoice {get;init;}
    public required string[] RtcChoices {get;init;}
    public required string[] XtalChoices {get;init;}
    public required string XtalChoice {get;init;}
}

public static class ClockTreeCatalog
{
    public const string Automatic="SDK 自动";
    private const string RtcPrefix="CONFIG_RTC_CLK_SRC_",XtalPrefix="CONFIG_XTAL_FREQ_";
    private static readonly Regex Assignment=new(@"\b([A-Z][A-Z0-9_]+)(?:\s+__attribute__\(\(deprecated\)\))?\s*=\s*([A-Z][A-Z0-9_]+)\b");

    public static ClockTreeMetadata Metadata(ProjectConfig project)
    {
        var embedded=HardwareDatabase.ClockTrees[project.Target];
        string header=Path.Combine(project.SdkPath??"","components","soc",project.Target,"include","soc","clk_tree_defs.h");
        if(project.Framework!=ProjectFrameworks.EspIdf||string.IsNullOrWhiteSpace(project.SdkPath)||!File.Exists(header))return embedded;
        try
        {
            string clean=Regex.Replace(File.ReadAllText(header),@"/\*[\s\S]*?\*/|//[^\r\n]*","");
            var aliases=Assignment.Matches(clean).GroupBy(m=>m.Groups[1].Value).ToDictionary(g=>g.Key,g=>g.Last().Groups[2].Value);
            var rates=Regex.Matches(clean,@"(?m)^\s*#define\s+SOC_CLK_(RC_FAST|RC_SLOW|RC32K|XTAL32K)_FREQ_APPROX\s+(\d+)\b")
                .ToDictionary(m=>m.Groups[1].Value,m=>double.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture));
            string rtcPath=Path.Combine(project.SdkPath,"components","esp_hw_support","port",project.Target,"Kconfig.rtc");
            string[] choices=File.Exists(rtcPath)?Regex.Matches(File.ReadAllText(rtcPath),@"(?m)^\s*config\s+(RTC_CLK_SRC_[A-Z0-9_]+)\s*\r?$").Select(m=>m.Groups[1].Value).Where(IsRtcSource).ToArray():embedded.RtcChoices;
            return new(){Source=SdkRunner.ReadVersion(project.SdkPath)??embedded.Source,Assignments=aliases,OscillatorHz=rates,RtcChoices=choices};
        }
        catch(IOException){return embedded;}
        catch(UnauthorizedAccessException){return embedded;}
    }

    private static bool IsRtcSource(string name)=>!name.Contains("USE_DANGEROUS",StringComparison.Ordinal)&&!name.EndsWith("_ALLOWED",StringComparison.Ordinal);
    public static string[] RtcChoices(ProjectConfig project,ClockTreeMetadata? data=null)=>[Automatic,..(data??Metadata(project)).RtcChoices.Where(IsRtcSource).Select(c=>"CONFIG_"+c).Distinct()];
    public static string[] XtalChoices(ProjectConfig p)
    {
        // ESP-IDF exposes user-selectable crystal frequencies on ESP32/ESP32-C2. C5 uses hardware auto detection.
        int[] frequencies=p.Target is "esp32" or "esp32c2"?[26,40]:[];
        return [Automatic,..frequencies.Select(f=>XtalPrefix+f)];
    }
    public static string SelectedRtc(ProjectConfig project)=>project.Pins.Any(p=>DedicatedPinFunctions.IsCrystal(p.Function))?RtcPrefix+"EXT_CRYS":
        project.Kconfig.FirstOrDefault(p=>p.Key.StartsWith(RtcPrefix)&&IsRtcSource(p.Key)&&p.Value=="y").Key??Automatic;
    public static string SelectedXtal(ProjectConfig project)=>project.Kconfig.FirstOrDefault(p=>p.Key.StartsWith(XtalPrefix)&&p.Value=="y"&&p.Key!=XtalPrefix+"AUTO").Key??Automatic;

    public static bool TrySelectRtc(ProjectConfig project,string choice,out string error)
    {
        error="";
        if(!RtcChoices(project).Contains(choice)){error="当前 SDK 不支持该 RTC 时钟源。";return false;}
        bool crystal=choice==RtcPrefix+"EXT_CRYS";
        if(!crystal&&project.Pins.Any(p=>DedicatedPinFunctions.IsCrystal(p.Function))){error="原理图已配置外部晶振。请先解除晶振的两个专用引脚，再切换 RTC 时钟源。";return false;}
        if(crystal&&DedicatedPinFunctions.CrystalPair(project.Target) is { } pair)
        {
            var required=new[]{(pair.Positive,DedicatedPinFunctions.CrystalPlus),(pair.Negative,DedicatedPinFunctions.CrystalMinus)};
            if(required.Any(s=>!PackageCatalog.IsExposed(project,s.Item1)||!ChipCatalog.Get(project.Target).Pins.Any(p=>p.Number==s.Item1&&p.Functions.Contains(s.Item2))||project.Pins.Any(p=>p.Pin==s.Item1&&p.Function!=s.Item2)))
            {error="外部晶振专用 GPIO 尚未引出或已被其他功能占用。";return false;}
            foreach(var signal in required.Where(s=>project.Pins.All(p=>p.Pin!=s.Item1)))project.Pins.Add(new(){Pin=signal.Item1,Function=signal.Item2,Label=signal.Item2});
        }
        if(crystal&&DedicatedPinFunctions.CrystalPair(project.Target) is null){error="当前芯片的晶振专用焊盘资料尚未核实。";return false;}
        if(choice==RtcPrefix+"EXT_OSC"&&DedicatedPinFunctions.CrystalPair(project.Target) is { } osc&&project.Pins.Any(p=>p.Pin==osc.Positive))
        {error="外部低速时钟输入焊盘已被占用。";return false;}
        foreach(var key in project.Kconfig.Keys.Where(k=>k.StartsWith(RtcPrefix)&&IsRtcSource(k)).ToArray())project.Kconfig.Remove(key);
        if(choice!=Automatic)project.Kconfig[choice]="y";
        return true;
    }

    public static bool TrySelectXtal(ProjectConfig project,string choice,out string error)
    {
        error="";
        if(!XtalChoices(project).Contains(choice)){error="此芯片不支持通过 SDK 切换主晶振规格。";return false;}
        if(project.Target=="esp32c2"&&choice==XtalPrefix+"26"&&project.CpuFrequencyMHz==40)
        {error="26 MHz 晶振不能生成当前选择的 40 MHz CPU 时钟，请先选择 80 MHz 或 120 MHz。";return false;}
        foreach(var key in project.Kconfig.Keys.Where(k=>k.StartsWith(XtalPrefix)).ToArray())project.Kconfig.Remove(key);
        if(choice!=Automatic)project.Kconfig[choice]="y";
        return true;
    }

    public static ClockTreeModel Describe(ProjectConfig p,bool includeDisabled=false)
    {
        var soc=HardwareDatabase.Get(p.Target);var meta=Metadata(p);var sources=new Dictionary<string,ClockNode>(StringComparer.Ordinal);
        string xtalChoice=SelectedXtal(p),rtcChoice=SelectedRtc(p);
        double? xtal=xtalChoice==XtalPrefix+"26"?26e6:xtalChoice==XtalPrefix+"40"?40e6:
            soc.Count("XTAL_SUPPORT_32M")>0?32e6:p.Target is "esp32" or "esp32c2" or "esp32c5"?null:40e6;
        void Add(string name,double? hz,string parent="",string relation="",bool approx=false)=>sources[name]=new(name,hz,parent,relation,approx);
        Add("XTAL",xtal,"",xtal.HasValue?"主晶振":"SDK / 硬件检测");
        foreach(var oscillator in meta.OscillatorHz)Add(oscillator.Key,oscillator.Value,"",oscillator.Key=="XTAL32K"?"外部晶振 / 时钟":"内部振荡器",oscillator.Key!="XTAL32K");
        double? pll=p.Target switch{"esp32"=>p.CpuFrequencyMHz==240?480e6:320e6,"esp32s2" or "esp32s3" or "esp32c2" or "esp32c3" or "esp32c6"=>480e6,
            "esp32c5" or "esp32c61" or "esp32p4" or "esp32s31"=>480e6,"esp32h2" or "esp32h4" or "esp32h21"=>96e6,_=>null};
        string pllName=p.Target is "esp32c5" or "esp32c61" or "esp32p4"?"SPLL":p.Target=="esp32s31"?"BBPLL":"PLL";
        if(p.Target=="esp32s31")pll=null; // BBPLL output depends on the SDK configuration.
        Add(pllName,pll,"XTAL",Ratio(xtal,pll,true));
        if(p.Target is "esp32p4" or "esp32s31")Add("CPLL",p.CpuFrequencyMHz*1e6,"XTAL",Ratio(xtal,p.CpuFrequencyMHz*1e6,true));
        if(p.Target is "esp32h2" or "esp32h21")Add("FLASH_PLL",64e6,"XTAL",Ratio(xtal,64e6,true));
        foreach(string root in soc.ClockSources.Where(s=>s!="INVALID"&&!sources.ContainsKey(s)))
        {
            var m=Regex.Match(root,@"^(PLL|REF|XTAL_X2)_F(\d+)M$");
            if(m.Success&&double.TryParse(m.Groups[2].Value,out double mhz))
            {string parent=m.Groups[1].Value=="XTAL_X2"?"XTAL":m.Groups[1].Value=="PLL"?pllName:"";Add(root,mhz*1e6,parent,parent==pllName?Ratio(pll,mhz*1e6):parent=="XTAL"?Ratio(xtal,mhz*1e6,true):"固定频率");}
            else if(root=="PLL_D2")Add(root,pll/2,pllName,"÷ 2");
            else if(root=="XTAL_D2")Add(root,xtal/2,"XTAL","÷ 2");
            else if(root=="RC_FAST_D256"&&sources.TryGetValue("RC_FAST",out var rc))Add(root,rc.Hertz/256,"RC_FAST","÷ 256",true);
            else if(root=="REF_TICK")Add(root,1e6,"APB","SDK 分频");
            else Add(root,null,"","SDK / 驱动管理");
        }
        string cpuSource=p.Target switch{"esp32p4" or "esp32s31"=>"CPLL","esp32c5"=>p.CpuFrequencyMHz==240?"PLL_F240M":"PLL_F160M",
            "esp32c61"=>"PLL_F160M","esp32c2" when p.CpuFrequencyMHz==40=>"XTAL","esp32h2" or "esp32h21" when p.CpuFrequencyMHz==64=>"FLASH_PLL",_=>pllName};
        double cpuHz=p.CpuFrequencyMHz*1e6;
        if(!sources.ContainsKey(cpuSource))Add(cpuSource,null,"XTAL","SDK 管理");
        Add("CPU",cpuHz,cpuSource,Ratio(sources[cpuSource].Hertz,cpuHz));
        if(p.Target is "esp32" or "esp32s2" or "esp32s3" or "esp32c3")Add("APB",80e6,pllName,Ratio(pll,80e6));
        else if(p.Target=="esp32c2")Add("APB",40e6,cpuSource,Ratio(sources[cpuSource].Hertz,40e6));
        else if(p.Target=="esp32p4"&&p.CpuFrequencyMHz==400)
        {Add("MEM",200e6,"CPU","÷ 2");Add("SYS",200e6,"MEM","÷ 1");Add("APB",100e6,"SYS","÷ 2");}
        else if(p.Target is "esp32c5" or "esp32c61") {Add("AHB",40e6,cpuSource,Ratio(sources[cpuSource].Hertz,40e6));Add("APB",null,"AHB","SDK 分频");}
        else if(p.Target=="esp32h2") {double ahb=p.CpuFrequencyMHz==48?24e6:32e6;Add("AHB",ahb,cpuSource,Ratio(sources[cpuSource].Hertz,ahb));Add("APB",null,"AHB","SDK 分频");}
        else Add("APB",null,"CPU","SDK 分频");
        string rtcSource=rtcChoice switch{RtcPrefix+"EXT_CRYS" or RtcPrefix+"EXT_OSC"=>"XTAL32K",RtcPrefix+"INT_8MD256"=>"RC_FAST_D256",RtcPrefix+"INT_RC32K"=>"RC32K",_=>"RC_SLOW"};
        if(!sources.ContainsKey(rtcSource))Add(rtcSource,null,"","SDK 管理");
        Add("RTC_SLOW",sources[rtcSource].Hertz,rtcSource,"÷ 1",sources[rtcSource].Approximate);
        string fast=ResolveAlias(meta,"SOC_RTC_FAST_CLK_SRC_DEFAULT").Replace("SOC_RTC_FAST_CLK_SRC_","");
        if(fast.StartsWith("SOC_MOD_CLK_"))fast=fast[12..];
        if(fast is "XTAL_D2" or "XTAL_D4"&&!sources.ContainsKey(fast))Add(fast,xtal/(fast.EndsWith('2')?2:4),"XTAL",fast.EndsWith('2')?"÷ 2":"÷ 4");
        if(sources.TryGetValue(fast,out var fastClock))Add("RTC_FAST",fastClock.Hertz,fast,"÷ 1",fastClock.Approximate);
        var enabled=ConfigValidator.EffectivePeripherals(p).ToDictionary(c=>c.Instance);
        var entries=enabled.Values.ToList();
        if(includeDisabled)foreach(var kind in PeripheralCatalog.Instances(p.Target).Keys)
            if(ClockCatalog.Options(p,kind).Count>0||kind is "ADC" or "USB" or "USBDevice" or "USBSerialJTAG")
                foreach(string instance in PeripheralCatalog.Names(p.Target,kind).Where(i=>!enabled.ContainsKey(i)))entries.Add(new(){Kind=kind,Instance=instance});
        var branches=new List<ClockBranch>();
        foreach(var peripheral in entries.OrderBy(x=>x.Instance,StringComparer.Ordinal))
        {
            string[] choices=peripheral.Kind=="SPI"&&ConfigValidator.Number(peripheral,"Role",0)==1?[]:ClockCatalog.Options(p,peripheral.Kind).Where(c=>!c.EndsWith("_DEFAULT")&&c!="LEDC_AUTO_CLK").ToArray();
            string selected=peripheral.ClockSource.Length>0&&choices.Contains(peripheral.ClockSource)?peripheral.ClockSource:Automatic;
            string source=SourceOf(meta,peripheral,selected);
            double? hz=sources.GetValueOrDefault(source)?.Hertz;
            int N(string key,int fallback)=>ConfigValidator.Number(peripheral,key,fallback);
            (double? rate,string text)=peripheral.Kind switch
            {
                "UART"=>((double?)N("BaudRate",115200),$"{N("BaudRate",115200)} baud"),"I2C"=>((double?)N("SpeedHz",100000),FormatFrequency(N("SpeedHz",100000))),
                "SPI" when N("Role",0)==1=>((double?)null,"外部 SCLK"),"SPI"=>((double?)N("ClockHz",1000000),FormatFrequency(N("ClockHz",1000000))),
                "I2S"=>((double?)N("SampleRate",44100),FormatFrequency(N("SampleRate",44100))+" 采样"),
                "LEDC" or "MCPWM"=>((double?)N("FrequencyHz",1000),FormatFrequency(N("FrequencyHz",1000))+" PWM"),
                "GPTimer" or "RMTTX" or "RMTRX"=>((double?)N("ResolutionHz",1000000),FormatFrequency(N("ResolutionHz",1000000))),
                "ADC" when N("Continuous",0)==1=>((double?)N("SampleRate",20000),FormatFrequency(N("SampleRate",20000))+" 采样"),
                "ADC"=>((double?)null,"单次采样"),"USB" or "USBDevice" or "USBSerialJTAG"=>((double?)null,"USB PHY / 驱动"),
                "PARLIO" or "ISP"=>((double?)N("ClockHz",1000000),FormatFrequency(N("ClockHz",1000000))),
                "Camera"=>((double?)N("XclkHz",20000000),FormatFrequency(N("XclkHz",20000000))),
                _=>((double?)null,"驱动管理")
            };
            string divider=enabled.ContainsKey(peripheral.Instance)?peripheral.Kind is "GPTimer" or "RMTTX" or "RMTRX"&&hz is not null&&rate is not null?Ratio(hz,rate):"驱动分频":"未启用";
            branches.Add(new(peripheral,enabled.ContainsKey(peripheral.Instance),choices,selected,source,hz,text,divider));
        }
        return new(){Cpu=sources["CPU"],Rtc=sources["RTC_SLOW"],Sources=sources,Branches=branches,RtcChoice=rtcChoice,RtcChoices=RtcChoices(p,meta),XtalChoice=xtalChoice,XtalChoices=XtalChoices(p)};
    }

    private static string ResolveAlias(ClockTreeMetadata meta,string symbol)
    {
        var seen=new HashSet<string>();
        while(seen.Add(symbol)&&meta.Assignments.TryGetValue(symbol,out var next)&&!next.StartsWith("SOC_MOD_CLK_"))symbol=next;
        return meta.Assignments.GetValueOrDefault(symbol,symbol);
    }

    private static string SourceOf(ClockTreeMetadata data,PeripheralConfig peripheral,string selected)
    {
        if(peripheral.Kind=="SPI"&&ConfigValidator.Number(peripheral,"Role",0)==1)return "外部 SCLK";
        if(selected==Automatic)
        {
            string prefix=peripheral.Kind switch{"UART"=>"UART_SCLK_","MCPWM"=>"MCPWM_TIMER_CLK_SRC_","RMTTX" or "RMTRX"=>"RMT_CLK_SRC_","Temperature"=>"TEMPERATURE_SENSOR_CLK_SRC_","AnalogComparator"=>"ANA_CMPR_CLK_SRC_","Camera"=>"CAM_CLK_SRC_",_=>peripheral.Kind.ToUpperInvariant()+"_CLK_SRC_"};
            if(peripheral.Kind=="LEDC")return Automatic;
            selected=prefix+"DEFAULT";
        }
        string source=ResolveAlias(data,selected);
        return source.StartsWith("SOC_MOD_CLK_")?source[12..]:source.EndsWith("_EXTERNAL")?"外部时钟":Automatic;
    }

    public static string FormatFrequency(double? hz,bool approximate=false)
    {
        if(!hz.HasValue)return "自动 / 待测";
        double value=hz.Value;string units="Hz";
        if(value>=1e6){value/=1e6;units="MHz";}else if(value>=1e3){value/=1e3;units="kHz";}
        return (approximate?"≈ ":"")+value.ToString("0.###",CultureInfo.InvariantCulture)+" "+units;
    }
    private static string Ratio(double? input,double? output,bool multiplier=false)
    {
        if(input is not >0||output is not >0)return "SDK 分频";
        double ratio=multiplier?output.Value/input.Value:input.Value/output.Value;
        return (multiplier?"× ":"÷ ")+ratio.ToString("0.###",CultureInfo.InvariantCulture);
    }
}
