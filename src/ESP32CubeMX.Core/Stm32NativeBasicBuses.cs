using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public static partial class Stm32NativeProjectGenerator
{
    private sealed record BasicBusUse(string Instance,string Kind,string Handle,string Code);
    private static bool IsBasicBusSignal(string signal)
        => Regex.IsMatch(signal,@"^(SPI[1-6]_(SCK|MISO|MOSI)|I2C[1-5]_(SCL|SDA))$",RegexOptions.CultureInvariant);

    private static BasicBusUse[] ReadBasicBuses(Spec spec,Stm32OfficialDevice device,
        IReadOnlyDictionary<string,string> values,IReadOnlyList<PinUse> pins,ClockPlan clock)
    {
        var result=new List<BasicBusUse>();
        foreach(var group in pins.Where(p=>IsBasicBusSignal(p.Signal)).GroupBy(p=>p.Signal.Split('_')[0],Eq))
        {
            string inst=group.Key;bool spi=inst.StartsWith("SPI",StringComparison.Ordinal);
            var ip=device.Peripherals.FirstOrDefault(i=>Eq.Equals(i.Instance,inst));
            if(ip is null||!Eq.Equals(ip.Name,spi?"SPI":"I2C"))throw Bad($"Unknown serial bus instance {inst}.");
            // On the modern profiles only SPI1 has an end-to-end isolated source and clock profile.
            if(spec.Family is not ("F1" or "F4" or "H7") && !(IsModern(spec)&&inst=="SPI1"))throw Bad($"{spec.Family} serial-bus HAL profile is not implemented.");
            var actualSignals=group.Select(p=>p.Signal).ToHashSet(Eq);
            string[] required=spi?[$"{inst}_SCK",$"{inst}_MISO",$"{inst}_MOSI"]:[$"{inst}_SCL",$"{inst}_SDA"];
            if(!actualSignals.SetEquals(required))throw Bad($"{inst} needs the complete {string.Join(", ",required)} signal set.");
            string requiredMode=spi?"Full_Duplex_Master":"I2C";
            foreach(var p in group)
            {
                string? pinMode=Read(values,p.Pad+".Mode");
                if(pinMode is not null && pinMode!=requiredMode)
                    throw Bad($"{inst} pin mode '{pinMode}' is unsupported; expected {requiredMode}.");
            }
            if(spi)result.Add(ReadSpi(spec,inst,values,clock));
            else result.Add(ReadI2c(spec,inst,values,clock));
        }
        return result.ToArray();
    }
    private static void CheckExplicitBusParameters(string instance,IReadOnlyDictionary<string,string> values,params string[] supported)
    {
        var known=supported.ToHashSet(Eq);
        var keys=(Read(values,instance+".IPParameters")??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        var unsupported=keys.Where(k=>!known.Contains(k)).ToArray();
        if(unsupported.Length>0)throw Bad($"{instance} has unsupported explicit parameters: "+string.Join(",",unsupported));
    }
    private static int MacroSuffix(string? value,string prefix,int fallback,params int[] allowed)
    {
        if(value is null)return fallback;
        var m=Regex.Match(value,"^(?:"+Regex.Escape(prefix)+@")?([0-9]+)$",RegexOptions.CultureInvariant);
        if(!m.Success||!int.TryParse(m.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int n)||!allowed.Contains(n))
            throw Bad($"Unsupported value '{value}' (expected {prefix}...).");
        return n;
    }
    private static double FrequencyReadback(string raw)
    {
        var m=Regex.Match(raw.Trim(),@"^([0-9]+(?:\.[0-9]+)?(?:[Ee][+-]?[0-9]+)?)\s*([kKmM]?(?:Hz|Bits/s|bit/s|bps))?$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
        if(!m.Success||!double.TryParse(m.Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double f)||f<=0||!double.IsFinite(f))
            throw Bad($"Unsupported clock frequency readback '{raw}'.");
        string unit=m.Groups[2].Value;
        return unit.StartsWith("M",StringComparison.OrdinalIgnoreCase)?f*1_000_000:unit.StartsWith("K",StringComparison.OrdinalIgnoreCase)?f*1000:f;
    }
    private static void RequireFrequency(string? raw,double expected,string key)
    {
        if(raw is null)return;
        double observed=FrequencyReadback(raw);
        // XML may display rounded Mbit/s. A 0.5% bound permits only displayed rounding,
        // not a different clock path/prescaler.
        if(Math.Abs(observed-expected)>Math.Max(1,expected*0.005))
            throw Bad($"Confirmed {key}={observed:0.###} disagrees with generated {expected:0.###} Hz.");
    }
    private static string KernelCode(string selector,string field,string value)
        => $"  RCC_PeriphCLKInitTypeDef periphClock = {{0}};\n  periphClock.PeriphClockSelection = {selector};\n  periphClock.{field} = {value};\n  if (HAL_RCCEx_PeriphCLKConfig(&periphClock) != HAL_OK) Error_Handler();\n";

    private static BasicBusUse ReadSpi(Spec spec,string inst,IReadOnlyDictionary<string,string> v,ClockPlan c)
    {
        bool h7=spec.Family=="H7",f1=spec.Family=="F1";
        string? get(string key)=>Read(v,inst+"."+key);
        if(get("VirtualType") is not (null or "VM_MASTER")||get("Mode") is not (null or "SPI_MODE_MASTER")||
           get("Direction") is not (null or "SPI_DIRECTION_2LINES"))
            throw Bad($"{inst} supports only full-duplex SPI master in this native renderer.");
        // Active signal set already excludes a hard NSS pin. CRC/TI framing needs
        // additional protocol-specific validation and is explicitly refused.
        Pick(get("NSS"),"SPI_NSS_SOFT","SPI_NSS_SOFT");
        Pick(get("TIMode"),"SPI_TIMODE_DISABLE","SPI_TIMODE_DISABLE");
        Pick(get("CRCCalculation"),"SPI_CRCCALCULATION_DISABLE","SPI_CRCCALCULATION_DISABLE");
        bool modern=IsModern(spec);
        int[] widths=h7||modern?Enumerable.Range(4,13).ToArray():[8,16];
        int bits=MacroSuffix(get("DataSize")?.Replace("BIT","",StringComparison.Ordinal),"SPI_DATASIZE_",8,widths);
        int prescaler=MacroSuffix(get("BaudRatePrescaler"),"SPI_BAUDRATEPRESCALER_",2,2,4,8,16,32,64,128,256);
        string polarity=Pick(get("CLKPolarity"),"SPI_POLARITY_LOW","SPI_POLARITY_LOW","SPI_POLARITY_HIGH");
        string phase=Pick(get("CLKPhase"),"SPI_PHASE_1EDGE","SPI_PHASE_1EDGE","SPI_PHASE_2EDGE");
        string firstBit=Pick(get("FirstBit"),"SPI_FIRSTBIT_MSB","SPI_FIRSTBIT_MSB","SPI_FIRSTBIT_LSB");
        double kernel;string kernelCode="";
        string? kernelReadback=null;
        if(h7)
        {
            if(inst is "SPI1" or "SPI2" or "SPI3")
            {
                string selection=Pick(Read(v,"RCC.SPI123CLockSelection","RCC.Spi123ClockSelection"),"RCC_SPI123CLKSOURCE_PLL","RCC_SPI123CLKSOURCE_PLL");
                if(c.PllQHz<=0)throw Bad($"{inst} uses the PLL1 Q kernel path; enable a confirmed supported main PLL (no guessed SPI clock).");
                kernel=c.PllQHz;kernelReadback=Read(v,"RCC.SPI123Freq_Value");
                kernelCode=KernelCode("RCC_PERIPHCLK_"+inst,"Spi123ClockSelection",selection);
            }
            else if(inst=="SPI6")
            {
                string selection=Pick(Read(v,"RCC.SPI6CLockSelection","RCC.Spi6ClockSelection"),"RCC_SPI6CLKSOURCE_D3PCLK1","RCC_SPI6CLKSOURCE_D3PCLK1","RCC_SPI6CLKSOURCE_PCLK4");
                kernel=c.Apb4;kernelReadback=Read(v,"RCC.SPI6Freq_Value");
                kernelCode=KernelCode("RCC_PERIPHCLK_SPI6","Spi6ClockSelection",selection);
            }
            else throw Bad("H7 SPI4/5 kernel source is not yet reconciled with the historical CubeMX XML alias and HAL; refusing to guess.");
        }
        else
        {
            // G071 has a single APB domain; G474/L476 SPI1 is attached to APB2.
            kernel=inst=="SPI1"&&spec.Family!="G0"?c.Apb2:c.Apb1;
            if(modern)
            {
                if(Read(v,"RCC.SPI1ClockSelection","RCC.SPI1CLockSelection") is not null)
                    throw Bad("No selectable kernel clock in this SPI1 profile.");
                kernelReadback=Read(v,"RCC.SPI1Freq_Value");
            }
            if(inst is not ("SPI1" or "SPI2" or "SPI3"))throw Bad($"{inst} bus clock path is not implemented.");
        }
        if(kernel<=0)throw Bad($"{inst} kernel clock is disabled.");
        RequireFrequency(kernelReadback,kernel,inst+" kernel");
        double scl=kernel/prescaler;
        // Conservative supported clock envelopes; higher-speed MCU/board limits
        // are not inferred solely from a divider.
        if(scl>(f1?18_000_000:h7?50_000_000:40_000_000))throw Bad($"{inst} SCK exceeds this validated generator's bus profile.");
        RequireFrequency(get("CalculateBaudRate"),scl,inst+" baud readback");
        var commonParams=new List<string>{
            "VirtualType","Mode","Direction","TIMode","DataSize","FirstBit","BaudRatePrescaler","CalculateBaudRate",
            "CLKPolarity","CLKPhase","CRCCalculation","CRCPolynomial","NSS","Instance"
        };
        string advanced="";
        if(h7)
        {
            // Default hardware NSS pulse is irrelevant for software NSS. Preserve explicit
            // supported values, rather than copying inactive CRC settings into active mode.
            var fields=new (string Name,string Def,string[] Allowed)[]
            {
                ("CRCLength","SPI_CRC_LENGTH_DATASIZE",["SPI_CRC_LENGTH_DATASIZE"]),
                ("NSSPMode","SPI_NSS_PULSE_DISABLE",["SPI_NSS_PULSE_ENABLE","SPI_NSS_PULSE_DISABLE"]),
                ("NSSPolarity","SPI_NSS_POLARITY_LOW",["SPI_NSS_POLARITY_LOW","SPI_NSS_POLARITY_HIGH"]),
                ("FifoThreshold","SPI_FIFO_THRESHOLD_01DATA",["SPI_FIFO_THRESHOLD_01DATA"]),
                ("TxCRCInitializationPattern","SPI_CRC_INITIALIZATION_ALL_ZERO_PATTERN",["SPI_CRC_INITIALIZATION_ALL_ZERO_PATTERN"]),
                ("RxCRCInitializationPattern","SPI_CRC_INITIALIZATION_ALL_ZERO_PATTERN",["SPI_CRC_INITIALIZATION_ALL_ZERO_PATTERN"]),
                ("MasterSSIdleness","SPI_MASTER_SS_IDLENESS_00CYCLE",["SPI_MASTER_SS_IDLENESS_00CYCLE"]),
                ("MasterInterDataIdleness","SPI_MASTER_INTERDATA_IDLENESS_00CYCLE",["SPI_MASTER_INTERDATA_IDLENESS_00CYCLE"]),
                ("MasterReceiverAutoSusp","SPI_MASTER_RX_AUTOSUSP_DISABLE",["SPI_MASTER_RX_AUTOSUSP_DISABLE"]),
                ("MasterKeepIOState","SPI_MASTER_KEEP_IO_STATE_DISABLE",["SPI_MASTER_KEEP_IO_STATE_DISABLE","SPI_MASTER_KEEP_IO_STATE_ENABLE"]),
                ("IOSwap","SPI_IO_SWAP_DISABLE",["SPI_IO_SWAP_DISABLE"])
            };
            var adv=new StringBuilder();
            string handle="h"+inst.ToLowerInvariant();
            foreach(var field in fields)
            {
                commonParams.Add(field.Name);
                var val=Pick(get(field.Name),field.Def,field.Allowed);
                adv.AppendLine($"  {handle}.Init.{field.Name} = {val};");
            }
            advanced=adv.ToString();
        }
        if(modern)
        {
            // The three official HAL variants expose exactly these two extra Init fields.
            if(get("Instance") is string explicitInstance && explicitInstance!=inst)
                throw Bad($"SPI instance {explicitInstance} disagrees with {inst}.");
            string length=Pick(get("CRCLength"),"SPI_CRC_LENGTH_DATASIZE","SPI_CRC_LENGTH_DATASIZE");
            string pulse=Pick(get("NSSPMode"),"SPI_NSS_PULSE_DISABLE","SPI_NSS_PULSE_ENABLE","SPI_NSS_PULSE_DISABLE");
            commonParams.AddRange(["CRCLength","NSSPMode"]);
            var unknown=v.Keys.Where(k=>k.StartsWith(inst+".",StringComparison.OrdinalIgnoreCase))
                .Select(k=>k[(inst.Length+1)..]).FirstOrDefault(k=>k!="IPParameters"&&!commonParams.Contains(k,Eq));
            if(unknown is not null)throw Bad($"{inst} has unsupported parameter '{unknown}'.");
            string handle="h"+inst.ToLowerInvariant();
            advanced=$"  {handle}.Init.CRCLength = {length};\n  {handle}.Init.NSSPMode = {pulse};\n";
        }
        CheckExplicitBusParameters(inst,v,commonParams.ToArray());
        int crcPolynomial=modern?ReadInt(v,1,65535,7,inst+".CRCPolynomial"):7;
        string h="h"+inst.ToLowerInvariant();
        var body=new StringBuilder($"SPI_HandleTypeDef {h};\nvoid MX_{inst}_Init(void)\n{{\n");
        body.Append(kernelCode);
        body.AppendLine($"  /* Confirmed SPI kernel {kernel:0.###} Hz; SCK {scl:0.###} Hz */\n  __HAL_RCC_{inst}_CLK_ENABLE();");
        body.AppendLine($"  {h}.Instance = {inst};\n  {h}.Init.Mode = SPI_MODE_MASTER;\n  {h}.Init.Direction = SPI_DIRECTION_2LINES;\n  {h}.Init.DataSize = SPI_DATASIZE_{bits}BIT;\n  {h}.Init.CLKPolarity = {polarity};\n  {h}.Init.CLKPhase = {phase};\n  {h}.Init.NSS = SPI_NSS_SOFT;\n  {h}.Init.BaudRatePrescaler = SPI_BAUDRATEPRESCALER_{prescaler};\n  {h}.Init.FirstBit = {firstBit};\n  {h}.Init.TIMode = SPI_TIMODE_DISABLE;\n  {h}.Init.CRCCalculation = SPI_CRCCALCULATION_DISABLE;\n  {h}.Init.CRCPolynomial = {crcPolynomial};");
        body.Append(advanced);
        body.AppendLine($"  if (HAL_SPI_Init(&{h}) != HAL_OK) Error_Handler();\n  /* USER CODE BEGIN {inst}_Init */\n  /* USER CODE END {inst}_Init */\n}}");
        return new(inst,"SPI",h,body.ToString());
    }

    private static BasicBusUse ReadI2c(Spec spec,string inst,IReadOnlyDictionary<string,string> v,ClockPlan c)
    {
        bool f1=spec.Family=="F1",h7=spec.Family=="H7";
        string? get(string key)=>Read(v,inst+"."+key);
        Pick(get("AddressingMode"),"I2C_ADDRESSINGMODE_7BIT","I2C_ADDRESSINGMODE_7BIT");
        Pick(get("DualAddressMode"),"I2C_DUALADDRESS_DISABLE","I2C_DUALADDRESS_DISABLE");
        Pick(get("GeneralCallMode"),"I2C_GENERALCALL_DISABLE","I2C_GENERALCALL_DISABLE");
        Pick(get("NoStretchMode"),"I2C_NOSTRETCH_DISABLE","I2C_NOSTRETCH_DISABLE");
        if(ReadInt(v,0,1023,0,inst+".OwnAddress",inst+".OwnAddress1")!=0||
            ReadInt(v,0,127,0,inst+".OwnAddress2")!=0)
            throw Bad($"{inst} currently renders master-only 7-bit I2C with no own/slave address.");
        Pick(get("OwnAddress2Masks"),"I2C_OA2_NOMASK","I2C_OA2_NOMASK");
        string analog=Pick(get("Analog_Filter"),"I2C_ANALOGFILTER_ENABLE","I2C_ANALOGFILTER_ENABLE","I2C_ANALOGFILTER_DISABLE");
        int digital=ReadInt(v,0,15,0,inst+".I2C_Coeff_DF");
        if(!h7&&(analog!="I2C_ANALOGFILTER_ENABLE"||digital!=0))throw Bad($"{spec.Reference} I2C filter controls are fixed; non-default filters are unsupported.");
        var common=new List<string>{"I2C_Mode","I2C_Speed_Mode","ClockSpeed","DutyCycle","I2C_Coeff_DF","Analog_Filter",
            "NoStretchMode","AddressingMode","DualAddressMode","OwnAddress","OwnAddress1","OwnAddress2","GeneralCallMode","OwnAddress2Masks","Instance"};
        string mode=Pick(get("I2C_Speed_Mode")??get("I2C_Mode"),"I2C_Standard","I2C_Standard","I2C_Fast");
        int requested=mode=="I2C_Standard"?100_000:400_000;
        string handle="h"+inst.ToLowerInvariant();
        var body=new StringBuilder($"I2C_HandleTypeDef {handle};\nvoid MX_{inst}_Init(void)\n{{\n");
        double kernel;
        if(h7)
        {
            common.AddRange(["Timing","CustomTiming","Speed","I2C_Rise_Time","I2C_Fall_Time"]);
            if(inst is "I2C1" or "I2C2" or "I2C3" or "I2C5")
            {
                string selection=Pick(Read(v,"RCC.I2C123CLockSelection","RCC.I2c123ClockSelection"),"RCC_I2C123CLKSOURCE_D2PCLK1",
                    "RCC_I2C123CLKSOURCE_D2PCLK1","RCC_I2C1235CLKSOURCE_D2PCLK1");
                kernel=c.Apb1;
                RequireFrequency(Read(v,"RCC.I2C123Freq_Value"),kernel,inst+" kernel");
                body.Append(KernelCode("RCC_PERIPHCLK_"+inst,"I2c123ClockSelection",selection));
            }
            else if(inst=="I2C4")
            {
                string selection=Pick(Read(v,"RCC.I2C4CLockSelection","RCC.I2c4ClockSelection"),"RCC_I2C4CLKSOURCE_D3PCLK1","RCC_I2C4CLKSOURCE_D3PCLK1");
                kernel=c.Apb4;RequireFrequency(Read(v,"RCC.I2C4Freq_Value"),kernel,inst+" kernel");
                body.Append(KernelCode("RCC_PERIPHCLK_I2C4","I2c4ClockSelection",selection));
            }
            else throw Bad($"Unsupported {inst} kernel path.");
            // New TIMINGR peripheral: no guessed timing register. The confirmed
            // snapshot must supply an actual register value established for this kernel.
            string timingText=get("Timing")??throw Bad($"{inst} needs a confirmed timing-register value for its actual clock; no timing was fabricated.");
            uint timing;
            bool parsed=timingText.StartsWith("0x",StringComparison.OrdinalIgnoreCase)?
                uint.TryParse(timingText[2..],NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out timing):
                uint.TryParse(timingText,NumberStyles.None,CultureInfo.InvariantCulture,out timing);
            if(!parsed||timing==0||(timing&0x0F000000u)!=0)throw Bad($"Invalid {inst} TIMINGR value '{timingText}'.");
            int speedKHz=ReadInt(v,10,400,requested/1000,inst+".Speed");
            if((mode=="I2C_Standard"&&speedKHz>100)||(mode=="I2C_Fast"&&speedKHz>400))throw Bad($"{inst} speed does not match its selected I2C mode.");
            requested=speedKHz*1000;
            Pick(get("CustomTiming"),"Disabled","Disabled","Enabled");
            int rise=ReadInt(v,0,1000,0,inst+".I2C_Rise_Time"),fall=ReadInt(v,0,300,0,inst+".I2C_Fall_Time");
            uint presc=(timing>>28)&0xF,sclh=(timing>>8)&0xFF,scll=timing&0xFF;
            // SCLH/SCLL only describes the internal counts; analog/digital filters,
            // synchronization and physical edges add time. Check plausibility,
            // not a claim of an electrical timing proof.
            double countOnlyRate=kernel/((presc+1.0)*(sclh+scll+2.0));
            if(kernel<=0||countOnlyRate<requested*0.9||countOnlyRate>requested*1.8)
                throw Bad($"{inst} confirmed TIMINGR is incompatible with the selected speed/kernel; timing must be resolved instead of guessed.");
            body.AppendLine($"  /* Confirmed TIMINGR at kernel {kernel:0.###} Hz; configured rise/fall {rise}/{fall} ns. */");
            body.AppendLine($"  __HAL_RCC_{inst}_CLK_ENABLE();\n  {handle}.Instance = {inst};\n  {handle}.Init.Timing = 0x{timing:X8}U;");
        }
        else
        {
            if(inst is not ("I2C1" or "I2C2" or "I2C3"))throw Bad($"Unsupported {inst} kernel path.");
            kernel=c.Apb1;
            requested=ReadInt(v,10_000,400_000,requested,inst+".ClockSpeed");
            if((mode=="I2C_Standard"&&requested>100_000)||(mode=="I2C_Fast"&&requested<=100_000))
                throw Bad($"{inst} speed is inconsistent with selected standard/fast mode.");
            if(kernel<2_000_000||requested>100_000&&kernel<4_000_000)throw Bad($"{inst} PCLK1 is below HAL I2C clock limits.");
            string duty=Pick(get("DutyCycle"),"I2C_DUTYCYCLE_2","I2C_DUTYCYCLE_2","I2C_DUTYCYCLE_16_9");
            if(requested<=100_000&&duty!="I2C_DUTYCYCLE_2")throw Bad("I2C fast-mode duty-cycle parameter is not applicable at standard speed.");
            body.AppendLine($"  /* I2C PCLK1 {kernel:0.###} Hz. */\n  __HAL_RCC_{inst}_CLK_ENABLE();\n  {handle}.Instance = {inst};\n  {handle}.Init.ClockSpeed = {requested};\n  {handle}.Init.DutyCycle = {duty};");
        }
        CheckExplicitBusParameters(inst,v,common.ToArray());
        body.AppendLine($"  {handle}.Init.OwnAddress1 = 0;\n  {handle}.Init.AddressingMode = I2C_ADDRESSINGMODE_7BIT;\n  {handle}.Init.DualAddressMode = I2C_DUALADDRESS_DISABLE;\n  {handle}.Init.OwnAddress2 = 0;");
        if(h7)body.AppendLine($"  {handle}.Init.OwnAddress2Masks = I2C_OA2_NOMASK;");
        body.AppendLine($"  {handle}.Init.GeneralCallMode = I2C_GENERALCALL_DISABLE;\n  {handle}.Init.NoStretchMode = I2C_NOSTRETCH_DISABLE;\n  if (HAL_I2C_Init(&{handle}) != HAL_OK) Error_Handler();");
        if(h7)
            body.AppendLine($"  if (HAL_I2CEx_ConfigAnalogFilter(&{handle}, {analog}) != HAL_OK) Error_Handler();\n  if (HAL_I2CEx_ConfigDigitalFilter(&{handle}, {digital}) != HAL_OK) Error_Handler();");
        body.AppendLine($"  /* USER CODE BEGIN {inst}_Init */\n  /* USER CODE END {inst}_Init */\n}}");
        return new(inst,"I2C",handle,body.ToString());
    }
}
