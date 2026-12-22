using System.Diagnostics;
using System.Xml.Linq;
using ESP32CubeMX.Core;

internal static class Stm32Tests
{
    public static async Task<int> RunAsync(string output,bool compile=false)
    {
        int checks=0;
        void Check(bool value,string label)
        {
            if(!value)throw new Exception("FAIL: "+label);
            Console.WriteLine("PASS: "+label);
            checks++;
        }

        string fakeCube=Path.Combine(output,"fake-stm32cube");
        Directory.CreateDirectory(Path.Combine(fakeCube,"Drivers","CMSIS","Device","ST","STM32F4xx","Include"));
        Directory.CreateDirectory(Path.Combine(fakeCube,"Drivers","STM32F4xx_HAL_Driver","Inc"));
        File.WriteAllText(Path.Combine(fakeCube,"Drivers","CMSIS","Device","ST","STM32F4xx","Include","stm32f4xx.h"),"/* test fixture */\n");
        File.WriteAllText(Path.Combine(fakeCube,"Drivers","STM32F4xx_HAL_Driver","Inc","stm32f4xx_hal.h"),"/* test fixture */\n");
        File.WriteAllText(Path.Combine(fakeCube,"Drivers","STM32F4xx_HAL_Driver","Inc","stm32f4xx_hal_conf_template.h"),"#define HSE_VALUE 25000000U\n");

        var mcu=Stm32Catalog.Default;
        Check(mcu.Name=="STM32F407VGT6" && mcu.Pins.Length==100 && mcu.Pins.Count(p=>p.IsIo)==82 && mcu.FlashKb==1024 && mcu.RamKb==128,
            "STM32 catalog exposes the STM32F407VGT6 LQFP100 device from the official CubeMX database");
        var pa9=mcu.FindPin("PA9")!;var pb6=mcu.FindPin("PB6")!;var pa5=mcu.FindPin("PA5")!;var pa0=mcu.FindPin("PA0-WKUP")!;
        Check(Stm32Catalog.Functions(mcu,pa9).Any(f=>f.Name=="USART1_TX"&&f.Af==7)&&Stm32Catalog.IsAllowed(mcu,pa9,"GPIO_Output")&&!Stm32Catalog.IsAllowed(mcu,pa9,"SPI1_SCK"),
            "STM32 pin function menu uses the real per-pin alternate functions (PA9 USART1_TX AF7)");
        Check(pb6.Signals.Any(s=>s.Name=="I2C1_SCL"&&s.Af==4)&&pa5.Signals.Any(s=>s.Name=="SPI1_SCK"&&s.Af==5)&&pa0.Signals.Any(s=>s.Name=="ADC1_IN0"&&s.IsAnalog),
            "STM32 pin database covers I2C, SPI and ADC alternate functions and analog flags");
        Check(Stm32Catalog.Functions(mcu,pa9).Any(f=>f.Name=="USART1_TX")&&Stm32Catalog.Functions(mcu,pa9).Count(f=>f.Name=="GPIO_Input")==1,
            "pin function menu has no duplicate GPIO or peripheral entries");

        Check(Stm32Clock.TryPreset("HSE",8,168,out var clock)&&clock.Source=="PLL"&&clock.PllSource=="HSE"&&clock.PllM==8&&clock.PllN==336&&clock.PllP==2&&clock.PllQ==7,
            "STM32 clock preset chooses a valid 8 MHz HSE to 168 MHz PLL setup");
        var r=Stm32Clock.Calculate(clock);
        Check(r.Valid&&r.SysClkHz==168_000_000&&r.HclkHz==168_000_000&&r.Apb1Hz==42_000_000&&r.Apb2Hz==84_000_000&&r.Apb1TimerHz==84_000_000&&r.Apb2TimerHz==168_000_000&&r.FlashWaitStates==5,
            "STM32 clock calculation derives HCLK, APB1/APB2, timer clocks and flash latency");
        Check(Stm32Clock.TryPreset("HSI",16,168,out var hsi)&&hsi.PllSource=="HSI"&&hsi.PllM==16&&Stm32Clock.Calculate(hsi).Valid,
            "STM32 clock preset also supports the internal HSI oscillator as PLL source");
        Check(!Stm32Clock.TryPreset("HSE",8,16,out _)&&Stm32Clock.CpuChoices("HSE",8).Contains(168)&&Stm32Clock.CpuChoices("HSE",8).Contains(8)&&!Stm32Clock.CpuChoices("HSE",8).Contains(16),
            "CPU frequency choices are computed from the selected oscillator and reject impossible targets");
        var invalidClock=Stm32ProjectStore.Clone(NewProject(fakeCube));invalidClock.Clock.PllN=432;
        Check(!Stm32Clock.Calculate(invalidClock.Clock).Valid&&Stm32Clock.Calculate(invalidClock.Clock).Errors.Any(e=>e.Contains("168"))&&Stm32ProjectRules.Validate(invalidClock).Any(d=>d.Category=="时钟"),
            "STM32 clock calculator reports over-limit PLL configurations as validation errors");
        var badBus=Stm32ProjectStore.Clone(NewProject(fakeCube));badBus.Clock.Apb1Div=1;
        Check(Stm32Clock.Calculate(badBus.Clock).Errors.Any(e=>e.Contains("APB1")),"STM32 clock calculator enforces the 42 MHz APB1 limit");
        Check(Stm32Clock.Calculate(new Stm32ClockConfig{Source="HSI"}).SysClkHz==16_000_000&&Stm32Clock.Calculate(new Stm32ClockConfig{Source="HSI"}).Valid&&Stm32Clock.Calculate(new Stm32ClockConfig{Source="HSE",HseMHz=8}).SysClkHz==8_000_000,
            "STM32 clock can run directly from HSI or HSE without the PLL");
        Check(Stm32ProjectGenerator.TimerPeriods(84_000_000,1000,out int psc,out int arr)&&psc==1&&arr==41_999,"STM32 timer helper derives 16-bit PSC/ARR for 1 kHz PWM at 84 MHz");
        var manual=Stm32ProjectStore.Clone(NewProject(fakeCube));
        manual.Clock=new Stm32ClockConfig{Source="PLL",PllSource="HSE",HseMHz=12,PllM=12,PllN=240,PllP=2,PllQ=5,AhbDiv=1,Apb1Div=4,Apb2Div=2,AdcPrescaler=8};
        var manualResult=Stm32Clock.Calculate(manual.Clock);
        Check(manualResult.Valid&&manualResult.SysClkHz==120_000_000&&manualResult.Apb1Hz==30_000_000&&manualResult.Apb2Hz==60_000_000&&manualResult.FlashWaitStates==3,
            "manually entered HSE, PLL and bus divider values calculate the expected STM32 clock tree");
        var manualMain=Stm32ProjectGenerator.Render(manual)["Core/Src/main.c"];
        Check(manualMain.Contains("RCC_OscInitStruct.PLL.PLLM = 12;")&&manualMain.Contains("RCC_OscInitStruct.PLL.PLLN = 240;")&&manualMain.Contains("RCC_OscInitStruct.PLL.PLLP = RCC_PLLP_DIV2;")&&manualMain.Contains("RCC_OscInitStruct.PLL.PLLQ = 5;")&&manualMain.Contains("FLASH_LATENCY_3")&&manualMain.Contains("APB1CLKDivider = RCC_HCLK_DIV4;")&&manualMain.Contains("ADC_CLOCK_SYNC_PCLK_DIV8"),
            "manually edited clock fields are reflected exactly in generated code");
        var tooFastAdc=Stm32ProjectStore.Clone(NewProject(fakeCube));tooFastAdc.Clock.AdcPrescaler=2;
        Check(Stm32Clock.Calculate(tooFastAdc.Clock).Errors.Any(e=>e.Contains("ADC")),"STM32 clock validation enforces the 36 MHz ADC limit");
        var rtc=Stm32ProjectStore.Clone(NewProject(fakeCube));rtc.Clock.RtcSource="LSE";
        var rtcMain=Stm32ProjectGenerator.Render(rtc)["Core/Src/main.c"];
        Check(Stm32Clock.RtcHz(rtc.Clock)==32768&&rtcMain.Contains("RCC_OSCILLATORTYPE_HSE|RCC_OSCILLATORTYPE_LSE")&&rtcMain.Contains("RCC_OscInitStruct.LSEState = RCC_LSE_ON;")&&rtcMain.Contains("RCC_PeriphClkInitStruct.RTCClockSelection = RCC_RTCCLKSOURCE_LSE;"),
            "RTC low-speed clock branch enables LSE and emits the HAL RTC clock selection");
        rtc.Clock.RtcSource="HSE";rtc.Clock.RtcHseDivider=4;
        Check(Stm32Clock.RtcHz(rtc.Clock)==2_000_000&&Stm32ProjectGenerator.Render(rtc)["Core/Src/main.c"].Contains("RCC_PeriphClkInitStruct.RTCClockSelection = RCC_RTCCLKSOURCE_HSE_DIV4;"),
            "RTC can also take its clock from a divided HSE input");

        var project=NewProject(fakeCube);
        Check(Stm32ProjectRules.Validate(project).All(d=>d.Severity!="错误"),"default STM32F407 project passes validation");
        var duplicate=Stm32ProjectStore.Clone(project);duplicate.Pins.First(p=>p.Pin=="PB6").Function="USART1_TX";
        Check(Stm32ProjectRules.Validate(duplicate).Any(d=>d.Message.Contains("重复分配")),"STM32 pin validation rejects duplicate peripheral function assignments");
        var missingSignal=Stm32ProjectStore.Clone(project);missingSignal.Pins.RemoveAll(p=>p.Pin=="PB7");
        Check(Stm32ProjectRules.Validate(missingSignal).Any(d=>d.Message.Contains("I2C1")&&d.Message.Contains("SCL")),"STM32 peripheral validation requires both I2C pins");
        var badPin=Stm32ProjectStore.Clone(project);badPin.Pins.First(p=>p.Pin=="PA9").Function="SPI1_SCK";
        Check(Stm32ProjectRules.Validate(badPin).Any(d=>d.Message.Contains("不支持功能")),"STM32 pin validation rejects a function not available on that pin");
        var conflictingPull=Stm32ProjectStore.Clone(project);conflictingPull.Pins.First(p=>p.Pin=="PC13").PullUp=true;conflictingPull.Pins.First(p=>p.Pin=="PC13").PullDown=true;
        Check(Stm32ProjectRules.Validate(conflictingPull).Any(d=>d.Message.Contains("上拉和下拉")),"STM32 pin validation rejects simultaneous pull-up and pull-down");

        var files=Stm32ProjectGenerator.Render(project);
        string main=files["Core/Src/main.c"];
        Check(main.Contains("RCC_OscInitStruct.PLL.PLLM = 8;")&&main.Contains("RCC_OscInitStruct.PLL.PLLN = 336;")&&main.Contains("RCC_OscInitStruct.PLL.PLLP = RCC_PLLP_DIV2;")&&main.Contains("RCC_OscInitStruct.PLL.PLLQ = 7;")&&main.Contains("FLASH_LATENCY_5")&&main.Contains("RCC_SYSCLK_DIV1")&&main.Contains("RCC_HCLK_DIV4")&&main.Contains("RCC_HCLK_DIV2"),
            "generated main.c contains the selected STM32 system clock configuration");
        Check(main.Contains("huart1.Instance = USART1;")&&main.Contains("huart1.Init.BaudRate = 115200;")&&main.Contains("huart1.Init.Mode = UART_MODE_TX_RX;"),
            "generated code initializes the selected UART with its pins and defaults");
        Check(main.Contains("hi2c1.Instance = I2C1;")&&main.Contains("hi2c1.Init.ClockSpeed = 100000;")&&main.Contains("hspi1.Instance = SPI1;")&&main.Contains("hspi1.Init.BaudRatePrescaler = SPI_BAUDRATEPRESCALER_128;"),
            "generated code initializes I2C and computes the legal SPI baud prescaler from APB2");
        Check(main.Contains("htim1.Instance = TIM1;")&&main.Contains("htim1.Init.Prescaler = 2;")&&main.Contains("htim1.Init.Period = 55999;")&&main.Contains("HAL_TIM_PWM_Start(&htim1, TIM_CHANNEL_1)"),
            "generated code calculates timer prescaler/period and starts the selected PWM channel");
        Check(main.Contains("hadc1.Instance = ADC1;")&&main.Contains("sConfig.Channel = ADC_CHANNEL_8;")&&main.Contains("GPIO_InitStruct.Alternate = 7;")&&main.Contains("GPIO_InitStruct.Mode = GPIO_MODE_AF_OD;"),
            "generated code maps alternate functions, analog channel and open-drain I2C pins");
        Check(main.Contains("HAL_GPIO_EXTI_IRQHandler")==false,"no unused EXTI handler is emitted when no interrupt pin is configured");
        Check(files["CMakeLists.txt"].Contains("add_executable(Stm32_Test")&&files["CMakeLists.txt"].Contains("startup_stm32f407xx.s")&&files["CMakeLists.txt"].Contains("Core/Src/main.c"),
            "generated CMake project lists the STM32 startup, HAL and application sources");
        Check(files["Core/Inc/stm32f4xx_hal_conf.h"].Contains("8000000U"),"generated HAL header uses the configured HSE frequency");
        var uv=files["Stm32_Test.uvprojx"];
        var uvDoc=XDocument.Parse(uv);
        Check(uvDoc.Descendants("Device").First().Value=="STM32F407VGTx"&&uvDoc.Descendants("TargetName").First().Value=="Stm32_Test"&&uvDoc.Descendants("Define").First().Value.Contains("USE_HAL_DRIVER")&&uvDoc.Descendants("Define").First().Value.Contains("STM32F407xx"),
            "Keil project identifies the STM32F407VGTx device and correct preprocessor defines");
        var groupNames=uvDoc.Descendants("GroupName").Select(x=>x.Value).ToArray();
        Check(groupNames.Contains("Core")&&groupNames.Contains("Drivers/CMSIS")&&groupNames.Contains("Drivers/STM32F4xx_HAL_Driver")&&uvDoc.Descendants("FilePath").Any(x=>x.Value.EndsWith("Core\\Src\\main.c"))&&uvDoc.Descendants("FilePath").Any(x=>x.Value.EndsWith("startup_stm32f407xx.s"))&&uvDoc.Descendants("FilePath").Any(x=>x.Value.EndsWith("stm32f4xx_hal_uart.c")),
            "Keil project references the application, CMSIS startup and HAL source files");
        Check(!uv.Contains("STM32F4-Discovery")&&!uv.Contains("STM32F4_DISCO")&&!uv.Contains("stm32f4_discovery.c")&&uvDoc.Descendants("IncludePath").Any(x=>x.Value.Contains("Core\\Inc")),
            "generated Keil project has no leftover discovery-board dependencies and includes the generated Core/Inc");
        Check(files.ContainsKey("CMakeLists.txt")&&files.ContainsKey("Stm32_Test.uvprojx")&&files.ContainsKey("project.stmx")==false,
            "STM32 Render produces both CMake and Keil artifacts while the project file is written by Generate");

        var generated=Path.Combine(output,"stm32-project");if(Directory.Exists(generated))Directory.Delete(generated,true);
        Stm32ProjectGenerator.Generate(project,generated);
        Check(File.Exists(Path.Combine(generated,"Stm32_Test.stmx"))&&File.Exists(Path.Combine(generated,"Core","Src","main.c"))&&File.Exists(Path.Combine(generated,"Stm32_Test.uvprojx"))&&File.Exists(Path.Combine(generated,"CMakeLists.txt")),
            "Generate writes CMake, Keil and editable STM32 project files");
        var loaded=Stm32ProjectStore.Load(Path.Combine(generated,"Stm32_Test.stmx"));
        Check(loaded.Pins.Count==project.Pins.Count&&loaded.Clock.PllN==336&&loaded.Clock.HseMHz==8&&loaded.Target=="stm32f407vg"&&loaded.Pins.Single(p=>p.Pin=="PA9").Function=="USART1_TX",
            "STM32 project save/load round-trips pin and clock configuration");
        string savedMain=Path.Combine(generated,"Core","Src","main.c");string old=File.ReadAllText(savedMain);string nl=Environment.NewLine;File.WriteAllText(savedMain,old.Replace("/* USER CODE BEGIN 3 */"+nl+"    /* USER CODE END 3 */","/* USER CODE BEGIN 3 */"+nl+"    HAL_GPIO_TogglePin(GPIOC, GPIO_PIN_13);"+nl+"    /* USER CODE END 3 */"));
        Stm32ProjectGenerator.Generate(project,generated);
        Check(File.ReadAllText(savedMain).Contains("HAL_GPIO_TogglePin(GPIOC, GPIO_PIN_13);"),"STM32 regeneration preserves existing USER CODE blocks in main.c");

        var switched=Stm32ProjectStore.Clone(project);switched.GenerateCMake=false;switched.GenerateKeil=false;
        Check(Stm32ProjectRules.Validate(switched).Any(d=>d.Message.Contains("CMake")),"STM32 validation requires at least one project output format");
        switched.GenerateKeil=true;var onlyKeil=Stm32ProjectGenerator.Render(switched);
        Check(!onlyKeil.ContainsKey("CMakeLists.txt")&&onlyKeil.ContainsKey("Stm32_Test.uvprojx"),"STM32 generation can enable only Keil output independently");

        if(compile)
        {
            string? realCube=Stm32ProjectRules.FindCubeF4Path();
            if(string.IsNullOrEmpty(realCube))throw new Exception("STM32CubeF4 package not discovered for real STM32 compile");
            var build=Stm32ProjectStore.Clone(project);build.CubeF4Path=realCube;
            build.Clock.RtcSource="LSE";
            string dir=Path.Combine(output,"stm32-gcc-project");if(Directory.Exists(dir))Directory.Delete(dir,true);
            Stm32ProjectGenerator.Generate(build,dir);
            var config=await RunAsync("cmake",["-S",dir,"-B",Path.Combine(dir,"build"),"-G","Ninja","-DCMAKE_TOOLCHAIN_FILE=cmake/gcc-arm-none-eabi.cmake"],dir);
            Check(config.ExitCode==0,"CMake configures the generated STM32F407VGT6 project with ARM GCC");
            if(config.ExitCode!=0)Console.WriteLine(config.Text);
            var make=await RunAsync("cmake",["--build",Path.Combine(dir,"build")],dir);
            Check(make.ExitCode==0&&File.Exists(Path.Combine(dir,"build","Stm32_Test.bin"))&&new FileInfo(Path.Combine(dir,"build","Stm32_Test.bin")).Length>0,"ARM GCC compiles and links the generated STM32 HAL project");
            if(make.ExitCode!=0)Console.WriteLine(make.Text);
        }
        return checks;
    }

    private static Stm32ProjectConfig NewProject(string cube)
    {
        var p=Stm32ProjectRules.NewProject("Stm32_Test");
        p.CubeF4Path=cube;
        p.Pins=[
            new(){Pin="PA9",Function="USART1_TX",Label="DBG_TX"},
            new(){Pin="PA10",Function="USART1_RX",Label="DBG_RX"},
            new(){Pin="PB6",Function="I2C1_SCL",Label="SENS_SCL",PullUp=true},
            new(){Pin="PB7",Function="I2C1_SDA",Label="SENS_SDA",PullUp=true},
            new(){Pin="PA5",Function="SPI1_SCK",Label="FLASH_SCK"},
            new(){Pin="PA6",Function="SPI1_MISO",Label="FLASH_MISO"},
            new(){Pin="PA7",Function="SPI1_MOSI",Label="FLASH_MOSI"},
            new(){Pin="PA8",Function="TIM1_CH1",Label="PWM_LED"},
            new(){Pin="PB0",Function="ADC1_IN8",Label="VBAT"},
            new(){Pin="PC13",Function="GPIO_Output",Label="STATUS",InitialHigh=true},
            new(){Pin="PB2",Function="GPIO_Input",Label="TX_EN"}
        ];
        Stm32ProjectRules.SynchronizePeripherals(p);
        return p;
    }

    private static async Task<(int ExitCode,string Text)> RunAsync(string executable,IEnumerable<string> arguments,string directory)
    {
        var info=new ProcessStartInfo(executable){WorkingDirectory=directory,RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false};
        foreach(string argument in arguments)info.ArgumentList.Add(argument);
        using var process=Process.Start(info)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();await process.WaitForExitAsync();
        return (process.ExitCode,await stdout+"\n"+await stderr);
    }
}
