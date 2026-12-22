using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ESP32CubeMX.Core;

/// <summary>Generates native STM32CubeMX-style HAL projects with CMake and/or Keil MDK-ARM project files.</summary>
public static class Stm32ProjectGenerator
{
    private static readonly string[] HalSources=
    [
        "stm32f4xx_hal.c","stm32f4xx_hal_cortex.c","stm32f4xx_hal_rcc.c","stm32f4xx_hal_rcc_ex.c",
        "stm32f4xx_hal_gpio.c","stm32f4xx_hal_exti.c","stm32f4xx_hal_dma.c","stm32f4xx_hal_dma_ex.c",
        "stm32f4xx_hal_pwr.c","stm32f4xx_hal_pwr_ex.c","stm32f4xx_hal_flash.c","stm32f4xx_hal_flash_ex.c",
        "stm32f4xx_hal_uart.c","stm32f4xx_hal_i2c.c","stm32f4xx_hal_i2c_ex.c","stm32f4xx_hal_spi.c",
        "stm32f4xx_hal_adc.c","stm32f4xx_hal_adc_ex.c","stm32f4xx_hal_tim.c","stm32f4xx_hal_tim_ex.c"
    ];

    public static IReadOnlyList<string> AvailableGeneratedFiles(Stm32ProjectConfig project)
    {
        var list=new List<string>{"project.stmx","README.md","Core/Inc/main.h","Core/Src/main.c","Core/Inc/stm32f4xx_hal_conf.h"};
        if(project.GenerateCMake)list.AddRange(["CMakeLists.txt","cmake/gcc-arm-none-eabi.cmake","STM32F407VGTX_FLASH.ld"]);
        if(project.GenerateKeil)list.Add(SafeName(project.Name)+".uvprojx");
        return list;
    }

    public static string SafeName(string name)
    {
        var text=new string((name??"").Select(c=>char.IsLetterOrDigit(c)||c=='_'?c:'_').ToArray());
        if(text.Length==0)text="stm32_project";
        if(char.IsDigit(text[0]))text="_"+text;
        return text;
    }

    public static IReadOnlyDictionary<string,string> Render(Stm32ProjectConfig project,string? cubePath=null)
    {
        cubePath=string.IsNullOrWhiteSpace(cubePath)?project.CubeF4Path:cubePath!;
        var clock=Stm32Clock.Calculate(project.Clock);
        var uses=Stm32ProjectRules.EffectivePeripherals(project).OrderBy(u=>KindOrder(u.Kind)).ThenBy(u=>u.Instance,StringComparer.Ordinal).ToArray();
        string main=RenderMain(project,clock,uses);
        var files=new Dictionary<string,string>(StringComparer.Ordinal)
        {
            ["Core/Src/main.c"]=main,
            ["Core/Inc/main.h"]=RenderHeader(uses),
            ["Core/Inc/stm32f4xx_hal_conf.h"]=HalConfig(cubePath,project.Clock.HseMHz)
        };
        if(project.GenerateCMake)files.Add("CMakeLists.txt",RenderCMake(project,cubePath));
        if(project.GenerateCMake)files.Add("cmake/gcc-arm-none-eabi.cmake",Toolchain);
        if(project.GenerateCMake)files.Add("STM32F407VGTX_FLASH.ld",Linker);
        if(project.GenerateKeil)files.Add(SafeName(project.Name)+".uvprojx",RenderKeil(project,cubePath,clock,uses));
        files["README.md"]=RenderReadme(project);
        return files;
    }

    public static void Generate(Stm32ProjectConfig project,string directory)
    {
        var errors=Stm32ProjectRules.Validate(project).Where(d=>d.Severity=="错误").Select(d=>d.Message).ToArray();
        if(errors.Length>0)throw new InvalidOperationException(string.Join("\n",errors));
        var files=new Dictionary<string,string>(Render(project),StringComparer.Ordinal);
        directory=Path.GetFullPath(directory);Directory.CreateDirectory(directory);
        string mainPath=Path.Combine(directory,"Core","Src","main.c");
        if(File.Exists(mainPath)&&files.TryGetValue("Core/Src/main.c",out string? fresh))
        {
            try
            {
                var next=new UserCodeMerger(fresh);var previous=new UserCodeMerger(File.ReadAllText(mainPath));
                if(previous.HasBlocks)files["Core/Src/main.c"]=next.Merge(previous);
            }
            catch(IOException ex){throw new IOException("现有 main.c 的 USER CODE 区块无法保留，未覆盖："+ex.Message,ex);}
        }
        foreach(var (relative,contents) in files)ProjectStore.WriteAtomically(Path.Combine(directory,relative.Replace('/',Path.DirectorySeparatorChar)),contents);
        ProjectStore.WriteAtomically(Path.Combine(directory,project.stmxFileName()),System.Text.Json.JsonSerializer.Serialize(project,ProjectStore.Json));
    }

    private static string stmxFileName(this Stm32ProjectConfig project)=>Path.GetFileNameWithoutExtension(SafeName(project.Name))+".stmx";

    private static int KindOrder(string kind)=>kind switch{"UART"=>1,"I2C"=>2,"SPI"=>3,"TIM"=>4,"ADC"=>5,_=>9};
    public static string Handle(string kind,string instance)=>kind switch
    {
        "UART"=>"huart"+Number(instance),"I2C"=>"hi2c"+Number(instance),"SPI"=>"hspi"+Number(instance),
        "TIM"=>"htim"+Number(instance),"ADC"=>"hadc"+Number(instance),_=>"h"
    };
    public static string InitName(string kind,string instance)=>kind switch
    {
        "UART"=>$"MX_{instance}_UART_Init",_=>$"MX_{instance}_Init"
    };
    private static string Number(string instance)=>Regex.Match(instance,@"\d+$").Value;

    private static string RenderHeader(Stm32PeripheralUse[] uses)
    {
        var text=new StringBuilder();
        text.AppendLine("#ifndef __MAIN_H");text.AppendLine("#define __MAIN_H");text.AppendLine();text.AppendLine("#include \"stm32f4xx_hal.h\"");text.AppendLine();
        foreach(var use in uses)text.AppendLine($"extern {HandleType(use.Kind)} {Handle(use.Kind,use.Instance)};");
        if(uses.Length>0)text.AppendLine();
        text.AppendLine("void Error_Handler(void);");text.AppendLine();
        text.AppendLine("/* USER CODE BEGIN Includes */");text.AppendLine("/* USER CODE END Includes */");text.AppendLine();
        text.AppendLine("#endif /* __MAIN_H */");
        return text.ToString();
    }
    private static string HandleType(string kind)=>kind switch{"UART"=>"UART_HandleTypeDef","I2C"=>"I2C_HandleTypeDef","SPI"=>"SPI_HandleTypeDef","TIM"=>"TIM_HandleTypeDef","ADC"=>"ADC_HandleTypeDef",_=>"void"};

    private static string RenderMain(Stm32ProjectConfig project,Stm32ClockResult clock,Stm32PeripheralUse[] uses)
    {
        var s=new StringBuilder();
        s.AppendLine("/* Generated by ESP32CubeMX / STM32 配置工作台. Regenerate with care; USER CODE blocks are preserved. */");
        s.AppendLine("#include \"main.h\"");s.AppendLine();
        s.AppendLine("/* USER CODE BEGIN Includes */");s.AppendLine("/* USER CODE END Includes */");s.AppendLine();
        foreach(var use in uses)s.AppendLine(string.Join(" ",HandleType(use.Kind),Handle(use.Kind,use.Instance)+";"));
        if(uses.Length>0)s.AppendLine();
        s.AppendLine("/* USER CODE BEGIN PV */");s.AppendLine("/* USER CODE END PV */");s.AppendLine();
        s.AppendLine("void SystemClock_Config(void);");s.AppendLine("static void MX_GPIO_Init(void);");
        foreach(var use in uses)s.AppendLine($"static void {InitName(use.Kind,use.Instance)}(void);");
        s.AppendLine();s.AppendLine("/* USER CODE BEGIN 0 */");s.AppendLine("/* USER CODE END 0 */");s.AppendLine();
        s.AppendLine("int main(void)");s.AppendLine("{");
        s.AppendLine("  HAL_Init();");s.AppendLine("  SystemClock_Config();");
        s.AppendLine("  MX_GPIO_Init();");
        foreach(var use in uses)s.AppendLine($"  {InitName(use.Kind,use.Instance)}();");
        s.AppendLine("  /* USER CODE BEGIN 2 */");s.AppendLine("  /* USER CODE END 2 */");s.AppendLine();
        s.AppendLine("  while (1)");s.AppendLine("  {");s.AppendLine("    /* USER CODE BEGIN 3 */");s.AppendLine("    /* USER CODE END 3 */");s.AppendLine("  }");s.AppendLine("}");s.AppendLine();
        s.AppendLine(RenderClockConfig(project.Clock,clock));
        s.AppendLine();
        s.AppendLine("static void MX_GPIO_Init(void)");
        s.AppendLine("{");
        s.AppendLine("  GPIO_InitTypeDef GPIO_InitStruct = {0};");
        var pins=project.Pins.Where(p=>!string.IsNullOrEmpty(p.Function)).ToArray();
        var ports=pins.Select(p=>PinPort(p.Pin)).Where(p=>p.Length>0).Distinct().OrderBy(p=>p).ToArray();
        foreach(string port in ports)s.AppendLine($"  __HAL_RCC_GPIO{port}_CLK_ENABLE();");
        if(pins.Any(p=>p.Function=="GPIO_Interrupt"))s.AppendLine("  __HAL_RCC_SYSCFG_CLK_ENABLE();");
        foreach(var pin in pins)
        {
            string port=PinPort(pin.Pin),mask="GPIO_PIN_"+PinBit(pin.Pin);
            bool output=pin.Function is "GPIO_Output" or "GPIO_OpenDrain";
            if(output)s.AppendLine($"  HAL_GPIO_WritePin(GPIO{port}, {mask}, GPIO_PIN_{(pin.InitialHigh?"SET":"RESET")});");
            s.AppendLine("  GPIO_InitStruct.Pin = "+mask+";");
            s.AppendLine("  GPIO_InitStruct.Mode = "+GpioMode(pin.Function,pin.InterruptMode)+";");
            s.AppendLine("  GPIO_InitStruct.Pull = "+(pin.PullUp?"GPIO_PULLUP":pin.PullDown?"GPIO_PULLDOWN":"GPIO_NOPULL")+";");
            s.AppendLine("  GPIO_InitStruct.Speed = "+(pin.Function.StartsWith("GPIO_",StringComparison.Ordinal)?"GPIO_SPEED_FREQ_LOW":"GPIO_SPEED_FREQ_VERY_HIGH")+";");
            s.AppendLine("  GPIO_InitStruct.Alternate = "+(pin.Function.StartsWith("GPIO_",StringComparison.Ordinal)||pin.Function.StartsWith("ADC1_",StringComparison.Ordinal)?"0":AfFor(project,pin).ToString())+";");
            s.AppendLine($"  HAL_GPIO_Init(GPIO{port}, &GPIO_InitStruct);");
        }
        var interrupts=pins.Where(p=>p.Function=="GPIO_Interrupt").ToArray();
        foreach(var group in interrupts.GroupBy(p=>ExtiIrqName(int.Parse(PinBit(p.Pin)))))
        {
            s.AppendLine($"  HAL_NVIC_SetPriority({group.Key}_IRQn, 0, 0);");s.AppendLine($"  HAL_NVIC_EnableIRQ({group.Key}_IRQn);");
        }
        s.AppendLine("  /* USER CODE BEGIN MX_GPIO_Init */");s.AppendLine("  /* USER CODE END MX_GPIO_Init */");s.AppendLine("}");
        foreach(var group in interrupts.GroupBy(p=>ExtiIrqName(int.Parse(PinBit(p.Pin)))))
        {
            s.AppendLine();s.AppendLine($"void {group.Key}_IRQHandler(void)");s.AppendLine("{");
            foreach(var pin in group)s.AppendLine($"  HAL_GPIO_EXTI_IRQHandler(GPIO_PIN_{PinBit(pin.Pin)});");
            s.AppendLine("}");
        }
        foreach(var use in uses){s.AppendLine();s.Append(RenderPeripheralInit(use,clock));}
        s.AppendLine();s.AppendLine("/* USER CODE BEGIN 4 */");s.AppendLine("/* USER CODE END 4 */");s.AppendLine();
        s.AppendLine("void SysTick_Handler(void)");s.AppendLine("{");s.AppendLine("  HAL_IncTick();");s.AppendLine("}");s.AppendLine();
        s.AppendLine("void Error_Handler(void)");s.AppendLine("{");s.AppendLine("  __disable_irq();");s.AppendLine("  while (1) { }");s.AppendLine("}");s.AppendLine();
        s.AppendLine("/* USER CODE BEGIN Error_Handler */");s.AppendLine("/* USER CODE END Error_Handler */");
        return s.ToString();
    }

    private static string RenderClockConfig(Stm32ClockConfig cfg,Stm32ClockResult clock)
    {
        string sys=clock.SourceLabel switch{"HSI"=>"RCC_SYSCLKSOURCE_HSI","HSE"=>"RCC_SYSCLKSOURCE_HSE",_=>"RCC_SYSCLKSOURCE_PLLCLK"};
        string source=clock.SourceLabel switch{"HSI" or "HSE"=>clock.SourceLabel,"HSI → PLL"=>"HSI","HSE → PLL"=>"HSE",_=>"HSI"};
        bool pll=clock.PllUsed;
        string rtc=(cfg.RtcSource??"None").Trim();
        bool hseNeeded=source=="HSE"||rtc=="HSE",hsiNeeded=source=="HSI",lseNeeded=rtc=="LSE",lsiNeeded=rtc=="LSI";
        var s=new StringBuilder();
        s.AppendLine("void SystemClock_Config(void)");
        s.AppendLine("{");
        s.AppendLine("  RCC_OscInitTypeDef RCC_OscInitStruct = {0};");s.AppendLine("  RCC_ClkInitTypeDef RCC_ClkInitStruct = {0};");s.AppendLine();
        s.AppendLine("  __HAL_RCC_PWR_CLK_ENABLE();");s.AppendLine("  __HAL_PWR_VOLTAGESCALING_CONFIG(PWR_REGULATOR_VOLTAGE_SCALE1);");s.AppendLine();
        var oscillators=new List<string>();if(hseNeeded)oscillators.Add("RCC_OSCILLATORTYPE_HSE");if(hsiNeeded)oscillators.Add("RCC_OSCILLATORTYPE_HSI");if(lseNeeded)oscillators.Add("RCC_OSCILLATORTYPE_LSE");if(lsiNeeded)oscillators.Add("RCC_OSCILLATORTYPE_LSI");
        s.AppendLine("  RCC_OscInitStruct.OscillatorType = "+string.Join("|",oscillators)+";");
        if(hseNeeded)s.AppendLine("  RCC_OscInitStruct.HSEState = RCC_HSE_ON;");
        if(hsiNeeded){s.AppendLine("  RCC_OscInitStruct.HSIState = RCC_HSI_ON;");s.AppendLine("  RCC_OscInitStruct.HSICalibrationValue = RCC_HSICALIBRATION_DEFAULT;");}
        if(lseNeeded)s.AppendLine("  RCC_OscInitStruct.LSEState = RCC_LSE_ON;");
        if(lsiNeeded)s.AppendLine("  RCC_OscInitStruct.LSIState = RCC_LSI_ON;");
        if(pll)
        {
            s.AppendLine("  RCC_OscInitStruct.PLL.PLLState = RCC_PLL_ON;");
            s.AppendLine($"  RCC_OscInitStruct.PLL.PLLSource = RCC_PLLSOURCE_{source};");
            s.AppendLine($"  RCC_OscInitStruct.PLL.PLLM = {cfg.PllM};");
            s.AppendLine($"  RCC_OscInitStruct.PLL.PLLN = {cfg.PllN};");
            s.AppendLine($"  RCC_OscInitStruct.PLL.PLLP = RCC_PLLP_DIV{cfg.PllP};");
            s.AppendLine($"  RCC_OscInitStruct.PLL.PLLQ = {cfg.PllQ};");
        }
        s.AppendLine("  if (HAL_RCC_OscConfig(&RCC_OscInitStruct) != HAL_OK) Error_Handler();");s.AppendLine();
        s.AppendLine("  RCC_ClkInitStruct.ClockType = RCC_CLOCKTYPE_HCLK|RCC_CLOCKTYPE_SYSCLK|RCC_CLOCKTYPE_PCLK1|RCC_CLOCKTYPE_PCLK2;");
        s.AppendLine($"  RCC_ClkInitStruct.SYSCLKSource = {sys};");
        s.AppendLine($"  RCC_ClkInitStruct.AHBCLKDivider = RCC_SYSCLK_DIV{cfg.AhbDiv};");
        s.AppendLine($"  RCC_ClkInitStruct.APB1CLKDivider = RCC_HCLK_DIV{cfg.Apb1Div};");
        s.AppendLine($"  RCC_ClkInitStruct.APB2CLKDivider = RCC_HCLK_DIV{cfg.Apb2Div};");
        s.AppendLine($"  if (HAL_RCC_ClockConfig(&RCC_ClkInitStruct, FLASH_LATENCY_{clock.FlashWaitStates}) != HAL_OK) Error_Handler();");
        if(rtc!="None")
        {
            string rtcSelection=rtc switch{"LSI"=>"RCC_RTCCLKSOURCE_LSI","LSE"=>"RCC_RTCCLKSOURCE_LSE","HSE"=>$"RCC_RTCCLKSOURCE_HSE_DIV{cfg.RtcHseDivider}",_=>"RCC_RTCCLKSOURCE_NO_CLK"};
            s.AppendLine();s.AppendLine("  RCC_PeriphCLKInitTypeDef RCC_PeriphClkInitStruct = {0};");
            s.AppendLine("  RCC_PeriphClkInitStruct.PeriphClockSelection = RCC_PERIPHCLK_RTC;");
            s.AppendLine($"  RCC_PeriphClkInitStruct.RTCClockSelection = {rtcSelection};");
            s.AppendLine("  if (HAL_RCCEx_PeriphCLKConfig(&RCC_PeriphClkInitStruct) != HAL_OK) Error_Handler();");
        }
        s.AppendLine("}");
        return s.ToString();
    }

    private static string GpioMode(string function,string interrupt) => function switch
    {
        "GPIO_Input"=>"GPIO_MODE_INPUT","GPIO_Output"=>"GPIO_MODE_OUTPUT_PP","GPIO_OpenDrain"=>"GPIO_MODE_OUTPUT_OD",
        "GPIO_Interrupt"=>interrupt switch{"Both"=>"GPIO_MODE_IT_RISING_FALLING","Rising"=>"GPIO_MODE_IT_RISING","Falling"=>"GPIO_MODE_IT_FALLING",_=>"GPIO_MODE_IT_RISING_FALLING"},
        _ when function.StartsWith("ADC1_",StringComparison.Ordinal)=>"GPIO_MODE_ANALOG",
        _ when function.StartsWith("I2C",StringComparison.Ordinal)=>"GPIO_MODE_AF_OD",
        _=>"GPIO_MODE_AF_PP"
    };
    private static int AfFor(Stm32ProjectConfig p,Stm32PinAssignment a)=>Stm32Catalog.AlternateFunction(Stm32Catalog.Get(p.Target),Stm32Catalog.Get(p.Target).FindPin(a.Pin)!,a.Function);
    private static string ExtiIrqName(int bit)=>bit<=4?$"EXTI{bit}":bit<=9?"EXTI9_5":"EXTI15_10";
    private static string PinPort(string pin)=>pin.Length>=2?pin.Substring(1,1):"";
    private static string PinBit(string pin)=>pin.Length>=3?(int.TryParse(pin[2..],out int bit)?bit.ToString():"0"):"0";

    private static string RenderPeripheralInit(Stm32PeripheralUse use,Stm32ClockResult clock)
    {
        int n=int.TryParse(Number(use.Instance),out int number)?number:1;
        string id=Handle(use.Kind,use.Instance),fn=InitName(use.Kind,use.Instance),inst=use.Instance;
        var s=new StringBuilder();
        s.AppendLine($"static void {fn}(void)");s.AppendLine("{");
        if(use.Kind=="UART")
        {
            int baud=ReadSetting(use,"BaudRate",115200),word=ReadSetting(use,"WordLength",8),stop=ReadSetting(use,"StopBits",1),parity=ReadSetting(use,"Parity",0);
            bool tx=use.Has("TX"),rx=use.Has("RX");
            s.AppendLine($"  {id}.Instance = {inst};");
            s.AppendLine($"  {id}.Init.BaudRate = {baud};");
            s.AppendLine($"  {id}.Init.WordLength = {(word==9?"UART_WORDLENGTH_9B":"UART_WORDLENGTH_8B")};");
            s.AppendLine($"  {id}.Init.StopBits = {(stop==2?"UART_STOPBITS_2":"UART_STOPBITS_1")};");
            s.AppendLine($"  {id}.Init.Parity = {(parity==1?"UART_PARITY_EVEN":parity==2?"UART_PARITY_ODD":"UART_PARITY_NONE")};");
            s.AppendLine($"  {id}.Init.Mode = {(tx&&rx?"UART_MODE_TX_RX":tx?"UART_MODE_TX":"UART_MODE_RX")};");
            s.AppendLine($"  {id}.Init.HwFlowCtl = UART_HWCONTROL_NONE;");s.AppendLine($"  {id}.Init.OverSampling = UART_OVERSAMPLING_16;");
            s.AppendLine($"  if (HAL_UART_Init(&{id}) != HAL_OK) Error_Handler();");
        }
        else if(use.Kind=="I2C")
        {
            int hz=ReadSetting(use,"ClockHz",100000);
            s.AppendLine($"  {id}.Instance = {inst};");s.AppendLine($"  {id}.Init.ClockSpeed = {hz};");
            s.AppendLine($"  {id}.Init.DutyCycle = I2C_DUTYCYCLE_2;");s.AppendLine($"  {id}.Init.OwnAddress1 = 0;");
            s.AppendLine($"  {id}.Init.AddressingMode = I2C_ADDRESSINGMODE_7BIT;");s.AppendLine($"  {id}.Init.DualAddressMode = I2C_DUALADDRESS_DISABLE;");
            s.AppendLine($"  {id}.Init.OwnAddress2 = 0;");s.AppendLine($"  {id}.Init.GeneralCallMode = I2C_GENERALCALL_DISABLE;");
            s.AppendLine($"  {id}.Init.NoStretchMode = I2C_NOSTRETCH_DISABLE;");s.AppendLine($"  if (HAL_I2C_Init(&{id}) != HAL_OK) Error_Handler();");
        }
        else if(use.Kind=="SPI")
        {
            int hz=ReadSetting(use,"ClockHz",1000000),mode=ReadSetting(use,"Mode",0);
            double bus=n==1?clock.Apb2Hz:clock.Apb1Hz;
            int div=new[]{2,4,8,16,32,64,128,256}.FirstOrDefault(d=>bus/d<=hz,256);
            s.AppendLine($"  {id}.Instance = {inst};");s.AppendLine($"  {id}.Init.Mode = SPI_MODE_MASTER;");
            s.AppendLine($"  {id}.Init.Direction = SPI_DIRECTION_2LINES;");s.AppendLine($"  {id}.Init.DataSize = SPI_DATASIZE_8BIT;");
            s.AppendLine($"  {id}.Init.CLKPolarity = SPI_POLARITY_{(mode>=2?"HIGH":"LOW")};");
            s.AppendLine($"  {id}.Init.CLKPhase = SPI_PHASE_{((mode&1)==1?"2EDGE":"1EDGE")};");s.AppendLine($"  {id}.Init.NSS = SPI_NSS_SOFT;");
            s.AppendLine($"  {id}.Init.BaudRatePrescaler = SPI_BAUDRATEPRESCALER_{div};");s.AppendLine($"  {id}.Init.FirstBit = SPI_FIRSTBIT_MSB;");
            s.AppendLine($"  {id}.Init.TIMode = SPI_TIMODE_DISABLE;");s.AppendLine($"  {id}.Init.CRCCalculation = SPI_CRCCALCULATION_DISABLE;");
            s.AppendLine($"  {id}.Init.CRCPolynomial = 7;");s.AppendLine($"  if (HAL_SPI_Init(&{id}) != HAL_OK) Error_Handler();");
        }
        else if(use.Kind=="TIM")
        {
            int hz=ReadSetting(use,"FrequencyHz",1000),duty=ReadSetting(use,"DutyPercent",50);
            TimerPeriods(clock.TimerHzFor(inst),hz,out int psc,out int arr);
            s.AppendLine($"  {id}.Instance = {inst};");s.AppendLine($"  {id}.Init.Prescaler = {psc};");
            s.AppendLine($"  {id}.Init.CounterMode = TIM_COUNTERMODE_UP;");s.AppendLine($"  {id}.Init.Period = {arr};");
            s.AppendLine($"  {id}.Init.ClockDivision = TIM_CLOCKDIVISION_DIV1;");s.AppendLine($"  {id}.Init.RepetitionCounter = 0;");
            s.AppendLine($"  {id}.Init.AutoReloadPreload = TIM_AUTORELOAD_PRELOAD_ENABLE;");s.AppendLine($"  if (HAL_TIM_PWM_Init(&{id}) != HAL_OK) Error_Handler();");
            s.AppendLine($"  TIM_OC_InitTypeDef sConfigOC = {{0}};");s.AppendLine($"  sConfigOC.OCMode = TIM_OCMODE_PWM1;");
            s.AppendLine($"  sConfigOC.Pulse = (uint32_t)(((uint64_t)({arr}+1) * {duty}) / 100);");s.AppendLine($"  sConfigOC.OCPolarity = TIM_OCPOLARITY_HIGH;");
            s.AppendLine($"  sConfigOC.OCFastMode = TIM_OCFAST_DISABLE;");
            foreach(var pin in use.Pins.OrderBy(p=>p.Function,StringComparer.Ordinal))
            {
                string role=Stm32ProjectRules.Split(pin.Function).Role;int channel=int.Parse(role[2..]);
                s.AppendLine($"  if (HAL_TIM_PWM_ConfigChannel(&{id}, &sConfigOC, TIM_CHANNEL_{channel}) != HAL_OK) Error_Handler();");
                s.AppendLine($"  if (HAL_TIM_PWM_Start(&{id}, TIM_CHANNEL_{channel}) != HAL_OK) Error_Handler();");
            }
        }
        else if(use.Kind=="ADC")
        {
            var role=Stm32ProjectRules.Split(use.Pins[0].Function).Role;int channel=int.Parse(role[2..]);
            s.AppendLine($"  {id}.Instance = {inst};");
            s.AppendLine($"  {id}.Init.ClockPrescaler = ADC_CLOCK_SYNC_PCLK_DIV{clock.AdcPrescaler};");s.AppendLine($"  {id}.Init.Resolution = ADC_RESOLUTION_12B;");
            s.AppendLine($"  {id}.Init.ScanConvMode = DISABLE;");s.AppendLine($"  {id}.Init.ContinuousConvMode = DISABLE;");
            s.AppendLine($"  {id}.Init.ExternalTrigConvEdge = ADC_EXTERNALTRIGCONVEDGE_NONE;");s.AppendLine($"  {id}.Init.ExternalTrigConv = ADC_SOFTWARE_START;");
            s.AppendLine($"  {id}.Init.DataAlign = ADC_DATAALIGN_RIGHT;");s.AppendLine($"  {id}.Init.NbrOfConversion = 1;");
            s.AppendLine($"  {id}.Init.EOCSelection = ADC_EOC_SINGLE_CONV;");s.AppendLine($"  if (HAL_ADC_Init(&{id}) != HAL_OK) Error_Handler();");
            s.AppendLine($"  ADC_ChannelConfTypeDef sConfig = {{0}};");s.AppendLine($"  sConfig.Channel = ADC_CHANNEL_{channel};");
            s.AppendLine($"  sConfig.Rank = 1;");s.AppendLine($"  sConfig.SamplingTime = ADC_SAMPLETIME_56CYCLES;");
            s.AppendLine($"  if (HAL_ADC_ConfigChannel(&{id}, &sConfig) != HAL_OK) Error_Handler();");
        }
        s.AppendLine("}");
        return s.ToString();
    }
    private static int ReadSetting(Stm32PeripheralUse use,string key,int fallback)=>use.Settings.Parameters.TryGetValue(key,out string? text)&&int.TryParse(text,out int n)?n:fallback;

    public static bool TimerPeriods(double timerHz,int frequencyHz,out int prescaler,out int period)
    {
        prescaler=period=0;
        if(timerHz<=0||frequencyHz<=0)return false;
        double ticks=timerHz/frequencyHz;
        if(ticks<2||ticks>65536.0*65536)return false;
        prescaler=Math.Max(0,(int)Math.Ceiling(ticks/65536.0)-1);
        period=(int)Math.Round(ticks/(prescaler+1.0))-1;
        if(period<1)period=1;
        if(period>65535)return false;
        return true;
    }

    private static string RenderCMake(Stm32ProjectConfig project,string cubePath)
    {
        string name=SafeName(project.Name),path=cubePath.Replace('\\','/').TrimEnd('/');
        var hal=string.Join("\n  ",HalSources.Select(s=>$"\"${{HAL}}/Src/{s}\""));
        return $$"""
            cmake_minimum_required(VERSION 3.20)
            project({{name}} C ASM)
            set(CMAKE_C_STANDARD 11)
            set(CMAKE_C_STANDARD_REQUIRED ON)
            if(NOT DEFINED STM32_CUBE_F4_PATH)
              set(STM32_CUBE_F4_PATH "{{path}}" CACHE PATH "STM32CubeF4 package directory")
            endif()
            set(CMSIS "${STM32_CUBE_F4_PATH}/Drivers/CMSIS")
            set(DEVICE "${CMSIS}/Device/ST/STM32F4xx")
            set(HAL "${STM32_CUBE_F4_PATH}/Drivers/STM32F4xx_HAL_Driver")
            set(HAL_SOURCES
              {{hal}})
            add_executable({{name}} "Core/Src/main.c" "${DEVICE}/Source/Templates/system_stm32f4xx.c"
              "${DEVICE}/Source/Templates/gcc/startup_stm32f407xx.s" ${HAL_SOURCES})
            target_include_directories({{name}} PRIVATE "Core/Inc" "${HAL}/Inc" "${CMSIS}/Include" "${DEVICE}/Include")
            target_compile_definitions({{name}} PRIVATE USE_HAL_DRIVER STM32F407xx)
            target_compile_options({{name}} PRIVATE -mcpu=cortex-m4 -mthumb -mfpu=fpv4-sp-d16 -mfloat-abi=hard
              -ffunction-sections -fdata-sections -Os)
            target_link_options({{name}} PRIVATE -mcpu=cortex-m4 -mthumb -mfpu=fpv4-sp-d16 -mfloat-abi=hard
              -T${CMAKE_CURRENT_SOURCE_DIR}/STM32F407VGTX_FLASH.ld -Wl,--gc-sections -Wl,-Map=${CMAKE_CURRENT_BINARY_DIR}/{{name}}.map
              --specs=nano.specs --specs=nosys.specs)
            find_program(ARM_OBJCOPY arm-none-eabi-objcopy REQUIRED)
            add_custom_command(TARGET {{name}} POST_BUILD
              COMMAND "${ARM_OBJCOPY}" -O binary "$<TARGET_FILE:{{name}}>" "${CMAKE_CURRENT_BINARY_DIR}/{{name}}.bin"
              COMMAND "${ARM_OBJCOPY}" -O ihex "$<TARGET_FILE:{{name}}>" "${CMAKE_CURRENT_BINARY_DIR}/{{name}}.hex")
            """;
    }

    private static string RenderReadme(Stm32ProjectConfig project)
    {
        string name=SafeName(project.Name);
        return $"""
        # {project.Name}

        由 ESP32CubeMX 的 STM32 配置工作台生成。器件：{Stm32Catalog.Get(project.Target).Name}（LQFP100）。时钟：{project.Clock.Source} / HSE {project.Clock.HseMHz} MHz。

        ## CMake + GCC

        {project.GenerateCMake switch { true => $"在已安装 STM32CubeF4 与 arm-none-eabi-gcc 的环境中运行：\n\n```powershell\ncmake -S . -B build -G Ninja -DCMAKE_TOOLCHAIN_FILE=cmake/gcc-arm-none-eabi.cmake\ncmake --build build\n```\n\n生成物位于 `build/{name}.elf`、`build/{name}.bin` 和 `build/{name}.hex`。默认固件包路径为 `{project.CubeF4Path}`，可用 `-DSTM32_CUBE_F4_PATH=...` 覆盖。", false => "本工程未选择生成 CMake 工程。"}}

        ## Keil MDK-ARM

        {project.GenerateKeil switch { true => $"用 Keil µVision 打开 `{name}.uvprojx`，选择 STM32F407VG 设备并编译。工程引用本机的 STM32F4 Device Family Pack 与 STM32CubeF4 HAL/CMSIS 路径（`{project.CubeF4Path}`）。", false => "本工程未选择生成 Keil 工程。"}}

        ## 说明

        - `Core/Src/main.c` 的 `USER CODE BEGIN/END` 区块在重新生成时会保留。
        - 当前原生 STM32 配置支持 GPIO、UART/USART、I2C、SPI、TIM PWM 和 ADC1 单通道。
        - 引脚与外设配置保存在工程根目录的 `.stmx` 文件中。
        """;
    }

    private static string EscapeXml(string value)=>System.Security.SecurityElement.Escape(value)??value;

    private static string RenderKeil(Stm32ProjectConfig project,string cubePath,Stm32ClockResult clock,Stm32PeripheralUse[] uses)
    {
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("ESP32CubeMX.Core.Templates.stm32_keil.uvprojx")
            ?? throw new InvalidDataException("找不到 Keil 工程模板。");
        using var reader=new StreamReader(stream);
        var doc=XDocument.Parse(reader.ReadToEnd(),LoadOptions.PreserveWhitespace);
        string name=SafeName(project.Name);
        var target=doc.Root!.Element("Targets")!.Element("Target")!;
        target.Element("TargetName")!.Value=name;
        var common=target.Element("TargetOption")!.Element("TargetCommonOption")!;
        common.Element("OutputDirectory")!.Value="build_keil\\";
        common.Element("OutputName")!.Value=name;
        common.Element("ListingPath")!.Value=".\\build_keil\\";
        common.Element("Device")!.Value="STM32F407VGTx";
        var compiler=target.Element("TargetOption")!.Element("TargetArmAds")!.Element("Cads")!.Element("VariousControls")!;
        compiler.Element("Define")!.Value="USE_HAL_DRIVER,STM32F407xx";
        compiler.Element("IncludePath")!.Value=string.Join(";",["Core\\Inc",cubePath+"\\Drivers\\CMSIS\\Device\\ST\\STM32F4xx\\Include",cubePath+"\\Drivers\\STM32F4xx_HAL_Driver\\Inc"]);
        foreach(var info in doc.Root!.Descendants("targetInfo"))info.SetAttributeValue("name",name);
        var groups=target.Element("Groups")!;
        groups.RemoveNodes();
        groups.Add(MakeGroup("Core",[(nameofMain(),1,"Core\\Src\\main.c")]));
        groups.Add(MakeGroup("Drivers/CMSIS",[("system_stm32f4xx.c",1,cubePath+"\\Drivers\\CMSIS\\Device\\ST\\STM32F4xx\\Source\\Templates\\system_stm32f4xx.c"),("startup_stm32f407xx.s",2,cubePath+"\\Drivers\\CMSIS\\Device\\ST\\STM32F4xx\\Source\\Templates\\arm\\startup_stm32f407xx.s")]));
        groups.Add(MakeGroup("Drivers/STM32F4xx_HAL_Driver",HalSources.Select(s=>(s,1,cubePath+"\\Drivers\\STM32F4xx_HAL_Driver\\Src\\"+s)).ToArray()));
        var xml=doc.ToString(SaveOptions.DisableFormatting);
        return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\" ?>\n"+xml+"\n";
    }
    private static string nameofMain()=>"main.c";
    private static XElement MakeGroup(string name,(string File,int Type,string Path)[] files)=>new("Group",
        new XElement("GroupName",name),new XElement("Files",files.Select(f=>new XElement("File",new XElement("FileName",f.File),new XElement("FileType",f.Type),new XElement("FilePath",f.Path)))));

    private static string HalConfig(string cubePath,double hseMHz)
    {
        if(string.IsNullOrWhiteSpace(cubePath)||!Directory.Exists(cubePath))throw new DirectoryNotFoundException("STM32CubeF4 固件包路径不存在："+cubePath);
        string file=Path.Combine(cubePath,"Drivers","STM32F4xx_HAL_Driver","Inc","stm32f4xx_hal_conf_template.h");
        if(!File.Exists(file))throw new FileNotFoundException("找不到 stm32f4xx_hal_conf_template.h。",file);
        string text=File.ReadAllText(file);
        long hz=(long)Math.Round(hseMHz*1_000_000.0);
        return Regex.Replace(text,@"(?m)^#define\s+HSE_VALUE\s+\d+U",$"#define HSE_VALUE              {hz}U",RegexOptions.None);
    }

    private const string Toolchain="""
        set(CMAKE_SYSTEM_NAME Generic)
        set(CMAKE_SYSTEM_PROCESSOR arm)
        set(CMAKE_TRY_COMPILE_TARGET_TYPE STATIC_LIBRARY)
        set(CMAKE_C_COMPILER arm-none-eabi-gcc)
        set(CMAKE_ASM_COMPILER arm-none-eabi-gcc)
        """;

    private const string Linker="""
        ENTRY(Reset_Handler)
        MEMORY {
          FLASH (rx) : ORIGIN = 0x08000000, LENGTH = 1024K
          RAM (xrw) : ORIGIN = 0x20000000, LENGTH = 128K
        }
        _estack = ORIGIN(RAM) + LENGTH(RAM);
        SECTIONS {
          .isr_vector : { . = ALIGN(4); KEEP(*(.isr_vector)); . = ALIGN(4); } > FLASH
          .text : { . = ALIGN(4); *(.text .text*) *(.rodata .rodata*) KEEP(*(.init)) KEEP(*(.fini)) . = ALIGN(4); _etext = .; } > FLASH
          .ARM.extab : { *(.ARM.extab* .gnu.linkonce.armextab.*) } > FLASH
          .ARM.exidx : { __exidx_start = .; *(.ARM.exidx*) __exidx_end = .; } > FLASH
          .preinit_array : { PROVIDE_HIDDEN(__preinit_array_start = .); KEEP(*(.preinit_array*)) PROVIDE_HIDDEN(__preinit_array_end = .); } > FLASH
          .init_array : { PROVIDE_HIDDEN(__init_array_start = .); KEEP(*(SORT(.init_array.*))) KEEP(*(.init_array*)) PROVIDE_HIDDEN(__init_array_end = .); } > FLASH
          .fini_array : { PROVIDE_HIDDEN(__fini_array_start = .); KEEP(*(SORT(.fini_array.*))) KEEP(*(.fini_array*)) PROVIDE_HIDDEN(__fini_array_end = .); } > FLASH
          _sidata = LOADADDR(.data);
          .data : { . = ALIGN(4); _sdata = .; *(.data .data*) . = ALIGN(4); _edata = .; } > RAM AT > FLASH
          .bss (NOLOAD) : { . = ALIGN(4); _sbss = .; __bss_start__ = .; *(.bss .bss*) *(COMMON) . = ALIGN(4); _ebss = .; __bss_end__ = .; } > RAM
          ._user_heap_stack (NOLOAD) : { . = ALIGN(8); PROVIDE(end = .); PROVIDE(_end = .); . += 0x800; . += 0x1000; . = ALIGN(8); } > RAM
        }
        """;
}
