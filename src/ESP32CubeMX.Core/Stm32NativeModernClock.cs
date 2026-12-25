using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public static partial class Stm32NativeProjectGenerator
{
    private static bool IsModern(Spec spec)=>spec.Family is "G0" or "G4" or "L4";

    // Independently gate modern targets before any general (legacy-family)
    // peripheral/DMA/IRQ renderer can run. This also remains necessary as
    // the other family renderers gain new capabilities.
    private static void CheckModernScope(Spec spec,Stm32OfficialProject project,IReadOnlyDictionary<string,string> ioc)
    {
        if(project.Toolchain!="CMake")
            throw Bad($"Modern {spec.Family} native generation is currently validated for CMake/GCC only.");
        if(project.Actions.Any(a=>a.Kind is Stm32OfficialActionKind.DmaAdd or Stm32OfficialActionKind.DmaDelete
            or Stm32OfficialActionKind.DmaFlow or Stm32OfficialActionKind.DmaParameter
            or Stm32OfficialActionKind.NvicEnable or Stm32OfficialActionKind.NvicDisable
            or Stm32OfficialActionKind.NvicPriorityGroup or Stm32OfficialActionKind.NvicPriority
            or Stm32OfficialActionKind.NvicSubpriority or Stm32OfficialActionKind.NvicHandler
            or Stm32OfficialActionKind.NvicFreeRtos))
            throw Bad($"Modern {spec.Family} native generation cannot emit customized DMA or NVIC actions.");
        var permitted=new HashSet<string>(["RCC","PWR","SYS","DEBUG","GPIO","NVIC","USART1","SPI1"],Eq);
        bool hasSpiPins=ioc.Any(k=>k.Key.EndsWith(".Signal",StringComparison.Ordinal)&&k.Value.StartsWith("SPI1_",StringComparison.Ordinal));
        foreach(var mode in project.ConfirmedPeripheralModes??new(Eq))
            if((mode.Value?.Length??0)>0&&(!permitted.Contains(mode.Key)||
                mode.Key=="USART1"&&mode.Value!.Any(x=>x!="Asynchronous") ||
                mode.Key=="SPI1"&&mode.Value!.Any(x=>x!="Full_Duplex_Master")))
                throw Bad($"Modern {spec.Family} native generation has not implemented {mode.Key}: only basic GPIO, asynchronous USART1 and full-duplex SPI1 master are supported.");
        foreach(var (key,value) in ioc)
        {
            if(Regex.IsMatch(key,@"^Mcu\.IP[0-9]+$",RegexOptions.CultureInvariant)&&!permitted.Contains(value))
                throw Bad($"Modern {spec.Family} native generation cannot emit peripheral '{value}'.");
            if((key.StartsWith("Dma.",StringComparison.OrdinalIgnoreCase)||
                key.StartsWith("DMA.",StringComparison.OrdinalIgnoreCase))&&value is not ("" or "0"))
                throw Bad($"Modern {spec.Family} native generation cannot emit DMA.");
            if(key.StartsWith("NVIC.",StringComparison.OrdinalIgnoreCase)&&key.EndsWith("_IRQn",StringComparison.OrdinalIgnoreCase))
            {
                string irq=key[5..^5];var parts=value.Split(':');
                if(irq=="SysTick")continue;
                if(irq is not ("NonMaskableInt" or "HardFault" or "MemoryManagement" or "BusFault" or "UsageFault" or "SVCall" or "DebugMonitor" or "PendSV"))
                {
                    if(parts[0].Equals("true",StringComparison.OrdinalIgnoreCase))
                        throw Bad($"Modern {spec.Family} native generation cannot emit IRQ {irq}.");
                    continue;
                }
                if(parts.Length<3||!parts[0].Equals("true",StringComparison.OrdinalIgnoreCase)||parts[1]!="0"||parts[2]!="0")
                    throw Bad($"Modern {spec.Family} native generation cannot emit custom core IRQ {irq}.");
            }
            if(spec.Family=="G0" && (key is "SYS.Pin_Remapping_9_11" or "SYS.Pin_Remapping_10_12") &&
                value is not ("" or "__NULL"))
                throw Bad($"G071 reset-map pin profile cannot emit {key}={value}.");
            if(key.StartsWith("SPI1.",StringComparison.Ordinal)&&hasSpiPins)continue; // field/mode checks in ReadSpi
            if(Regex.IsMatch(key,@"^(ADC[0-9]*|SPI[0-9]+|I2C[0-9]+|TIM[0-9]+|FDCAN[0-9]+)\.",RegexOptions.CultureInvariant)&&!string.IsNullOrWhiteSpace(value))
                throw Bad($"Modern {spec.Family} native generation cannot emit '{key}'.");
        }
    }
    // Reset kernel-clock topology from the corresponding official RCC device XML
    // and CMSIS/HAL. Explicit alternative kernel selections are not inferred from frequency.
    private static void CheckModernUartClock(Spec spec,IReadOnlyDictionary<string,string> v,string inst)
    {
        if(inst is not ("USART1" or "USART2" or "USART3" or "UART4" or "UART5"))
            throw Bad($"Modern-family {inst} has no verified UART clock profile.");
        var bus=spec.Family!="G0"&&inst=="USART1"?"PCLK2":"PCLK1";
        var actual=Read(v,"RCC."+inst+"CLockSelection");
        if(actual is not null && actual!=$"RCC_{inst}CLKSOURCE_{bus}")
            throw Bad($"Non-default {inst} kernel clock '{actual}' needs an additional renderer.");
    }

    // First independent modern-family clock profile: nominal reset HSI/MSI and
    // confirmed bus dividers. More PLL, external oscillators and auxiliary clock
    // outputs require validated family-specific generation, not a generic guess.
    private static ClockPlan ReadModernClock(Spec spec,IReadOnlyDictionary<string,string> v)
    {
        bool g0=spec.Family=="G0",l4=spec.Family=="L4";
        string? field(params string[] keys)=>Read(v,keys.Select(k=>"RCC."+k).ToArray());
        string nominal=l4?"RCC_SYSCLKSOURCE_MSI":"RCC_SYSCLKSOURCE_HSI";
        string source=field("SYSCLKSource")??nominal;
        if(source!=nominal)
            throw Bad($"Native {spec.Family} clock rendering currently supports {nominal}, not '{source}'.");
        void RequireDefault(string key,params string[] accepted)
        {
            var value=field(key);
            if(value is not null&&!accepted.Contains(value,StringComparer.Ordinal))
                throw Bad($"Modern clock option RCC.{key}={value} is not implemented.");
        }
        RequireDefault("PWR_Regulator_Voltage_Scale","PWR_REGULATOR_VOLTAGE_SCALE1");
        RequireDefault("HSEState","RCC_HSE_OFF");
        RequireDefault("LSEState","RCC_LSE_OFF");
        RequireDefault("LSIState","RCC_LSI_OFF");
        RequireDefault("HSI48State","RCC_HSI48_OFF");
        RequireDefault("PLLState","RCC_PLL_OFF","RCC_PLL_NONE");
        RequireDefault("HSIState",l4?"RCC_HSI_OFF":"RCC_HSI_ON");
        if(l4)RequireDefault("MSIState","RCC_MSI_ON");
        foreach(var key in new[]{"PLLUsed","PLL2Used","PLL3Used","PLLSAI1Used","PLLSAI2Used","MCO1Enable","MCO2Enable",
            "EnableLSERTC","EnableHSERTCDevisor","EnableExtClockForI2S","I2SEnable"})
            RequireDefault(key,"false","False","0","DISABLE","Disabled");
        RequireDefault("Cortex_Div","SYSTICK_CLKSOURCE_HCLK");
        foreach(var key in new[]{"PWR.VoltageScale","PWR.VOS","PWR.VoltageScaling","PWR.RegulatorVoltageScale"})
            if(Read(v,key) is string scale && scale is not ("PWR_REGULATOR_VOLTAGE_SCALE1" or "1" or "VOS1"))
                throw Bad($"Unsupported modern-family voltage scaling '{scale}'.");
        if(Read(v,"PWR.IPParameters") is string pwr &&
            pwr.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Any(k=>k is not ("VoltageScale" or "VOS" or "VoltageScaling" or "RegulatorVoltageScale")))
            throw Bad("Modern-family PWR parameter needs an additional renderer.");
        if(v.ContainsKey("RCC.RTCClockSelection")&&field("RTCClockSelection") is not (null or "RCC_RTCCLKSOURCE_NO_CLK"))
            throw Bad("Explicit RTC clock is not implemented by modern-family generation.");
        if(Read(v,"RCC.HSI_VALUE") is string hsi && hsi!="16000000")
            throw Bad("Modern-family HSI nominal frequency must be 16 MHz.");
        int vddMv=3300;
        if(Read(v,"PCC.Vdd") is string supply)
        {
            if(!double.TryParse(supply,NumberStyles.Float,CultureInfo.InvariantCulture,out var voltage)||voltage<2.7||voltage>3.6)
                throw Bad("Modern profile supports only 2.7 to 3.6 V supply.");
            vddMv=(int)Math.Round(voltage*1000);
        }
        int Div(string key,int fallback,params int[] allowed)
        {
            string? s=field(key);if(s is null)return fallback;
            var m=Regex.Match(s,@"^(?:[A-Z0-9_]*DIV)?([0-9]+)$",RegexOptions.CultureInvariant);
            if(!m.Success||!int.TryParse(m.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int n)||!allowed.Contains(n))
                throw Bad($"Unsupported RCC.{key}={s}.");
            return n;
        }
        int hsiDiv=g0?Div("HSISYSCLKDivider",1,1,2,4,8,16,32,64,128):1;
        if(!g0)RequireDefault("HSISYSCLKDivider","RCC_HSI_DIV1","1");
        if(l4)RequireDefault("MSIClockRange","RCC_MSIRANGE_6","6");
        var ahb=Div("AHBCLKDivider",1,1,2,4,8,16,64,128,256,512);
        var apb1=Div("APB1CLKDivider",1,1,2,4,8,16);
        var apb2=g0?apb1:Div("APB2CLKDivider",1,1,2,4,8,16);
        if(g0)RequireDefault("APB2CLKDivider","RCC_HCLK_DIV1","1");
        long sys=l4?4_000_000:16_000_000/hsiDiv,hclk=sys/ahb,p1=hclk/apb1,p2=hclk/apb2;
        void Match(long actual,params string[] keys)
        {
            var raw=field(keys);
            if(raw is null||!double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out double n)||!double.IsFinite(n)||Math.Abs(n-actual)>1)
                throw Bad($"Missing/mismatched modern clock readback {keys[0]}={raw}, rendered {actual} Hz.");
        }
        Match(sys,"SYSCLKFreq_VALUE","SYSCLKFreq_Value");
        Match(hclk,"HCLKFreq_Value","AHBFreq_Value");
        Match(p1,g0?"APBFreq_Value":"APB1Freq_Value");
        if(!g0)Match(p2,"APB2Freq_Value");
        RequireDefault("FLatency","FLASH_LATENCY_0","0");
        int tick=g0?3:15;
        if(g0&&Read(v,"NVIC.PriorityGroup") is not null)
            throw Bad("Cortex-M0+ has no NVIC priority grouping.");
        if(Read(v,"NVIC.SysTick_IRQn") is string irq)
        {
            var parts=irq.Split(':');
            if(parts.Length<3||!Eq.Equals(parts[0],"true")||!int.TryParse(parts[1],out int priority)||priority<0||priority>tick||parts[2]!="0")
                throw Bad("Unsupported modern SysTick priority.");
            tick=priority;
        }
        var sb=new StringBuilder();
        sb.AppendLine("void SystemClock_Config(void)\n{\n  RCC_OscInitTypeDef osc = {0};\n  RCC_ClkInitTypeDef clk = {0};");
        sb.AppendLine("  __HAL_RCC_PWR_CLK_ENABLE();\n  if (HAL_PWREx_ControlVoltageScaling(PWR_REGULATOR_VOLTAGE_SCALE1) != HAL_OK) Error_Handler();");
        if(l4)
        {
            RequireDefault("MSICalibrationValue","RCC_MSICALIBRATION_DEFAULT","0");
            sb.AppendLine("  osc.OscillatorType = RCC_OSCILLATORTYPE_MSI;\n  osc.MSIState = RCC_MSI_ON;\n  osc.MSIClockRange = RCC_MSIRANGE_6;\n  osc.MSICalibrationValue = RCC_MSICALIBRATION_DEFAULT;");
        }
        else
        {
            RequireDefault("HSICalibrationValue","RCC_HSICALIBRATION_DEFAULT","64");
            sb.AppendLine("  osc.OscillatorType = RCC_OSCILLATORTYPE_HSI;\n  osc.HSIState = RCC_HSI_ON;\n  osc.HSICalibrationValue = RCC_HSICALIBRATION_DEFAULT;");
            if(g0)sb.AppendLine($"  osc.HSIDiv = RCC_HSI_DIV{hsiDiv};");
        }
        sb.AppendLine("  osc.PLL.PLLState = RCC_PLL_NONE;\n  if (HAL_RCC_OscConfig(&osc) != HAL_OK) Error_Handler();");
        sb.AppendLine("  clk.ClockType = RCC_CLOCKTYPE_SYSCLK | RCC_CLOCKTYPE_HCLK | RCC_CLOCKTYPE_PCLK1"+(g0?";":" | RCC_CLOCKTYPE_PCLK2;"));
        sb.AppendLine($"  clk.AHBCLKDivider = RCC_SYSCLK_DIV{ahb};\n  clk.APB1CLKDivider = RCC_HCLK_DIV{apb1};");
        if(!g0)sb.AppendLine($"  clk.APB2CLKDivider = RCC_HCLK_DIV{apb2};");
        sb.AppendLine($"  clk.SYSCLKSource = {source};\n  if (HAL_RCC_ClockConfig(&clk, FLASH_LATENCY_0) != HAL_OK) Error_Handler();");
        sb.AppendLine("  /* USER CODE BEGIN SystemClock */\n  /* USER CODE END SystemClock */\n}");
        long hse=ReadInt(v,1_000_000,50_000_000,8_000_000,"RCC.HSE_VALUE");
        long lse=ReadInt(v,1,1_000_000,32768,"RCC.LSE_VALUE");
        long lsi=ReadInt(v,1,100_000,32000,"RCC.LSI_VALUE");
        int hseTimeout=ReadInt(v,1,60000,100,"RCC.HSE_Timout","RCC.HSETimeout");
        int lseTimeout=ReadInt(v,1,120000,5000,"RCC.LSE_Timout","RCC.LSETimeout");
        return new(sb.ToString(),hse,lse,sys,hclk,p1,p2,tick,lsi,hseTimeout,lseTimeout,vddMv,p1,0);
    }
}
