using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public static partial class Stm32NativeProjectGenerator
{
    private sealed record PinUse(string Pad,string Signal,string Port,int Bit,string Mode,string Pull,string Speed,string Initial,string Label,int? Af);
    private sealed record UartUse(string Instance,int Baud,string Word,string Stop,string Parity,string Mode,string OverSampling,string Handle);
    private sealed record ClockPlan(string Code,long Hse,long Lse,long Sys,long Hclk,long Apb1,long Apb2,int TickPriority,long Lsi,int HseTimeout,int LseTimeout,int VddMv,long Apb4,double PllQHz);
    private sealed record Model(ClockPlan Clock,PinUse[] Pins,UartUse[] Uarts,BasicBusUse[] Buses,IReadOnlySet<string> Modules, bool F1SwdOnly, bool F1NoDebug, bool G4DisableDeadBattery);

    private static Model ReadModel(Spec spec,Stm32OfficialDevice device,IReadOnlyDictionary<string,string> values,string ioc)
    {
        var pins=new List<PinUse>();
        bool f1=spec.Family=="F1";
        var active=Stm32IocDocument.ActivePins(ioc);
        // SYS-STM32F10x_sys_v1_0 defines No_Debug as the exact VS_ND virtual
        // signal / NoJTAGConfig. Honor this mode, not physically unrelated pins.
        bool f1NoDebug=f1 &&
            active.TryGetValue("VP_SYS_VS_ND",out var noDebugSignal) &&
            noDebugSignal=="SYS_VS_ND" && Read(values,"VP_SYS_VS_ND.Mode")=="No_Debug";
        if(f1NoDebug && active.Any(p=>!p.Key.StartsWith("VP_",StringComparison.Ordinal)&&
            (p.Value.StartsWith("SYS_",StringComparison.Ordinal)||p.Value.StartsWith("DEBUG_",StringComparison.Ordinal))&&
            new[]{"SWDIO","SWCLK","JTMS","JTCK","JTDI","JTDO","NJTRST","TRACESWO"}.Any(v=>p.Value.Contains(v,StringComparison.OrdinalIgnoreCase))))
            throw Bad("F1 SYS No Debug conflicts with allocated physical JTAG/SWD/trace pins.");
        bool defaultH7Memory=spec.Family=="H7" &&
            active.TryGetValue("VP_MEMORYMAP_VS_MEMORYMAP",out string? memorySignal) &&
            memorySignal=="MEMORYMAP_VS_MEMORYMAP" &&
            Read(values,"VP_MEMORYMAP_VS_MEMORYMAP.Mode")=="CurAppReg";
        if(spec.Family=="H7" && (values.Any(p=>
            (p.Key.StartsWith("MEMORYMAP.",StringComparison.OrdinalIgnoreCase)||
             p.Key.StartsWith("CORTEX_M7.",StringComparison.OrdinalIgnoreCase))&&!string.IsNullOrWhiteSpace(p.Value)) ||
            values.Any(p=>p.Key.StartsWith("VP_MEMORYMAP_VS_MEMORYMAP.",StringComparison.OrdinalIgnoreCase) &&
                p.Key is not ("VP_MEMORYMAP_VS_MEMORYMAP.Mode" or "VP_MEMORYMAP_VS_MEMORYMAP.Signal" or "VP_MEMORYMAP_VS_MEMORYMAP.Locked") &&
                !string.IsNullOrWhiteSpace(p.Value))))
            throw Bad("Custom Cortex-M7 or MEMORYMAP/MPU/cache settings are not implemented by the standalone linker profile.");
        bool g4NoBattery=spec.Family=="G4" &&
            active.TryGetValue("VP_SYS_VS_DBSignals",out var batterySignal) &&
            batterySignal=="SYS_VS_DBSignals" &&
            Read(values,"VP_SYS_VS_DBSignals.Mode")=="DisableDeadBatterySignals";
        foreach(var (pad,signal) in active)
        {
            var sig=signal.Trim();
            if(pad=="VP_SYS_VS_DBSignals"||sig=="SYS_VS_DBSignals")
            {
                if(g4NoBattery&&pad=="VP_SYS_VS_DBSignals"&&sig=="SYS_VS_DBSignals")continue;
                throw Bad("Unsupported or inconsistent UCPD dead-battery virtual resource.");
            }
            if(pad=="VP_SYS_VS_ND"||sig=="SYS_VS_ND")
            {
                if(f1NoDebug&&pad=="VP_SYS_VS_ND"&&sig=="SYS_VS_ND")continue;
                throw Bad("Unsupported or inconsistent No Debug virtual resource.");
            }
            if(pad=="VP_MEMORYMAP_VS_MEMORYMAP"||sig.StartsWith("MEMORYMAP_",StringComparison.Ordinal))
            {
                if(defaultH7Memory&&pad=="VP_MEMORYMAP_VS_MEMORYMAP"&&sig=="MEMORYMAP_VS_MEMORYMAP")continue;
                throw Bad("Unsupported MEMORYMAP context; only the verified default CurAppReg is accepted by the single-core linker profile.");
            }
            if(sig.StartsWith("SYS_",StringComparison.OrdinalIgnoreCase) || sig.StartsWith("DEBUG_",StringComparison.OrdinalIgnoreCase))
            {
                if(!(sig.Contains("Systick",StringComparison.OrdinalIgnoreCase)||sig.Contains("SysTick",StringComparison.OrdinalIgnoreCase)
                    ||sig.Contains("SWD",StringComparison.OrdinalIgnoreCase)||sig.Contains("SWCLK",StringComparison.OrdinalIgnoreCase)
                    ||sig.Contains("JTMS",StringComparison.OrdinalIgnoreCase)||sig.Contains("JTCK",StringComparison.OrdinalIgnoreCase)
                    ||sig.Contains("JTDI",StringComparison.OrdinalIgnoreCase)||sig.Contains("JTDO",StringComparison.OrdinalIgnoreCase)
                    ||sig.Contains("NJTRST",StringComparison.OrdinalIgnoreCase)))
                    throw Bad($"Unsupported system/debug pin '{sig}'. Only the SysTick timebase and standard debug pins are generated.");
                continue;
            }
            if(sig.StartsWith("RCC_",StringComparison.OrdinalIgnoreCase))
            {
                if(!(sig.Contains("OSC_IN",StringComparison.OrdinalIgnoreCase)||sig.Contains("OSC_OUT",StringComparison.OrdinalIgnoreCase)
                    ||sig.Contains("OSC32_IN",StringComparison.OrdinalIgnoreCase)||sig.Contains("OSC32_OUT",StringComparison.OrdinalIgnoreCase)
                    ||sig.Contains("HSE",StringComparison.OrdinalIgnoreCase)||sig.Contains("LSE",StringComparison.OrdinalIgnoreCase)))
                    throw Bad($"Unsupported RCC pin '{sig}'.");
                continue;
            }
            var pinCandidates=device.Pins.Where(p=>Eq.Equals(p.Name,pad)).ToArray();
            if(pinCandidates.Length!=1 || !pinCandidates[0].IsIo)throw Bad($"Pin '{pad}' is not an unambiguous physical GPIO of {spec.Reference}.");
            var pin=pinCandidates[0];
            // For the G071 LQFP64 two reset-map XML pad labels name the alternative
            // function of the physical pad in brackets. Never treat the reversed
            // PINREMAP variants as equivalent: they require SYSCFG remapping.
            var padName=pin.Name;
            if(spec.Reference=="STM32G071RBTx" && string.IsNullOrEmpty(pin.Variant))
                padName=padName switch {"PA11 [PA9]"=>"PA11","PA12 [PA10]"=>"PA12",_=>padName};
            var m=Regex.Match(padName,@"^P([A-K])(1[0-5]|[0-9])(?=$|[-_(/.])",RegexOptions.CultureInvariant);
            if(!m.Success)throw Bad($"Unsupported pad '{pad}'.");
            string port=m.Groups[1].Value;int bit=int.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture);
            if(pins.Any(p=>p.Port==port&&p.Bit==bit))throw Bad($"GPIO port/bit alias is ambiguous for '{pad}'.");
            string? field(params string[] names)=>Read(values,names.Select(n=>pad+"."+n).ToArray());
            var supportedGpioFields=new HashSet<string>(["GPIO_Label","GPIO_PuPd","GPIO_Pull","GPIO_Pu","GPIO_Speed","GPIO_ModeDefaultInput",
                "GPIO_Mode","GPIO_ModeDefaultOutputPP","GPIO_ModeDefaultOutputOD","GPIO_ModeDefaultAFPP","GPIO_ModeDefaultAFOD","GPIO_ModeDefaultAlternateFunctionPP","GPIO_ModeDefaultAlternateFunctionOD","PinState"],Eq);
            if((field("GPIOParameters")??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Any(k=>!supportedGpioFields.Contains(k)))
                throw Bad($"Unsupported explicitly configured GPIO parameter on '{pad}'.");
            string pull=Pick(field("GPIO_PuPd","GPIO_Pull","GPIO_Pu"),"GPIO_NOPULL","GPIO_NOPULL","GPIO_PULLUP","GPIO_PULLDOWN");
            string speed=field("GPIO_Speed")??(f1?"GPIO_SPEED_FREQ_LOW":"GPIO_SPEED_FREQ_LOW");
            if(spec.Family=="F1")
                speed=Pick(speed,"GPIO_SPEED_FREQ_LOW","GPIO_SPEED_FREQ_LOW","GPIO_SPEED_FREQ_MEDIUM","GPIO_SPEED_FREQ_HIGH");
            else speed=Pick(speed,"GPIO_SPEED_FREQ_LOW","GPIO_SPEED_FREQ_LOW","GPIO_SPEED_FREQ_MEDIUM","GPIO_SPEED_FREQ_HIGH","GPIO_SPEED_FREQ_VERY_HIGH");
            string mode, initial=""; int? af=null;
            if(sig=="GPIO_Input")
                mode=Pick(field("GPIO_ModeDefaultInput","GPIO_Mode"),"GPIO_MODE_INPUT","GPIO_MODE_INPUT");
            else if(sig is "GPIO_Output" or "GPIO_OpenDrain")
            {
                mode=Pick(field("GPIO_ModeDefaultOutputPP","GPIO_ModeDefaultOutputOD","GPIO_Mode"),
                    sig=="GPIO_OpenDrain"?"GPIO_MODE_OUTPUT_OD":"GPIO_MODE_OUTPUT_PP","GPIO_MODE_OUTPUT_PP","GPIO_MODE_OUTPUT_OD");
                initial=Pick(field("PinState"),"GPIO_PIN_RESET","GPIO_PIN_RESET","GPIO_PIN_SET");
            }
            else if(sig=="GPIO_Analog")
            { mode="GPIO_MODE_ANALOG"; if(pull!="GPIO_NOPULL")throw Bad("Analog input pull configuration is unsupported."); }
            else if(Regex.IsMatch(sig,@"^(USART[1-9][0-9]?|UART[1-9][0-9]?)_(TX|RX)$",RegexOptions.CultureInvariant))
            {
                if(f1)
                {
                    // F1 does not provide per-pin AF numbers: only reset-map USART pin choices,
                    // not silent AFIO remaps.
                    var expected=sig switch
                    {
                        "USART1_TX"=>"A9","USART1_RX"=>"A10","USART2_TX"=>"A2","USART2_RX"=>"A3",
                        "USART3_TX"=>"B10","USART3_RX"=>"B11",_=>""
                    };
                    if(expected!=port+bit.ToString(CultureInfo.InvariantCulture))
                        throw Bad($"F1 alternate/remapped pin '{pad}' for '{sig}' is not implemented.");
                    mode=sig.EndsWith("_RX",StringComparison.Ordinal)?"GPIO_MODE_INPUT":"GPIO_MODE_AF_PP";
                }
                else
                {
                    var choices=pin.Signals.Where(s=>Eq.Equals(s.Name,sig)).Select(s=>s.Alternate).Distinct().ToArray();
                    if(choices.Length!=1||choices[0] is null||choices[0]<0||choices[0]>15)
                        throw Bad($"No verified alternate-function number for {pad}/{sig}.");
                    af=choices[0];mode="GPIO_MODE_AF_PP";
                }
                mode=Pick(field("GPIO_ModeDefaultAFPP","GPIO_ModeDefaultOutputPP","GPIO_Mode"),
                    mode,mode);
                if(field("GPIO_Speed") is null) speed="GPIO_SPEED_FREQ_HIGH";
            }
            else if(IsBasicBusSignal(sig))
            {
                bool i2c=sig.StartsWith("I2C",StringComparison.Ordinal);
                if(f1)
                {
                    // F1 reset-map only. Never silently select a different AFIO remap.
                    string expected=sig switch
                    {
                        "SPI1_SCK"=>"A5","SPI1_MISO"=>"A6","SPI1_MOSI"=>"A7",
                        "SPI2_SCK"=>"B13","SPI2_MISO"=>"B14","SPI2_MOSI"=>"B15",
                        "I2C1_SCL"=>"B6","I2C1_SDA"=>"B7","I2C2_SCL"=>"B10","I2C2_SDA"=>"B11",_=>""
                    };
                    if(expected!=port+bit.ToString(CultureInfo.InvariantCulture))
                        throw Bad($"F1 alternate/remapped pin '{pad}' for '{sig}' requires an additional AFIO renderer.");
                    mode=i2c?"GPIO_MODE_AF_OD":sig.EndsWith("_MISO",StringComparison.Ordinal)?"GPIO_MODE_INPUT":"GPIO_MODE_AF_PP";
                }
                else
                {
                    var choices=pin.Signals.Where(s=>Eq.Equals(s.Name,sig)).Select(s=>s.Alternate).Distinct().ToArray();
                    if(choices.Length!=1||choices[0] is null||choices[0]<0||choices[0]>15)
                        throw Bad($"No verified alternate-function number for {pad}/{sig}.");
                    af=choices[0];mode=i2c?"GPIO_MODE_AF_OD":"GPIO_MODE_AF_PP";
                }
                mode=Pick(field("GPIO_ModeDefaultAFPP","GPIO_ModeDefaultAFOD","GPIO_ModeDefaultAlternateFunctionPP","GPIO_ModeDefaultAlternateFunctionOD","GPIO_ModeDefaultInput","GPIO_Mode"),
                    mode,mode);
                if(field("GPIO_Speed") is null) speed="GPIO_SPEED_FREQ_HIGH";
            }
            else throw Bad($"Native HAL renderer does not implement signal '{sig}' on '{pad}'.");
            var label=field("GPIO_Label")??"";
            if(label.Length>0 && !Regex.IsMatch(label,@"^[A-Za-z_][A-Za-z0-9_]*$",RegexOptions.CultureInvariant))
                throw Bad($"GPIO label '{label}' cannot be emitted as a C identifier.");
            if(label.Length>0&&pins.Any(p=>p.Label==label))throw Bad($"Duplicate GPIO label '{label}'.");
            if(active.Values.Count(v=>Eq.Equals(v,sig))>1&&!sig.StartsWith("GPIO_",StringComparison.Ordinal))
                throw Bad($"Duplicate peripheral signal '{sig}'.");
            pins.Add(new(pad,sig,port,bit,mode,pull,speed,initial,label,af));
        }

        var uarts=new List<UartUse>();
        var groups=pins.Where(p=>p.Signal.StartsWith("USART",StringComparison.Ordinal)||p.Signal.StartsWith("UART",StringComparison.Ordinal))
            .GroupBy(p=>p.Signal.Split('_')[0],Eq);
        foreach(var group in groups)
        {
            var inst=group.Key;
            if(!device.Peripherals.Any(ip=>Eq.Equals(ip.Instance,inst)))throw Bad($"Unknown UART instance {inst}.");
            string? get(string key)=>Read(values,inst+"."+key);
            string? mode=get("VirtualMode");
            if(mode is not (null or "VM_ASYNC" or "Asynchronous"))throw Bad($"Unsupported {inst} mode '{mode}'.");
            var pMode=Read(values,group.First().Pad+".Mode");
            if(pMode is not (null or "Asynchronous"))throw Bad($"Unsupported {inst} pin mode '{pMode}'.");
            bool tx=group.Any(p=>p.Signal.EndsWith("_TX",StringComparison.Ordinal)),rx=group.Any(p=>p.Signal.EndsWith("_RX",StringComparison.Ordinal));
            string expected=tx&&rx?"TX_RX":tx?"TX":"RX";
            var uartMode=get("Mode");
            if(uartMode is not null&&uartMode!="MODE_"+expected&&uartMode!="UART_MODE_"+expected)
                throw Bad($"{inst} mode does not match its active TX/RX pins.");
            string hw=Pick(get("HwFlowCtl"),"UART_HWCONTROL_NONE","UART_HWCONTROL_NONE","HWCONTROL_NONE");
            if(hw.EndsWith("NONE",StringComparison.Ordinal)==false)throw Bad($"{inst} hardware flow control is not implemented.");
            int baud=ReadInt(values,300,12_000_000,115200,inst+".BaudRate");
            string strip(string? value,string fallback,string prefix,params string[] allowed)
            {
                string v=value??fallback;if(v.StartsWith("UART_",StringComparison.Ordinal))v=v[5..];
                if(!allowed.Contains(v,StringComparer.Ordinal))throw Bad($"Unsupported {inst} {prefix} value {v}.");
                return "UART_"+v;
            }
            string word=strip(get("WordLength"),"WORDLENGTH_8B","word length",(spec.Family is "H7" or "G0" or "G4" or "L4")?["WORDLENGTH_7B","WORDLENGTH_8B","WORDLENGTH_9B"]:["WORDLENGTH_8B","WORDLENGTH_9B"]);
            string stop=strip(get("StopBits"),"STOPBITS_1","stop bits",["STOPBITS_1","STOPBITS_2"]);
            string parity=strip(get("Parity"),"PARITY_NONE","parity",["PARITY_NONE","PARITY_EVEN","PARITY_ODD"]);
            string over=spec.Family=="F1"?"":strip(get("OverSampling"),"OVERSAMPLING_16","oversampling",["OVERSAMPLING_16","OVERSAMPLING_8"]);
            if(spec.Family=="F1"&&get("OverSampling") is not (null or "UART_OVERSAMPLING_16" or "OVERSAMPLING_16"))throw Bad("F1 UART oversampling is fixed.");
            if(spec.Family is "H7" or "G0" or "G4" or "L4")
            {
                if(get("ClockPrescaler") is not (null or "UART_PRESCALER_DIV1" or "PRESCALER_DIV1") ||
                    get("OneBitSampling") is not (null or "UART_ONE_BIT_SAMPLE_DISABLE" or "ONE_BIT_SAMPLE_DISABLE") ||
                    get("FifoMode") is not (null or "UART_FIFOMODE_DISABLE" or "FIFOMODE_DISABLE"))
                    throw Bad($"{inst} advanced clock/sampling/FIFO settings are not implemented.");
            }
            var permitted=new HashSet<string>(["VirtualMode","BaudRate","WordLength","StopBits","Parity","Mode","HwFlowCtl","OverSampling",
                "ClockPrescaler","OneBitSampling","FifoMode"],Eq);
            var explicitKeys=(get("IPParameters")??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            if(explicitKeys.Any(k=>!permitted.Contains(k)))throw Bad($"{inst} contains unsupported explicit parameters: "+string.Join(",",explicitKeys.Where(k=>!permitted.Contains(k)))+".");
            if(IsModern(spec))
                CheckModernUartClock(spec,values,inst);
            uarts.Add(new(inst,baud,word,stop,parity,"UART_MODE_"+expected,over,"h"+inst.ToLowerInvariant()));
        }

        var clock=ReadClock(spec,values);
        var buses=ReadBasicBuses(spec,device,values,pins,clock);
        var core=new HashSet<string>(["RCC","SYS","NVIC","GPIO","DEBUG","PWR"],Eq);
        bool counted=int.TryParse(Read(values,"Mcu.IPNb"),NumberStyles.None,CultureInfo.InvariantCulture,out int num);
        foreach(var (k,v) in values)
        {
            var match=Regex.Match(k,@"^Mcu\.IP([0-9]+)$",RegexOptions.CultureInvariant);
            if(!match.Success||counted&&int.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture)>=num)continue;
            if(core.Contains(v)||uarts.Any(u=>Eq.Equals(u.Instance,v))||buses.Any(b=>Eq.Equals(b.Instance,v)))continue;
            if(spec.Family=="H7"&&(v=="CORTEX_M7"||v=="MEMORYMAP"&&defaultH7Memory))continue;
            throw Bad($"Active peripheral '{v}' needs a native HAL renderer; it was not silently skipped.");
        }
        if(Read(values,"SYS.TimebaseSource") is string ts && !ts.Contains("SysTick",StringComparison.OrdinalIgnoreCase))
            throw Bad($"Timebase '{ts}' is unsupported.");
        var modules=new HashSet<string>(["CORTEX","GPIO","RCC","FLASH","PWR","DMA"],Eq);
        if(uarts.Count>0)modules.Add("UART");
        foreach(var bus in buses)modules.Add(bus.Kind);
        foreach(var uart in uarts)
        {
            bool apb2=uart.Instance is "USART1" or "USART6" or "UART9" or "USART10" or "USART9" or "UART10";
            long bus=apb2?clock.Apb2:clock.Apb1;
            int factor=uart.OverSampling=="UART_OVERSAMPLING_8"?8:16;
            if((long)uart.Baud*factor>bus)throw Bad($"{uart.Instance} baud rate is not possible at the confirmed bus clock.");
        }
        return new(clock,pins.ToArray(),uarts.ToArray(),buses,modules,
            f1&&active.Values.Any(v=>v.Contains("SWDIO",StringComparison.OrdinalIgnoreCase))&&
            !active.Values.Any(v=>v.Contains("JTDI",StringComparison.OrdinalIgnoreCase)),f1NoDebug,g4NoBattery);
    }

    private static ClockPlan ReadClock(Spec spec,IReadOnlyDictionary<string,string> v)
    {
        if(IsModern(spec))return ReadModernClock(spec,v);
        bool f1=spec.Family=="F1",h7=spec.Family=="H7";
        long hsi=f1?8_000_000:h7?64_000_000:16_000_000;
        long hse=ReadInt(v,1_000_000,50_000_000,f1?8_000_000:25_000_000,"RCC.HSE_VALUE");
        long lse=ReadInt(v,1,1_000_000,32768,"RCC.LSE_VALUE");
        long lsi=ReadInt(v,1,100_000,f1?40000:32000,"RCC.LSI_VALUE");
        int hseTimeout=ReadInt(v,1,60000,100,"RCC.HSE_Timout","RCC.HSETimeout");
        int lseTimeout=ReadInt(v,1,120000,5000,"RCC.LSE_Timout","RCC.LSETimeout");
        int vddMv=3300;
        if(Read(v,"PCC.Vdd") is string vdd)
        {
            if(!double.TryParse(vdd,NumberStyles.Float,CultureInfo.InvariantCulture,out double volts)||volts<2.7||volts>3.6)
                throw Bad("The voltage/flash profile is only validated at 2.7 to 3.6 V.");
            vddMv=(int)Math.Round(volts*1000);
        }
        if(Read(v,"RCC.HSI_VALUE") is string hsiText && (!long.TryParse(hsiText,NumberStyles.Integer,CultureInfo.InvariantCulture,out long configuredHsi)||configuredHsi!=hsi))
            throw Bad("Non-nominal HSI frequency is not supported by this device HAL profile.");
        string? field(params string[] keys)=>Read(v,keys.Select(k=>"RCC."+k).ToArray());
        int divide(string? value,int defaultValue,params int[] permitted)
        {
            if(value is null)return defaultValue;
            var m=Regex.Match(value,@"^(?:[A-Z0-9_]*DIV)?([0-9]+)$",RegexOptions.CultureInvariant);
            if(!m.Success||!int.TryParse(m.Groups[1].Value,out int n)||!permitted.Contains(n))
                throw Bad($"Unsupported clock divider '{value}'.");
            return n;
        }
        int number(int lo,int hi,params string[] keys)
        {
            int n=ReadInt(v,lo,hi,-1,keys.Select(k=>"RCC."+k).ToArray());
            if(n<lo)throw Bad($"Missing confirmed RCC field {keys[0]}.");
            return n;
        }
        string source=Pick(field("SYSCLKSource"),"RCC_SYSCLKSOURCE_HSI",
            h7?["RCC_SYSCLKSOURCE_HSI","RCC_SYSCLKSOURCE_HSE","RCC_SYSCLKSOURCE_CSI","RCC_SYSCLKSOURCE_PLLCLK"]:
            ["RCC_SYSCLKSOURCE_HSI","RCC_SYSCLKSOURCE_HSE","RCC_SYSCLKSOURCE_PLLCLK"]);
        bool pll=source.EndsWith("_PLLCLK",StringComparison.Ordinal);
        if(!pll&&(field("PLLState")=="RCC_PLL_ON"||IsOn(field("PLLUsed"))))
            throw Bad("A secondary enabled PLL not used as SYSCLK needs an additional renderer.");
        if(v.TryGetValue("RCC.RTCClockSelection",out string? explicitRtc)&&!string.IsNullOrWhiteSpace(explicitRtc)&&explicitRtc!="RCC_RTCCLKSOURCE_NO_CLK")
            throw Bad("An explicitly selected RTC clock is not supported by this native renderer.");
        if(IsOn(field("EnableLSERTC"))||IsOn(field("EnableHSERTCDevisor")))
            throw Bad("An RTC-specific clock divider or oscillator request is not supported.");
        foreach(var key in new[]{"PWR.PowerSupply","PWR.SupplySource","PWR.PowerSupplySource"})
            if(Read(v,key) is string supply && supply is not ("PWR_LDO_SUPPLY" or "LDO" or "LDO_SUPPLY"))
                throw Bad($"Unsupported power supply mode {supply}.");
        foreach(var key in new[]{"PWR.VOS","PWR.VoltageScaling","PWR.RegulatorVoltageScale","RCC.VoltageScale","RCC.VOS"})
            if(Read(v,key) is string vos && vos is not ("PWR_REGULATOR_VOLTAGE_SCALE1" or "VOS1" or "1"))
                throw Bad($"Unsupported voltage scaling {vos}.");
        var pwrParams=(Read(v,"PWR.IPParameters")??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(pwrParams.Any(k=>k is not ("PowerSupply" or "SupplySource" or "PowerSupplySource" or "VOS" or "VoltageScaling" or "RegulatorVoltageScale")))
            throw Bad("The active PWR configuration needs an additional native renderer.");
        string pllSrc=field("PLLSource","PLLSourceVirtual")??(f1?"RCC_PLLSOURCE_HSI_DIV2":"RCC_PLLSOURCE_HSI");
        if(pll && !(pllSrc=="RCC_PLLSOURCE_HSE"||pllSrc==(f1?"RCC_PLLSOURCE_HSI_DIV2":"RCC_PLLSOURCE_HSI")||
            h7&&pllSrc=="RCC_PLLSOURCE_CSI"))throw Bad($"Unsupported PLL source '{pllSrc}'.");
        var hsiDivValue=field("HSIDiv")??(field("HSIState")?.StartsWith("RCC_HSI_DIV",StringComparison.Ordinal)==true?field("HSIState"):null);
        // RCC-STM32H7/H723 official HSIDiv XML enumerates these four historical
        // tokens with literal numeric labels 1/2/4/8; they are not HAL C macros.
        if(h7 && Regex.IsMatch(hsiDivValue??"", @"^RCC_PLLSAIDIVR_[1248]$", RegexOptions.CultureInvariant))
            hsiDivValue=hsiDivValue![^1..];
        int hsiDiv=h7?divide(hsiDivValue,1,1,2,4,8):1;
        // Some extended snapshots describe the enabled oscillator as HSI_ON instead
        // of its separate divider; the H7 divider key is authoritative when present.
        long hsiRate=hsi/hsiDiv;
        bool needHse=source.EndsWith("_HSE",StringComparison.Ordinal)||pll&&pllSrc.EndsWith("_HSE",StringComparison.Ordinal);
        bool needHsi=source.EndsWith("_HSI",StringComparison.Ordinal)||pll&&pllSrc.Contains("HSI",StringComparison.Ordinal);
        bool needCsi=h7&&(source.EndsWith("_CSI",StringComparison.Ordinal)||pll&&pllSrc.EndsWith("_CSI",StringComparison.Ordinal));
        string hseState=field("HSEState")??(needHse?"RCC_HSE_ON":"RCC_HSE_OFF");
        if(hseState is not ("RCC_HSE_ON" or "RCC_HSE_BYPASS" or "RCC_HSE_OFF") || needHse&&hseState=="RCC_HSE_OFF")
            throw Bad("HSE clock selection is inconsistent.");
        if(hseState!="RCC_HSE_OFF" && (hse<(f1?4_000_000:4_000_000)||hse>(f1?16_000_000:h7?50_000_000:26_000_000)))
            throw Bad("HSE frequency is outside this standalone clock profile.");
        bool enableHse=hseState!="RCC_HSE_OFF";
        if(needHsi&&field("HSIState")=="RCC_HSI_OFF")throw Bad("The required HSI oscillator is disabled.");
        if(needCsi&&field("CSIState")=="RCC_CSI_OFF")throw Bad("The required CSI oscillator is disabled.");
        bool enableHsi=needHsi||field("HSIState") is "RCC_HSI_ON" or "RCC_HSI_DIV1" or "RCC_HSI_DIV2" or "RCC_HSI_DIV4" or "RCC_HSI_DIV8";
        bool enableCsi=needCsi||h7&&field("CSIState")=="RCC_CSI_ON";
        if(!enableHsi&&!enableHse&&!enableCsi)throw Bad("No enabled oscillator for the system clock.");
        string lseState=Pick(field("LSEState"),"RCC_LSE_OFF","RCC_LSE_OFF","RCC_LSE_ON","RCC_LSE_BYPASS");
        string lsiState=Pick(field("LSIState"),"RCC_LSI_OFF","RCC_LSI_OFF","RCC_LSI_ON");
        bool enableLse=lseState!="RCC_LSE_OFF",enableLsi=lsiState!="RCC_LSI_OFF";
        if((field("RTCClockSelection") is string rtc && rtc is not ("RCC_RTCCLKSOURCE_NO_CLK" or "RCC_RTCCLKSOURCE_LSI" or "RCC_RTCCLKSOURCE_LSE")) ||
            new[]{"MCO1Enable","MCO2Enable","EnableExtClockForI2S","I2SEnable","PLL2Used","PLL3Used"}.Any(key=>IsOn(field(key))))
            throw Bad("A secondary RTC/MCO/I2S/PLL2/PLL3 clock configuration needs an additional native renderer.");
        // Non-default peripheral kernel clocks on H7 are not guessed from a bus frequency.
        if(h7)
        {
            foreach(var key in new[]{"USART16ClockSelection","USART16910ClockSelection","USART234578ClockSelection"})
                if(field(key) is string k && !(k.EndsWith("_D2PCLK1",StringComparison.Ordinal)||k.EndsWith("_D2PCLK2",StringComparison.Ordinal)||k.EndsWith("_PCLK1",StringComparison.Ordinal)||k.EndsWith("_PCLK2",StringComparison.Ordinal)))
                    throw Bad($"Non-default H7 kernel clock {key}={k} is not implemented.");
        }
        var sb=new StringBuilder();
        sb.AppendLine("void SystemClock_Config(void)\n{");
        sb.AppendLine("  RCC_OscInitTypeDef osc = {0};\n  RCC_ClkInitTypeDef clk = {0};");
        if(h7)
        {
            // H723/H743 single-core profile uses LDO and scale 1; high-speed scale 0
            // requires further voltage/flash validation and is explicitly refused below.
            sb.AppendLine("  if (HAL_PWREx_ConfigSupply(PWR_LDO_SUPPLY) != HAL_OK) Error_Handler();");
            sb.AppendLine("  __HAL_PWR_VOLTAGESCALING_CONFIG(PWR_REGULATOR_VOLTAGE_SCALE1);");
            sb.AppendLine("  while (!__HAL_PWR_GET_FLAG(PWR_FLAG_VOSRDY)) { }");
        }
        else if(!f1)
        {
            sb.AppendLine("  __HAL_RCC_PWR_CLK_ENABLE();\n  __HAL_PWR_VOLTAGESCALING_CONFIG(PWR_REGULATOR_VOLTAGE_SCALE1);");
        }
        if(enableLse)
        {
            if(!h7)sb.AppendLine("  __HAL_RCC_PWR_CLK_ENABLE();");
            sb.AppendLine("  HAL_PWR_EnableBkUpAccess();");
        }
        var osc=new List<string>();
        string calibration(string? value,string macro,int max)
        {
            if(value is null||value==macro)return macro;
            if(!int.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out int n)||n<0||n>max)
                throw Bad($"Unsupported oscillator calibration '{value}'.");
            return n.ToString(CultureInfo.InvariantCulture);
        }
        if(enableHsi){osc.Add("RCC_OSCILLATORTYPE_HSI");sb.AppendLine($"  osc.HSIState = {(h7?"RCC_HSI_DIV"+hsiDiv:"RCC_HSI_ON")};\n  osc.HSICalibrationValue = {calibration(field("HSICalibrationValue"),"RCC_HSICALIBRATION_DEFAULT",h7?127:31)};");}
        if(enableHse){osc.Add("RCC_OSCILLATORTYPE_HSE");sb.AppendLine($"  osc.HSEState = {hseState};");}
        if(enableCsi){osc.Add("RCC_OSCILLATORTYPE_CSI");sb.AppendLine($"  osc.CSIState = RCC_CSI_ON;\n  osc.CSICalibrationValue = {calibration(field("CSICalibrationValue"),"RCC_CSICALIBRATION_DEFAULT",31)};");}
        if(enableLse){osc.Add("RCC_OSCILLATORTYPE_LSE");sb.AppendLine("  osc.LSEState = "+lseState+";");}
        if(enableLsi){osc.Add("RCC_OSCILLATORTYPE_LSI");sb.AppendLine("  osc.LSIState = "+lsiState+";");}
        sb.AppendLine("  osc.OscillatorType = "+string.Join(" | ",osc)+";");
        sb.AppendLine("  osc.PLL.PLLState = "+(pll?"RCC_PLL_ON":"RCC_PLL_OFF")+";");
        double pllQHz=0;double sys=source switch{"RCC_SYSCLKSOURCE_HSE"=>hse,"RCC_SYSCLKSOURCE_CSI"=>4_000_000,_=>hsiRate};
        if(pll)
        {
            double input=pllSrc.EndsWith("_HSE",StringComparison.Ordinal)?hse:pllSrc=="RCC_PLLSOURCE_CSI"?4_000_000:f1?hsiRate/2.0:hsiRate;
            sb.AppendLine("  osc.PLL.PLLSource = "+pllSrc+";");
            if(f1)
            {
                var mulText=field("PLLMUL","PLLMULTIPLIER","PLLMULL");
                var mt=Regex.Match(mulText??"",@"^(?:RCC_PLL_MUL)?([0-9]+)$");
                if(!mt.Success||!int.TryParse(mt.Groups[1].Value,out int mul)||mul is <2 or >16)
                    throw Bad("Missing or unsupported F103 PLL multiplication.");
                int div=divide(field("HSEPredivValue","HSEPrediv"),1,1,2);
                if(pllSrc=="RCC_PLLSOURCE_HSE"){sb.AppendLine($"  osc.HSEPredivValue = RCC_HSE_PREDIV_DIV{div};");input/=div;}
                sb.AppendLine($"  osc.PLL.PLLMUL = RCC_PLL_MUL{mul};");
                sys=input*mul;
            }
            else if(h7)
            {
                int m=number(1,63,"DIVM1","PLLM"),n=number(4,512,"DIVN1","PLLN"),p=number(1,128,"DIVP1","PLLP"),
                    q=number(1,128,"DIVQ1","PLLQ"),r=number(1,128,"DIVR1","PLLR"),frac=ReadInt(v,0,8191,0,"RCC.PLLFRACN","RCC.FRACN1");
                double vi=input/m,vco=vi*(n+frac/8192.0);
                if(vi<1_000_000||vi>16_000_000||vco<192_000_000||vco>836_000_000)throw Bad("H7 PLL range not validated by this generator.");
                int range=vi<2_000_000?0:vi<4_000_000?1:vi<8_000_000?2:3;
                if(field("PLL1VCOSEL","PLL1VcoSel","PLLVCOSel") is string sel && sel!="RCC_PLL1VCOWIDE")
                    throw Bad("H7 medium VCO mode is not implemented.");
                sb.AppendLine($"  osc.PLL.PLLM = {m};\n  osc.PLL.PLLN = {n};\n  osc.PLL.PLLP = {p};\n  osc.PLL.PLLQ = {q};\n  osc.PLL.PLLR = {r};\n  osc.PLL.PLLFRACN = {frac};");
                sb.AppendLine($"  osc.PLL.PLLVCOSEL = RCC_PLL1VCOWIDE;\n  osc.PLL.PLLRGE = RCC_PLL1VCIRANGE_{range};");
                sys=vco/p;pllQHz=vco/q;
            }
            else
            {
                int m=number(2,63,"PLLM"),n=number(50,432,"PLLN"),p=divide(field("PLLP"),0,2,4,6,8),q=number(2,15,"PLLQ");
                if(p==0)throw Bad("Missing F4 PLLP.");
                double vi=input/m,vco=vi*n;
                if(vi<1_000_000||vi>2_000_000||vco<192_000_000||vco>432_000_000)throw Bad("F407 PLL input/VCO range not supported.");
                sb.AppendLine($"  osc.PLL.PLLM = {m};\n  osc.PLL.PLLN = {n};\n  osc.PLL.PLLP = RCC_PLLP_DIV{p};\n  osc.PLL.PLLQ = {q};");
                sys=vco/p;pllQHz=vco/q;
            }
        }
        sb.AppendLine("  if (HAL_RCC_OscConfig(&osc) != HAL_OK) Error_Handler();");
        int sysdiv=h7?divide(field("D1CPRE","SYSCLKDivider"),1,1,2,4,8,16,64,128,256,512):1;
        int ahb=divide(field(h7?"HPRE":"AHBCLKDivider","AHBCLKDivider"),1,1,2,4,8,16,64,128,256,512);
        int apb1=divide(field(h7?"D2PPRE1":"APB1CLKDivider","APB1CLKDivider"),1,1,2,4,8,16);
        int apb2=divide(field(h7?"D2PPRE2":"APB2CLKDivider","APB2CLKDivider"),1,1,2,4,8,16);
        int apb3=h7?divide(field("D1PPRE","APB3CLKDivider"),1,1,2,4,8,16):1;
        int apb4=h7?divide(field("D3PPRE","APB4CLKDivider"),1,1,2,4,8,16):1;
        double cpu=sys/sysdiv,hclk=cpu/ahb,p1=hclk/apb1,p2=hclk/apb2;
        if(cpu<=0||cpu>(h7?400_000_000:f1?72_000_000:168_000_000)||
           hclk>(h7?200_000_000:f1?72_000_000:168_000_000)||
           p1>(h7?100_000_000:f1?36_000_000:42_000_000)||
           p2>(h7?100_000_000:f1?72_000_000:84_000_000)||
           h7&&(hclk/apb3>100_000_000||hclk/apb4>100_000_000))
            throw Bad("Frequency is outside the standalone generator voltage/bus profile.");
        void Match(double actual,params string[] keys)
        {
            var r=field(keys);
            if(r is null)return;
            if(!double.TryParse(r,NumberStyles.Float,CultureInfo.InvariantCulture,out var expected)||Math.Abs(expected-actual)>Math.Max(1,Math.Abs(expected)*1e-8))
                throw Bad($"Confirmed clock readback {keys[0]}={r} disagrees with generated clock {actual:0.###} Hz.");
        }
        Match(sys,"SYSCLKFreq_VALUE","SYSCLKFreq_Value");
        Match(hclk,"HCLKFreq_Value","AHBFreq_Value");Match(p1,"APB1Freq_Value");Match(p2,"APB2Freq_Value");
        if(h7) { Match(cpu,"CpuClockFreq_Value");Match(hclk/apb3,"APB3Freq_Value");Match(hclk/apb4,"APB4Freq_Value"); }
        int minLatency=Math.Max(0,(int)Math.Ceiling(hclk/(f1?24_000_000.0:h7?70_000_000.0:30_000_000.0))-1);
        int latency=minLatency;
        if(field("FLatency","FLASH_LATENCY") is string lat)
        {
            var match=Regex.Match(lat,@"^(?:FLASH_LATENCY_)?([0-9]+)$");
            if(!match.Success||!int.TryParse(match.Groups[1].Value,out latency)||latency<minLatency||latency>(f1?2:h7?7:7))
                throw Bad($"Flash wait states '{lat}' are invalid for this native clock/voltage profile.");
        }
        if(h7)
        {
            sb.AppendLine("  clk.ClockType = RCC_CLOCKTYPE_SYSCLK | RCC_CLOCKTYPE_HCLK | RCC_CLOCKTYPE_D1PCLK1 | RCC_CLOCKTYPE_PCLK1 | RCC_CLOCKTYPE_PCLK2 | RCC_CLOCKTYPE_D3PCLK1;");
            sb.AppendLine($"  clk.SYSCLKDivider = RCC_SYSCLK_DIV{sysdiv};\n  clk.AHBCLKDivider = RCC_HCLK_DIV{ahb};");
            sb.AppendLine($"  clk.APB1CLKDivider = RCC_APB1_DIV{apb1};\n  clk.APB2CLKDivider = RCC_APB2_DIV{apb2};\n  clk.APB3CLKDivider = RCC_APB3_DIV{apb3};\n  clk.APB4CLKDivider = RCC_APB4_DIV{apb4};");
        }
        else
        {
            sb.AppendLine("  clk.ClockType = RCC_CLOCKTYPE_SYSCLK | RCC_CLOCKTYPE_HCLK | RCC_CLOCKTYPE_PCLK1 | RCC_CLOCKTYPE_PCLK2;");
            sb.AppendLine($"  clk.AHBCLKDivider = RCC_SYSCLK_DIV{ahb};\n  clk.APB1CLKDivider = RCC_HCLK_DIV{apb1};\n  clk.APB2CLKDivider = RCC_HCLK_DIV{apb2};");
        }
        sb.AppendLine($"  clk.SYSCLKSource = {source};\n  if (HAL_RCC_ClockConfig(&clk, FLASH_LATENCY_{latency}) != HAL_OK) Error_Handler();");
        sb.AppendLine("  /* USER CODE BEGIN SystemClock */\n  /* USER CODE END SystemClock */\n}");
        int tick=15;
        if(Read(v,"NVIC.SysTick_IRQn") is string irq)
        {
            var parts=irq.Split(':');if(parts.Length<3||!Eq.Equals(parts[0],"true")||!int.TryParse(parts[1],out tick)||tick is <0 or >15||parts[2]!="0")
                throw Bad("Unsupported SysTick interrupt configuration.");
        }
        return new(sb.ToString(),hse,lse,(long)Math.Round(sys),(long)Math.Round(hclk),(long)Math.Round(p1),(long)Math.Round(p2),tick,lsi,hseTimeout,lseTimeout,vddMv,(long)Math.Round(hclk/apb4),pllQHz);
    }

    private static Dictionary<string,string> RenderHal(Spec spec,Model model,string name,bool split)
    {
        var files=new Dictionary<string,string>(Eq);
        var header=new StringBuilder();
        header.AppendLine("#ifndef SECUBEMX_MAIN_H\n#define SECUBEMX_MAIN_H\n#include \""+Prefix(spec)+"_hal.h\"");
        header.AppendLine("/* USER CODE BEGIN Includes */\n/* USER CODE END Includes */");
        foreach(var p in model.Pins.Where(p=>p.Label.Length>0))
            header.AppendLine($"#define {p.Label}_Pin GPIO_PIN_{p.Bit}\n#define {p.Label}_GPIO_Port GPIO{p.Port}");
        header.AppendLine("void Error_Handler(void);\nvoid SystemClock_Config(void);\nvoid SysTick_Handler(void);");
        if(!split)
        {
            header.AppendLine("void MX_GPIO_Init(void);");
            foreach(var u in model.Uarts)header.AppendLine($"extern UART_HandleTypeDef {u.Handle};\nvoid MX_{u.Instance}_UART_Init(void);");
            foreach(var b in model.Buses)header.AppendLine($"extern {b.Kind}_HandleTypeDef {b.Handle};\nvoid MX_{b.Instance}_Init(void);");
        }
        header.AppendLine("/* USER CODE BEGIN PrivateDefines */\n/* USER CODE END PrivateDefines */\n#endif");
        files["Core/Inc/main.h"]=header.ToString();

        var gpio=new StringBuilder();
        gpio.AppendLine("void MX_GPIO_Init(void)\n{");
        if(model.Pins.Length>0)
            gpio.AppendLine("  GPIO_InitTypeDef pin = {0};");
        if(model.F1NoDebug)
            gpio.AppendLine("  /* Verified SYS No Debug: disable JTAG and SWD when the firmware runs.\n     To retain SWD, select SYS Serial Wire before generating. */\n  __HAL_RCC_AFIO_CLK_ENABLE();\n  __HAL_AFIO_REMAP_SWJ_DISABLE();");
        else if(model.F1SwdOnly)gpio.AppendLine("  __HAL_RCC_AFIO_CLK_ENABLE();\n  __HAL_AFIO_REMAP_SWJ_NOJTAG();");
        if(model.G4DisableDeadBattery)
            gpio.AppendLine("  __HAL_RCC_PWR_CLK_ENABLE();\n  HAL_PWREx_DisableUCPDDeadBattery();");
        foreach(var port in model.Pins.Select(p=>p.Port).Distinct().OrderBy(v=>v,StringComparer.Ordinal))
            gpio.AppendLine($"  __HAL_RCC_GPIO{port}_CLK_ENABLE();");
        foreach(var p in model.Pins)
        {
            if(p.Initial.Length>0)gpio.AppendLine($"  HAL_GPIO_WritePin(GPIO{p.Port}, GPIO_PIN_{p.Bit}, {p.Initial});");
            gpio.AppendLine($"  pin.Pin = GPIO_PIN_{p.Bit};\n  pin.Mode = {p.Mode};\n  pin.Pull = {p.Pull};\n  pin.Speed = {p.Speed};");
            if(spec.Family!="F1")gpio.AppendLine($"  pin.Alternate = {p.Af??0};");
            gpio.AppendLine($"  HAL_GPIO_Init(GPIO{p.Port}, &pin);");
        }
        gpio.AppendLine("  /* USER CODE BEGIN GPIO */\n  /* USER CODE END GPIO */\n}");
        if(split)
        {
            files["Core/Inc/gpio.h"]="#ifndef SECUBEMX_GPIO_H\n#define SECUBEMX_GPIO_H\n#include \"main.h\"\nvoid MX_GPIO_Init(void);\n/* USER CODE BEGIN Header */\n/* USER CODE END Header */\n#endif\n";
            files["Core/Src/gpio.c"]="#include \"gpio.h\"\n"+gpio;
        }
        var uart=new StringBuilder();
        foreach(var u in model.Uarts)
        {
            var body=new StringBuilder($"UART_HandleTypeDef {u.Handle};\nvoid MX_{u.Instance}_UART_Init(void)\n{{\n");
            body.AppendLine($"  __HAL_RCC_{u.Instance}_CLK_ENABLE();");
            body.AppendLine($"  {u.Handle}.Instance = {u.Instance};\n  {u.Handle}.Init.BaudRate = {u.Baud};\n  {u.Handle}.Init.WordLength = {u.Word};\n  {u.Handle}.Init.StopBits = {u.Stop};\n  {u.Handle}.Init.Parity = {u.Parity};\n  {u.Handle}.Init.Mode = {u.Mode};\n  {u.Handle}.Init.HwFlowCtl = UART_HWCONTROL_NONE;");
            if(spec.Family!="F1")body.AppendLine($"  {u.Handle}.Init.OverSampling = {u.OverSampling};");
            if(spec.Family is "H7" or "G0" or "G4" or "L4")
            {
                body.AppendLine($"  {u.Handle}.Init.OneBitSampling = UART_ONE_BIT_SAMPLE_DISABLE;\n  {u.Handle}.AdvancedInit.AdvFeatureInit = UART_ADVFEATURE_NO_INIT;");
                if(spec.Family!="L4")
                    body.AppendLine($"  {u.Handle}.Init.ClockPrescaler = UART_PRESCALER_DIV1;");
            }
            body.AppendLine($"  if (HAL_UART_Init(&{u.Handle}) != HAL_OK) Error_Handler();");
            if(spec.Family is "H7" or "G0" or "G4")body.AppendLine($"  if (HAL_UARTEx_DisableFifoMode(&{u.Handle}) != HAL_OK) Error_Handler();");
            body.AppendLine($"  /* USER CODE BEGIN {u.Instance}_Init */\n  /* USER CODE END {u.Instance}_Init */\n}}");
            if(split)
            {
                string n=u.Instance.ToLowerInvariant();
                files[$"Core/Inc/{n}.h"]=$"#ifndef SECUBEMX_{u.Instance}_H\n#define SECUBEMX_{u.Instance}_H\n#include \"main.h\"\nextern UART_HandleTypeDef {u.Handle};\nvoid MX_{u.Instance}_UART_Init(void);\n/* USER CODE BEGIN Header */\n/* USER CODE END Header */\n#endif\n";
                files[$"Core/Src/{n}.c"]=$"#include \"{n}.h\"\n"+body;
            }
            else uart.Append(body);
        }
        var serial=new StringBuilder();
        foreach(var b in model.Buses)
        {
            if(split)
            {
                string n=b.Instance.ToLowerInvariant();
                files[$"Core/Inc/{n}.h"]=$"#ifndef SECUBEMX_{b.Instance}_H\n#define SECUBEMX_{b.Instance}_H\n#include \"main.h\"\nextern {b.Kind}_HandleTypeDef {b.Handle};\nvoid MX_{b.Instance}_Init(void);\n/* USER CODE BEGIN Header */\n/* USER CODE END Header */\n#endif\n";
                files[$"Core/Src/{n}.c"]=$"#include \"{n}.h\"\n"+b.Code;
            }
            else serial.Append(b.Code);
        }
        var main=new StringBuilder("/* Generated by SECubemx native HAL generator (no Java). */\n#include \"main.h\"\n");
        if(split)
        {
            main.AppendLine("#include \"gpio.h\"");foreach(var u in model.Uarts)main.AppendLine($"#include \"{u.Instance.ToLowerInvariant()}.h\"");foreach(var b in model.Buses)main.AppendLine($"#include \"{b.Instance.ToLowerInvariant()}.h\"");
        }
        main.AppendLine("/* USER CODE BEGIN Includes */\n/* USER CODE END Includes */\n/* USER CODE BEGIN PV */\n/* USER CODE END PV */");
        main.AppendLine("/* USER CODE BEGIN 0 */\n/* USER CODE END 0 */\nint main(void)\n{\n  HAL_Init();\n  SystemClock_Config();\n  MX_GPIO_Init();");
        foreach(var u in model.Uarts)main.AppendLine($"  MX_{u.Instance}_UART_Init();");foreach(var b in model.Buses)main.AppendLine($"  MX_{b.Instance}_Init();");
        main.AppendLine("  /* USER CODE BEGIN 2 */\n  /* USER CODE END 2 */\n  while (1)\n  {\n    /* USER CODE BEGIN 3 */\n    /* USER CODE END 3 */\n  }\n}");
        main.Append(model.Clock.Code);
        if(!split){main.Append(gpio);main.Append(uart);main.Append(serial);}
        main.AppendLine("/* USER CODE BEGIN 4 */\n/* USER CODE END 4 */\nvoid SysTick_Handler(void)\n{\n  HAL_IncTick();\n  /* USER CODE BEGIN SysTick */\n  /* USER CODE END SysTick */\n}\nvoid Error_Handler(void)\n{\n  __disable_irq();\n  /* USER CODE BEGIN ErrorHandler */\n  /* USER CODE END ErrorHandler */\n  while (1) { }\n}");
        files["Core/Src/main.c"]=main.ToString();
        return files;
    }
    private static string RenderHalConf(SdkLayout sdk,Spec spec,Model model)
    {
        string template=File.ReadAllText(SafePath(sdk.Root,$"{sdk.HalRelative}/Inc/{Prefix(spec)}_hal_conf_template.h"));
        // Preserve the SDK's notices and every family-specific HAL definition; enable
        // only sources actually included in the generated project.
        template=Regex.Replace(template,@"(?m)^([ \t]*)#define[ \t]+HAL_([A-Z][A-Z0-9_]*)_MODULE_ENABLED[^\r\n]*",m=>
            model.Modules.Contains(m.Groups[2].Value)?m.Value:m.Groups[1].Value+"/* "+m.Value.Trim()+" */");
        string SetDefine(string input,string key,string value)
        {
            var expr=new Regex(@"(?m)^([ \t]*#[ \t]*define[ \t]+"+Regex.Escape(key)+@")[^\r\n]*");
            var match=expr.Match(input);if(!match.Success)throw Bad($"HAL SDK template does not define {key}.");
            return expr.Replace(input,m=>m.Groups[1].Value+" "+value,1);
        }
        template=SetDefine(template,"HSE_VALUE",model.Clock.Hse.ToString(CultureInfo.InvariantCulture)+"U");
        template=SetDefine(template,"LSE_VALUE",model.Clock.Lse.ToString(CultureInfo.InvariantCulture)+"U");
        template=SetDefine(template,"LSI_VALUE",model.Clock.Lsi.ToString(CultureInfo.InvariantCulture)+"U");
        template=SetDefine(template,"HSE_STARTUP_TIMEOUT",model.Clock.HseTimeout.ToString(CultureInfo.InvariantCulture)+"U");
        template=SetDefine(template,"LSE_STARTUP_TIMEOUT",model.Clock.LseTimeout.ToString(CultureInfo.InvariantCulture)+"U");
        template=SetDefine(template,"VDD_VALUE",model.Clock.VddMv.ToString(CultureInfo.InvariantCulture)+"U");
        template=SetDefine(template,"TICK_INT_PRIORITY",model.Clock.TickPriority.ToString(CultureInfo.InvariantCulture)+"U");
        return template;
    }
}
