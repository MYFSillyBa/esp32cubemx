using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ESP32CubeMX.Core;
using ESP32CubeMX.Updater;

int checks=0;
void Check(bool value,string label){if(!value)throw new Exception("FAIL: "+label);Console.WriteLine("PASS: "+label);checks++;}
bool Errors(ProjectConfig p)=>ConfigValidator.Validate(p).Any(d=>d.Severity=="错误");
var output=Path.GetFullPath(args.FirstOrDefault()??Path.Combine(Path.GetTempPath(),"ESP32CubeMX-tests-"+Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(output);
if(args.Any(a=>a.Contains("-official",StringComparison.Ordinal)||a.StartsWith("--backend-queue",StringComparison.Ordinal)||a.StartsWith("--peripheral-disabled-reload",StringComparison.Ordinal)||a=="--system-group-remaining"))
    throw new NotSupportedException("Historical live CubeMX/Java tests are retired. Use --native-transaction, static catalog and NativeClockChecks/NativeGenerationSmoke.");
if(args.Contains("--native-mode-rules")) { Console.WriteLine($"{await Stm32NativeModeRuleChecks.Run()} native mode-rule checks passed."); return; }
if(args.Contains("--native-project-copy")) { Console.WriteLine($"{Stm32ProjectCopyChecks.Run()} native deep-copy checks passed."); return; }
if(args.Contains("--native-exti")) { Console.WriteLine($"{Stm32NativeExtiChecks.Run()} native EXTI checks passed."); return; }
if(args.Contains("--native-transaction")) { Console.WriteLine($"{await Stm32NativeTransactionTests.Run()} native transaction checks passed."); return; }
if(args.Contains("--system-group-remaining")) { Console.WriteLine($"{await Stm32SystemGroupTests.RunRemainingAsync(output)} independent system groups remaining checks passed.");return; }
if(args.Contains("--system-group-only")) { Console.WriteLine($"{Stm32SystemGroupTests.Run()} system group logic checks passed."); return; }
if(args.Contains("--system-group-catalog")||args.Contains("--system-group-official")) { Console.WriteLine($"{await Stm32SystemGroupTests.RunOfficialAsync(output,args.Contains("--system-group-official"))} official system group checks passed.");return; }
if(args.Contains("--batch-mode-only")) { Console.WriteLine($"{Stm32BatchModeTests.Run()} batch mode checks passed."); return; }
if(args.Contains("--batch-mode-official")) { Console.WriteLine($"{await Stm32BatchModeTests.RunOfficialAsync(output)} official batch mode checks passed.");return; }
if(args.FirstOrDefault(a=>a.StartsWith("--clock-generate-official=",StringComparison.Ordinal)) is string generateFixture)
{
    var firmware=args.FirstOrDefault(a=>a.StartsWith("--clock-generate-firmware=",StringComparison.Ordinal))?["--clock-generate-firmware=".Length..];
    if(string.IsNullOrWhiteSpace(firmware))throw new ArgumentException("Specify --clock-generate-firmware=<installed H7 firmware package directory>.");
    Console.WriteLine($"{await Stm32ClockGenerateTests.RunOfficialAsync(output,generateFixture["--clock-generate-official=".Length..],firmware)} official H743 clock generation checks passed.");
    return;
}
if(args.Contains("--clock-change-only")) { Console.WriteLine($"{Stm32ClockChangeTests.Run()} clock change checks passed."); return; }
if(args.FirstOrDefault(a=>a.StartsWith("--clock-hsi-official=",StringComparison.Ordinal)) is string hsiFixture)
{ Console.WriteLine($"{await Stm32ClockChangeTests.RunHsiAsync(output,hsiFixture["--clock-hsi-official=".Length..])} official HSI clock checks passed."); return; }
if(args.FirstOrDefault(a=>a.StartsWith("--clock-change-official=",StringComparison.Ordinal)) is string clockFixture)
{ Console.WriteLine($"{await Stm32ClockChangeTests.RunOfficialAsync(output,clockFixture["--clock-change-official=".Length..])} official clock change checks passed."); return; }
if(args.Contains("--stm32-clock-number-only")) { Console.WriteLine($"{Stm32ClockNumberTests.Run()} integer clock input checks passed."); return; }
if(args.Contains("--stm32-context-only"))
{
    int contextChecks=await Stm32ContextAndClockTests.RunAsync(Path.Combine(output,"contexts"),args.Contains("--stm32-official"));
    Console.WriteLine($"{contextChecks} context and clock checks passed.");
    return;
}
if(args.Contains("--pin-alias-official")) { int passed=await Stm32PinWorkflowTests.AliasOfficialAsync(output,args.FirstOrDefault(a=>a.StartsWith("--pin-alias-case=",StringComparison.Ordinal))?["--pin-alias-case=".Length..]); Console.WriteLine($"{passed} official pin alias cases passed."); return; }
if(args.Contains("--pin-catalog")) { Stm32PinWorkflowTests.CheckCatalog(output); return; }
if(args.FirstOrDefault(a=>a.StartsWith("--peripheral-disabled-reload=",StringComparison.Ordinal)) is string reloadCase)
{ Console.WriteLine($"{await Stm32PeripheralModeTests.CheckDisabledReloadAsync(output,reloadCase["--peripheral-disabled-reload=".Length..])} official save/reopen and generation checks passed."); return; }
if(args.Contains("--peripheral-pwm-official")) { Console.WriteLine($"{await Stm32PeripheralModeTests.RunPwmAsync(output)} official PWM mode checks passed."); return; }
if(args.Contains("--peripheral-mode-only"))
{
    int modeChecks=await Stm32PeripheralModeTests.RunAsync(output,args.Contains("--stm32-pin-official")||args.Contains("--stm32-official"),args.Contains("--peripheral-mode-chain"));
    Console.WriteLine($"{modeChecks} peripheral mode checks passed.");return;
}
if(args.Contains("--pin-workflow-only"))
{
    int pinChecks=await Stm32PinWorkflowTests.RunAsync(output,args.Contains("--stm32-pin-official")||args.Contains("--stm32-official"));
    Console.WriteLine($"{pinChecks} pin workflow checks passed.");
    return;
}

string FakeSdk(string version)
{
    string[] parts=version.TrimStart('v').Split('.');
    string dir=Path.Combine(output,"fake-sdks",version);
    Directory.CreateDirectory(Path.Combine(dir,"tools","cmake"));
    File.WriteAllText(Path.Combine(dir,"tools","idf.py"),"# version-test sentinel\n");
    File.WriteAllText(Path.Combine(dir,"tools","cmake","version.cmake"),$"set(IDF_VERSION_MAJOR {parts[0]})\nset(IDF_VERSION_MINOR {parts[1]})\nset(IDF_VERSION_PATCH {parts[2]})\n");
    return dir;
}
string fake52=FakeSdk("v5.2.7"),fake55=FakeSdk("v5.5.4"),fake61=FakeSdk("v6.1.1");
string projectSdk=SdkRunner.Discover()??fake55;
Check(IdfVersionSupport.TryGetProfile("v5.2.7",out var profile52)&&!profile52.UsesGranularDriverComponents&&!profile52.IsSixOrNewer,"IDF 5.2 version profile");
Check(IdfVersionSupport.TryGetProfile("v5.3.6",out var profile53)&&profile53.UsesGranularDriverComponents&&!profile53.IsSixOrNewer,"IDF 5.3 version profile");
Check(IdfVersionSupport.TryGetProfile("v6.1.1",out var profile61)&&profile61.UsesGranularDriverComponents&&profile61.IsSixOrNewer,"IDF 6.1 version profile");
Check(!IdfVersionSupport.IsSupported("v5.1.6")&&!IdfVersionSupport.IsSupported("v6.2-beta1"),"unsupported IDF versions rejected");
Check(IdfVersionSupport.SupportsTarget("v5.2.7","esp32s3")&&!IdfVersionSupport.SupportsTarget("v5.2.7","esp32c5")&&IdfVersionSupport.SupportsTarget("v5.5.4","esp32c5")&&IdfVersionSupport.SupportsTarget("v6.1.1","esp32c61"),"IDF target support matrix");
Check(EspIdfInstaller.VersionOptions.All(option=>IdfVersionSupport.IsSupported(option.Version)),"all offered IDF versions have an adaptation profile");
string renderedConfig=EspIdfInstaller.RenderConfig(Path.Combine(output,"eim-config-test"),EspIdfInstaller.Mirror,"v5.5.4");
Check(renderedConfig.Contains("idf_versions = [\"v5.5.4\"]")&&renderedConfig.Contains("target = [\"all\"]")&&renderedConfig.Contains("mirror = \"https://dl.espressif.cn/github_assets\"")&&renderedConfig.Contains("idf_mirror = \"https://git.espressif.com.cn\"")&&renderedConfig.Contains("non_interactive = true")&&renderedConfig.Contains("install_all_prerequisites = true"),"EIM configuration selects domestic mirrors and non-interactive installation");
Check(ChipCatalog.All.Count==13,"13 ESP-IDF targets including preview families");
foreach(var chip in ChipCatalog.All)
    Check(chip.Pins.Select(p=>p.Number).Distinct().Count()==chip.Pins.Count && Errors(new(){Target=chip.Target,CpuFrequencyMHz=chip.CpuFrequenciesMHz.Max(),SdkPath=chip.Target=="esp32s31"?fake61:fake55})==(chip.Target is "esp32h4" or "esp32h21"),chip.Target+" catalog");
Check(PackageCatalog.All.Count>=50,"expanded physical and ordering-code catalog");
foreach(var package in PackageCatalog.All)
    Check(package.Pins.Select(p=>p.Number).Distinct().Count()==package.Pins.Count&&package.Pins.Count>0,package.Id+" physical pad numbering");
Check(PackageCatalog.ForTarget("esp32s3").First().Pins.Single(p=>p.Number==5).Gpio==0,"S3 physical pad 5 maps to GPIO0");
foreach(var package in PackageCatalog.All)
{
    var g=package.Geometry;
    Check(g.WidthMm>0&&g.HeightMm>0&&g.PitchMm>0&&package.Pins.All(p=>{var land=package.GetPadGeometry(p);return double.IsFinite(land.Xmm)&&double.IsFinite(land.Ymm)&&land.WidthMm>0&&land.HeightMm>0;}),package.Id+" physical body and lands");
}
Check(PackageCatalog.ForTarget("esp32s31").First().Pins.Count==81&&PackageCatalog.ForTarget("esp32s31").First().Pins.Count(p=>p.IsExposedGpio)==60,"ESP32-S31 official QFN80 mapping");
Check(PackageCatalog.ForTarget("esp32h4").First().Pins.Count==57&&!PackageCatalog.ForTarget("esp32h4").First().HasVerifiedPinout,"H4 footprint preview with unknown pin functions");
var moduleProject=new ProjectConfig{PackageId="esp32s3-wroom1",SdkPath=fake55,Pins=[new(){Pin=33,Function="GPIO_Output"}]};
Check(Errors(moduleProject),"S3 WROOM-1 prohibits unexposed GPIO33");
var invalid=new ProjectConfig{Target="esp32",CpuFrequencyMHz=240,SdkPath=fake55,Pins=[new(){Pin=34,Function="GPIO_Output"}]};
Check(Errors(invalid),"ESP32 GPIO34 output blocked");
invalid.Pins=[new(){Pin=6,Function="GPIO_Input"}];Check(Errors(invalid),"Flash pin blocked");
invalid.Pins=[new(){Pin=4,Function="GPIO_Output"},new(){Pin=4,Function="GPIO_Input"}];Check(Errors(invalid),"pin collision");
var octal=new ProjectConfig{OctalMemory=true,SdkPath=fake55,Pins=[new(){Pin=35,Function="GPIO_Output"}]};Check(Errors(octal),"S3 Octal reserved pins");
var invalidPartitions=new ProjectConfig { SdkPath=fake55,Partitions=[new(){Name="factory",Type="app",Subtype="factory",Offset="0x9000",Size="1M"}] };
Check(Errors(invalidPartitions),"partition alignment");
var project=new ProjectConfig
{
    Name="mx_smoke",SdkPath=projectSdk,
    Pins=[new(){Pin=4,Function="GPIO_Output"},new(){Pin=5,Function="GPIO_Input",PullUp=true},new(){Pin=6,Function="UART1_TX"},new(){Pin=7,Function="UART1_RX"},new(){Pin=8,Function="I2C0_SDA",PullUp=true},new(){Pin=9,Function="I2C0_SCL",PullUp=true},new(){Pin=10,Function="SPI2_SCLK"},new(){Pin=11,Function="SPI2_MOSI"},new(){Pin=12,Function="SPI2_MISO"},new(){Pin=13,Function="SPI2_CS"},new(){Pin=14,Function="LEDC0_PWM"},new(){Pin=1,Function="ADC1_CH0"}],
    Peripherals=[new(){Kind="GPTimer",Instance="GPTimer0"}],
    Tasks=[new(){Name="worker0"}]
};
Check(!Errors(project),"mixed peripheral configuration");
Check(ConfigValidator.SuggestPin(project,"UART2_TX") is int suggested&&project.Pins.All(p=>p.Pin!=suggested),"automatic pin chooses unused GPIO");
string generated=Path.Combine(output,"firmware");
ProjectGenerator.Generate(project,generated);
Check(File.Exists(Path.Combine(generated,"components","esp32mx_config","esp32mx.c")),"code generation");
var loaded=ProjectStore.Load(Path.Combine(generated,"project.espmx"));Check(loaded.Pins.Count==project.Pins.Count,"project serialization");
string main=Path.Combine(generated,"main","main.c");File.AppendAllText(main,"\n/* preserved user code */\n");
var mainPreview=ProjectGenerator.Render(project)["main/main.c"];
Check(mainPreview.StartsWith("/*\n * Generated by ESP32CubeMX / 由 ESP32CubeMX 生成")&&mainPreview.Contains("void app_main(void)")&&mainPreview.Contains("esp32mx_init();")&&mainPreview.Contains("USER CODE BEGIN Application"),"bilingual main entry in generation preview");
Check(ProjectGenerator.Render(project)["main/CMakeLists.txt"].Contains("应用组件构建配置")&&ProjectGenerator.Render(project)["components/esp32mx_config/include/esp32mx.h"].Contains("初始化接口和外设句柄"),"bilingual component and header comments");
ProjectGenerator.Generate(project,generated);Check(File.ReadAllText(main).Contains("preserved user code"),"regeneration preserves application");
string generatedCode=Path.Combine(generated,"components","esp32mx_config","esp32mx.c");
string code=File.ReadAllText(generatedCode);File.AppendAllText(generatedCode,"\n/* manual edit */");
try{ProjectGenerator.Generate(project,generated);Check(false,"manual edit conflict");}catch(IOException){Check(true,"manual edit conflict");}
File.WriteAllText(generatedCode,code);
string custom=code.Replace("/* USER CODE END Declarations */","static int user_counter __attribute__((unused));\n/* USER CODE END Declarations */");
File.WriteAllText(generatedCode,custom);
project.Pins.Single(p=>p.Pin==4).InitialHigh=true;
ProjectGenerator.Generate(project,generated);
Check(File.ReadAllText(generatedCode).Contains("static int user_counter")&&File.ReadAllText(generatedCode).Contains("gpio_set_level(4, 1)"),"regeneration merges user blocks while updating generated GPIO");
string mergedCode=File.ReadAllText(generatedCode);
File.WriteAllText(generatedCode,mergedCode.Replace("/* USER CODE END Declarations */","/* USER CODE END Wrong */"));
try{ProjectGenerator.Generate(project,generated);Check(false,"malformed user block rejected");}catch(IOException){Check(true,"malformed user block rejected");}
File.WriteAllText(generatedCode,mergedCode);
var routeProject=new ProjectConfig{Target="esp32s3",PackageId="esp32s3-wroom1",SdkPath=fake55};
Check(PinRouting.Describe(routeProject,43,"UART0_TX").Kind==PinRouteKind.Native&&PinRouting.Describe(routeProject,4,"UART0_TX").Kind==PinRouteKind.Matrix,"native UART route and alternate GPIO matrix route");
routeProject.Pins=[new(){Pin=4,Function="UART1_TX"}];routeProject.Peripherals=[new(){Kind="UART",Instance="UART1",Parameters=new(){["TxBuffer"]="64"}}];
Check(ConfigValidator.Validate(routeProject).Any(d=>d.Severity=="错误"&&d.Category=="DMA / 缓冲"),"UART validates hardware FIFO buffer size");
Check(ComponentRegistry.SearchOffline("led_strip","esp32s3").Any(c=>c.Name=="espressif/led_strip")&&DatabaseProvenance.Describe(routeProject).Any(s=>s.Name=="gpio_sig_map.h"&&s.Sha256.Length==64),"offline component search and source hashes");
project.SdkPath=fake52;var files52=ProjectGenerator.Render(project);
string deps52=files52["components/esp32mx_config/CMakeLists.txt"];
Check(deps52.Contains("driver")&&!deps52.Contains("esp_driver_")&&deps52.Contains("esp_adc")&&files52["components/esp32mx_config/esp32mx.c"].Contains("freertos/idf_additions.h"),"IDF 5.2 driver dependency and FreeRTOS include adaptation");
project.SdkPath=fake55;var files55=ProjectGenerator.Render(project);
string deps55=files55["components/esp32mx_config/CMakeLists.txt"];
Check(deps55.Contains("esp_driver_gpio")&&deps55.Contains("esp_driver_uart")&&deps55.Contains("esp_driver_i2c")&&deps55.Contains("esp_driver_spi")&&deps55.Contains("esp_driver_ledc")&&deps55.Contains("esp_driver_gptimer")&&deps55.Contains("esp_adc"),"IDF 5.3+ granular driver dependencies");
project.SdkPath=fake61;var files61=ProjectGenerator.Render(project);
string code61=files61["components/esp32mx_config/esp32mx.c"];
Check(!code61.Contains(".intr_type = LEDC_INTR_DISABLE")&&files61["sdkconfig.defaults"].Contains("CONFIG_COMPILER_DISABLE_DEFAULT_ERRORS=y")&&files61["sdkconfig.defaults"].Contains("for ESP-IDF v6.1.1"),"IDF 6.x LEDC and warning-config adaptation");
Check(files55["components/esp32mx_config/esp32mx.c"].Contains(".intr_type = LEDC_INTR_DISABLE")&&!files55["sdkconfig.defaults"].Contains("CONFIG_COMPILER_DISABLE_DEFAULT_ERRORS"),"IDF 5.5 retains legacy LEDC config");
project.SdkPath=projectSdk;
var c5project=new ProjectConfig{Target="esp32c5",CpuFrequencyMHz=240,SdkPath=fake55};
Check(!Errors(c5project),"IDF 5.5 accepts ESP32-C5");
c5project.SdkPath=fake52;Check(Errors(c5project),"IDF 5.2 refuses ESP32-C5");
Check(Errors(new ProjectConfig{Target="esp32s3"}),"ESP-IDF generation requires a selected SDK");
Check(Errors(new ProjectConfig{Target="esp32s3",SdkPath=FakeSdk("v5.1.6")}),"IDF outside adapted range refused");
var pio=new ProjectConfig{Name="pio_smoke",Target="esp32s3",PackageId="esp32s3-qfn56",Framework=ProjectFrameworks.PlatformIO};
Check(!Errors(pio),"PlatformIO configuration");
string pioDirectory=Path.Combine(output,"pio");
ProjectGenerator.Generate(pio,pioDirectory);
string pioIni=File.ReadAllText(Path.Combine(pioDirectory,"platformio.ini"));
Check(pioIni.Contains("src_dir = main")&&pioIni.Contains("board = esp32-s3-devkitc-1")&&pioIni.Contains("framework = espidf")&&pioIni.Contains("platform = platformio/espressif32@6.12.0"),"PlatformIO project configuration");
Check(File.ReadAllText(Path.Combine(pioDirectory,"sdkconfig.defaults")).Contains("for ESP-IDF v5.5.0"),"PlatformIO uses pinned IDF 5.5.0 profile");
Check(!File.ReadAllText(Path.Combine(pioDirectory,"CMakeLists.txt")).Contains(".esp32mx"),"PlatformIO uses its own sdkconfig");
Check(ProjectStore.Load(Path.Combine(pioDirectory,"project.espmx")).Framework==ProjectFrameworks.PlatformIO,"framework serialization");
pio.Framework=ProjectFrameworks.EspIdf;pio.SdkPath=fake55;
ProjectGenerator.Generate(pio,pioDirectory);
Check(!File.Exists(Path.Combine(pioDirectory,"platformio.ini")),"switching framework removes unused generated PlatformIO file");
var unsupportedPio=new ProjectConfig{Target="esp32c2",Framework=ProjectFrameworks.PlatformIO};
Check(Errors(unsupportedPio),"unsupported PlatformIO target rejected");
var expanded=new ProjectConfig{Name="mx_expanded",SdkPath=fake55,EnableNvs=true,Power=new(){SleepMode="Light",WakeupMicroseconds=1000000},RtosObjects=[new(){Name="samples",Kind="Queue"},new(){Name="guard",Kind="Mutex"}]};
Check(PinAllocator.TryAssign(expanded,["ADC1_CH0"],out _),"continuous ADC fixed mapping");
expanded.Peripherals.Add(new(){Kind="ADC",Instance="ADC1",Parameters=new(){{"Continuous","1"}}});
foreach(string instance in new[]{"I2C0","I2C1","SPI2","SPI3"})
{
    string kind=instance[..^1];bool slave=instance is "I2C0" or "SPI2";
    Check(PinAllocator.TryAssign(expanded,PeripheralCatalog.Definitions[kind].Signals.Where(s=>s.Required).Select(s=>instance+"_"+s.Name),out _),instance+" bus allocation");
    var config=new PeripheralConfig{Kind=kind,Instance=instance,Parameters=new(){{"Role",slave?"1":"0"}}};
    if(instance=="I2C1")config.Devices.Add(new(){Name="sensor",Address=81});
    if(instance=="SPI3"){Check(PinAllocator.TryAssign(expanded,["SPI3_CS1"],out _),"SPI additional device allocation");config.Devices.Add(new(){Name="memory",SpeedHz=1000000,ChipSelect=1});}
    expanded.Peripherals.Add(config);
}
string[] extraKinds=["PCNT","RMTTX","RMTRX","MCPWM","I2S","SDM","Temperature","EspTimer","TWAI","GPTimer"];
foreach(var kind in extraKinds)
{
    string instance=PeripheralCatalog.Names(expanded.Target,kind)[0];
    Check(PinAllocator.TryAssign(expanded,PeripheralCatalog.Definitions[kind].Signals.Where(s=>s.Required).Select(s=>instance+"_"+s.Name),out _),instance+" allocation");
    expanded.Peripherals.Add(new(){Kind=kind,Instance=instance});
}
Check(!Errors(expanded),"expanded peripheral and system configuration");
string advancedCode=ProjectGenerator.Render(expanded)["components/esp32mx_config/esp32mx.c"];
Check(advancedCode.Contains("pcnt_new_unit")&&advancedCode.Contains("rmt_new_tx_channel")&&advancedCode.Contains("mcpwm_new_timer")&&advancedCode.Contains("i2s_new_channel")&&advancedCode.Contains("twai_new_node_onchip")&&advancedCode.Contains("esp32mx_enter_sleep")&&advancedCode.Contains("xQueueCreate"),"expanded driver initialization");
var lowPower=new ProjectConfig{Name="mx_lowpower",Target="esp32c6",CpuFrequencyMHz=160,SdkPath=fake55,
    Power=new(){SleepMode="Deep",WakeupMicroseconds=0,WakeupGpio=0},GpioInterruptPriority=1,
    Pins=[new(){Pin=0,Function="GPIO_RTC_Input",PullUp=true},new(){Pin=1,Function="GPIO_Interrupt"}],
    RtosObjects=[new(){Name="heartbeat",Kind="Timer",PeriodMs=1000,StartImmediately=true}]};
foreach(string kind in new[]{"ULP","LP_UART","LP_I2C","SDIO","Thread"})
{
    var config=new PeripheralConfig{Kind=kind,Instance=kind+"0"};
    Check(PinAllocator.TryAssign(lowPower,PeripheralCatalog.RequiredSignals(config),out _),kind+" allocation");
    lowPower.Peripherals.Add(config);
}
lowPower.Peripherals.First(p=>p.Kind=="ULP").Parameters["WakeEvery"]="10";
Check(!Errors(lowPower),"C6 LP, SDIO, RTC, FreeRTOS and Thread configuration");
var lowPowerFiles=ProjectGenerator.Render(lowPower);
var lowPowerCode=lowPowerFiles["components/esp32mx_config/esp32mx.c"];
Check(lowPowerCode.Contains("rtc_gpio_init")&&lowPowerCode.Contains("esp_sleep_enable_ext1_wakeup_io")&&lowPowerCode.Contains("lp_core_uart_init")&&lowPowerCode.Contains("lp_core_i2c_master_init")&&lowPowerCode.Contains("sdio_slave_initialize")&&lowPowerCode.Contains("esp_openthread_init")&&lowPowerCode.Contains("xTimerCreate")&&lowPowerCode.Contains("ESP_INTR_FLAG_LEVEL1")&&lowPowerFiles["components/esp32mx_config/CMakeLists.txt"].Contains("ulp_embed_binary"),"C6 enhanced resource and driver generation");
Check(ResourceAllocation.Describe(lowPower).Any(p=>p.Instance=="SDIO0"&&p.Dma.Contains("RX")),"DMA resource summary");
var deepC3=new ProjectConfig{Target="esp32c3",CpuFrequencyMHz=160,SdkPath=fake61,Power=new(){SleepMode="Deep",WakeupMicroseconds=0,WakeupGpio=0}};
Check(!Errors(deepC3)&&ProjectGenerator.Render(deepC3)["components/esp32mx_config/esp32mx.c"].Contains("esp_sleep_enable_gpio_wakeup_on_hp_periph_powerdown"),"IDF 6 deep sleep GPIO API");
deepC3.Power.WakeupGpio=10;Check(Errors(deepC3),"deep sleep capability validation");
var zigbeeProject=new ProjectConfig{Target="esp32c6",CpuFrequencyMHz=160,SdkPath=fake55,Peripherals=[new(){Kind="Zigbee",Instance="Zigbee0"}]};
Check(!Errors(zigbeeProject)&&ProjectGenerator.Render(zigbeeProject)["partitions.csv"].Contains("zb_storage"),"Zigbee default partition and dependency generation");
var aiConnection=new AiConnectionSettings("https://example.invalid/v1","mock-tool-model");
Check(aiConnection.CompletionUri().AbsoluteUri=="https://example.invalid/v1/chat/completions"&&new AiConnectionSettings("https://example.invalid/v1/chat/completions","mock").CompletionUri()==aiConnection.CompletionUri(),"AI compatible endpoint normalization");
var modelProvider=new FakeModelListProvider();
using(var modelClient=new AiApiClient(new("https://example.invalid/v1/chat/completions","","test-model-key"),modelProvider))
{
    var models=await modelClient.ListModelsAsync();
    Check(modelProvider.ValidRequest&&models.SequenceEqual(["alpha","beta"]),"AI lists models before model selection with normalized address and Bearer key");
}
ProjectConfig? aiProject=null;
var aiProvider=new FakeAiProvider(fake55);
using(var ai=new AiConversation(aiConnection,(call,token)=>
{
    var result=AiProjectTools.Execute(call.Name,call.Arguments,aiProject);
    if(result.ChangedProject is not null)aiProject=result.ChangedProject;
    return Task.FromResult(result);
},aiProvider))
{
    string reply=await ai.SendAsync("新建 ESP32-S3 工程配置 UART1 和 GPIO4");
    Check(reply=="配置完成"&&aiProject is {Target:"esp32s3",Name:"ai_smoke"},"AI tool conversation creates live project");
    Check(aiProject!.Peripherals.Any(p=>p.Instance=="UART1"&&p.Parameters["BaudRate"]=="9600")&&aiProject.Pins.Any(p=>p.Function=="UART1_TX")&&aiProject.Pins.Any(p=>p.Pin==4&&p.Function=="GPIO_Output")&&!Errors(aiProject),"AI applies validated GPIO and peripheral allocation");
    Check(ai.Usage.Requests==3&&ai.Usage.MeasuredRequests==2&&ai.Usage.CacheRate==43.75&&ai.Usage.Last?.CachedTokens is null,"AI real cache usage with OpenAI and DeepSeek formats and omitted usage");
    Check(aiProvider.ValidMessages,"AI requests contain tool definitions and tool results");
    var invalidAi=AiProjectTools.Execute("apply_configuration","""{"pins":[{"pin":999,"function":"GPIO_Output"}]}""",aiProject);
    Check(!invalidAi.Ok&&invalidAi.ChangedProject is null&&aiProject.Pins.All(p=>p.Pin!=999),"AI rejected configuration leaves project unchanged");
    var locked=AiProjectTools.Execute("apply_configuration","""{"pins":[{"pin":4,"remove":true}]}""",aiProject);
    Check(!locked.Ok&&locked.ChangedProject is null,"AI respects locked pin");
    aiProject.Wireless.StaPassword="temporary-test-secret";
    string described=AiProjectTools.Execute("get_project","{}",aiProject).ToToolOutput();
    Check(!described.Contains("temporary-test-secret"),"AI project snapshot hides stored password");
    var continued=new FakeAiContinuationProvider();
    ai.Reconfigure(aiConnection with {Model="another-model"},continued);
    Check(await ai.SendAsync("继续刚才的配置")=="继续完成"&&continued.HadHistory&&ai.Usage.Requests==4,"AI retains tool results, conversation context and usage after connection change");
    ai.Clear();
    Check(ai.Usage.Requests==0,"AI explicit clear resets conversation usage");
}
var uartDmaResult=AiProjectTools.Execute("apply_configuration","""{"peripherals":[{"kind":"UART","instance":"UART1","parameters":{"DmaMode":"3","DmaRxEnd":"2","DmaRxPacketSize":"512"}}]}""",new ProjectConfig{Name="mx_uart_dma",SdkPath=fake55});
Check(uartDmaResult.Ok&&uartDmaResult.ChangedProject is not null,"UART UHCI TX/RX configuration and automatic pin allocation");
var uartDmaProject=uartDmaResult.ChangedProject!;
var uartDmaFiles=ProjectGenerator.Render(uartDmaProject);
string uartDmaCode=uartDmaFiles["components/esp32mx_config/esp32mx.c"],uartDmaHeader=uartDmaFiles["components/esp32mx_config/include/esp32mx.h"];
Check(uartDmaCode.Contains("uhci_new_controller")&&uartDmaCode.Contains("uhci_register_event_callbacks")&&uartDmaCode.Contains(".rx_eof_flags.length_eof = 1")&&uartDmaCode.Contains("uhci_receive")&&uartDmaCode.Contains("uhci_transmit")&&!uartDmaCode.Contains("uart_driver_install")&&uartDmaHeader.Contains("mx_uart1_dma_transmit")&&uartDmaHeader.Contains("mx_uart1_dma_receive"),"UART DMA code and public handle and callbacks");
Check(ResourceAllocation.GdmaDemand(uartDmaProject) is {Tx:1,Rx:1}&&ResourceAllocation.Describe(uartDmaProject).Any(r=>r.Dma=="UHCI TX / RX"),"UART DMA accounts for shared allocated channel pair");
uartDmaProject.SdkPath=fake52;Check(Errors(uartDmaProject),"UART DMA rejects unsupported SDK");uartDmaProject.SdkPath=fake55;
uartDmaProject.EnableBluetooth=true;Check(Errors(uartDmaProject),"UART DMA blocks shared Bluetooth HCI");uartDmaProject.EnableBluetooth=false;
var duplicateDma=AiProjectTools.Execute("apply_configuration","""{"peripherals":[{"kind":"UART","instance":"UART2","parameters":{"DmaMode":"1"}}]}""",uartDmaProject);
Check(!duplicateDma.Ok&&duplicateDma.ChangedProject is null,"UART DMA rejects second allocation of shared UHCI controller");
var legacyUart=AiProjectTools.Execute("apply_configuration","""{"peripherals":[{"kind":"UART","instance":"UART1","parameters":{"DmaMode":"0","InterruptPriority":"1"}}]}""",uartDmaProject).ChangedProject!;
Check(!Errors(legacyUart)&&ProjectGenerator.Render(legacyUart)["components/esp32mx_config/esp32mx.c"].Contains("NULL, ESP_INTR_FLAG_LEVEL1"),"UART normal interrupt priority generates correct driver flag");
if(args.Length>1&&File.Exists(args[1]))
{
    var actual=SchematicRecognizer.Recognize(SchematicSnapshotReader.Parse(File.ReadAllText(args[1])));
    var defaultIds=SchematicSyncPlanner.DefaultProposalIds(actual);
    foreach(var p in actual.Proposals.Where(p=>p.IsPin).OrderBy(p=>p.Pin))Console.WriteLine($"SCHEMATIC GPIO{p.Pin}: {p.Label} {p.Function} {p.Confidence} selected={defaultIds.Contains(p.Id)}");
    var actualProject=SchematicSyncPlanner.CreateProject(actual,actual.Proposals.Where(p=>defaultIds.Contains(p.Id)),projectSdk);
    Check(!Errors(actualProject),"local schematic default import validates");
    ProjectGenerator.Generate(actualProject,Path.Combine(output,"schematic-firmware"));
    Console.WriteLine($"SCHEMATIC total={actual.Proposals.Count(p=>p.IsPin)} selected={actualProject.Pins.Count} package={actualProject.PackageId} flash={actualProject.FlashSizeMb} psram={actualProject.EnablePsram}");
}
checks += await SchematicSyncTests.RunAsync(output, fake55);
checks += await SchematicV071Tests.RunAsync(fake55);
checks += ClockTreeTests.Run(fake55, projectSdk);
checks += await Stm32Tests.RunAsync(output,args.Contains("--stm32"));
checks += await Stm32OfficialTests.RunAsync(output,args.Contains("--stm32-official"));
checks += await Stm32ContextAndClockTests.RunAsync(Path.Combine(output,"contexts"),args.Contains("--stm32-official"));
checks += await Stm32PinWorkflowTests.RunAsync(output,args.Contains("--stm32-official") || args.Contains("--stm32-pin-official"));
checks += Stm32ClockChangeTests.Run();
checks += Stm32BatchModeTests.Run();
checks += Stm32SystemGroupTests.Run();
checks += await Stm32PeripheralModeTests.RunAsync(output,false);
checks += await EngineeringTests.RunAsync(output,args.Contains("--engineering-idf")?projectSdk:fake55,args.Contains("--engineering-idf"));
string? Option(string flag){int index=Array.IndexOf(args,flag);return index>=0&&index+1<args.Length?args[index+1]:null;}
checks += await PortableFirmwareTests.RunAsync(output,args.Contains("--portable-idf")||args.Contains("--repair-idf")?projectSdk:fake55,args.Contains("--portable-idf"),args.Contains("--repair-idf"),Option("--native-compiler"),Option("--static-compiler"),Option("--repair-cache"));
byte[] payload=Encoding.UTF8.GetBytes("mock installer");string hash=Convert.ToHexString(SHA256.HashData(payload));
using(var manager=new UpdateManager(new(0,1,0),Path.Combine(output,"update"),new FakeHttp(payload,hash)))
{
    var checkProgress=new RecordingProgress<UpdateCheckProgress>();
    var release=await manager.CheckAsync(progress:checkProgress);Check(release is { HasInstaller:true }&&release.Version==new Version(0,2,0),"dual-source release check");
    Check(checkProgress.Items.Select(p=>p.Completed).SequenceEqual([1,2])&&checkProgress.Items.Any(p=>p.Source=="GitHub"&&p.Reachable)&&checkProgress.Items.Any(p=>p.Source=="Gitee"&&!p.Reachable),"real update source progress and fallback");
    string path=await manager.DownloadAsync(release!);Check(UpdateManager.Verify(release!,path),"verified download");
    manager.Schedule(release!);
    Check(manager.Scheduled?.Tag=="v0.2.0","schedule pending update");
}
using(var manager=new UpdateManager(new(0,1,0),Path.Combine(output,"update"),new FakeHttp(payload,hash)))
    Check((await manager.CheckStartupAsync())?.Tag=="v0.2.0","restore deferred update");
// "No update" is definitive only after both public sources provide valid version metadata.
async Task CheckUpdateSources(string label,string? mirrorTag,string? githubTag,string? expectedTag=null,
    bool? preferMirror=null,string? expectedFailure=null,HttpStatusCode unavailableStatus=HttpStatusCode.ServiceUnavailable,string? mirrorHash=null)
{
    using var manager=new UpdateManager(new(0,1,0),Path.Combine(output,"update-source-check"),
        new FakeReleaseCheckHttp(mirrorTag,githubTag,payload.Length,hash,unavailableStatus,mirrorHash));
    var progress=new RecordingProgress<UpdateCheckProgress>();
    ReleaseUpdate? release=null;
    IOException? failure=null;
    try { release=await manager.CheckAsync(progress:progress); }
    catch(IOException error){failure=error;}
    Check(expectedFailure is null
        ? failure is null&&release?.Tag==expectedTag&&release?.PreferMirror==preferMirror
        : release is null&&failure?.Message.Contains(expectedFailure,StringComparison.Ordinal)==true,
        label);
    Check(progress.Items.Select(p=>p.Completed).SequenceEqual([1,2])&&
        progress.Items.Select(p=>p.Source).ToHashSet(StringComparer.Ordinal).SetEquals(["GitHub","Gitee"]),
        label+" reports both completed source checks");
}
await CheckUpdateSources("both sources have installed version","v0.1.0","v0.1.0");
await CheckUpdateSources("both valid but mirror is older","v0.0.9","v0.1.0");
await CheckUpdateSources("mirror has update, GitHub matches","v0.2.0","v0.1.0","v0.2.0",true);
await CheckUpdateSources("GitHub has update, mirror matches","v0.1.0","v0.2.0","v0.2.0",false);
await CheckUpdateSources("same installed mirror cannot confirm latest when GitHub down","v0.1.0",null,expectedFailure:"GitHub 更新服务");
await CheckUpdateSources("same installed GitHub cannot confirm latest when mirror down",null,"v0.1.0",expectedFailure:"Gitee 更新服务");
await CheckUpdateSources("both sources unavailable",null,null,expectedFailure:"GitHub 与 Gitee");
await CheckUpdateSources("GitHub update usable while mirror down",null,"v0.2.0","v0.2.0",false);
await CheckUpdateSources("mirror update usable while GitHub down","v0.2.0",null,"v0.2.0",true);
await CheckUpdateSources("higher verified version wins","v0.2.0","v0.3.0","v0.3.0",false);
await CheckUpdateSources("identical version and digest prefer mirror","v0.2.0","v0.2.0","v0.2.0",true);
await CheckUpdateSources("missing mirror metadata is not confirmation",null,"v0.1.0",expectedFailure:"Gitee 更新服务",unavailableStatus:HttpStatusCode.NotFound);
await CheckUpdateSources("missing GitHub release is not confirmation","v0.1.0",null,expectedFailure:"GitHub 更新服务",unavailableStatus:HttpStatusCode.NotFound);
await CheckUpdateSources("invalid mirror version is not confirmation","invalid","v0.1.0",expectedFailure:"Gitee 更新服务");
await CheckUpdateSources("invalid GitHub version is not confirmation","v0.1.0","invalid",expectedFailure:"GitHub 更新服务");
await CheckUpdateSources("invalid mirror digest is not confirmation","v0.1.0","v0.1.0",expectedFailure:"Gitee 更新服务",mirrorHash:"invalid");
await CheckUpdateSources("same newer version with disagreeing digest uses official release","v0.2.0","v0.2.0","v0.2.0",false,mirrorHash:new string('0',64));
Console.WriteLine($"{checks} checks passed; firmware: {generated}");
if(args.Contains("--idf"))
{
    string? actualSdk=SdkRunner.Discover();
    if(string.IsNullOrEmpty(actualSdk))throw new Exception("ESP-IDF SDK not discovered");
    expanded.SdkPath=actualSdk;
    string expandedDirectory=Path.Combine(output,"advanced-firmware");
    ProjectGenerator.Generate(expanded,expandedDirectory);
    int exit=await SdkRunner.RunAsync(actualSdk,expandedDirectory,["build"],Console.WriteLine);
    Check(exit==0,"ESP-IDF real firmware compile");
}
if(args.Contains("--idf-next"))
{
    string? actualSdk=SdkRunner.Discover();
    if(string.IsNullOrEmpty(actualSdk))throw new Exception("ESP-IDF SDK not discovered");
    lowPower.SdkPath=actualSdk;
    string directory=Path.Combine(output,"low-power-firmware");
    ProjectGenerator.Generate(lowPower,directory);
    int exit=await SdkRunner.RunAsync(actualSdk,directory,["build"],Console.WriteLine);
    Check(exit==0,"ESP-IDF C6 LP Core, SDIO, Thread and RTC firmware compile");
}
if(args.Contains("--idf-uart-dma"))
{
    var actual=SdkRunner.DiscoverAll().First(s=>IdfVersionSupport.TryGetProfile(s.Version,out var p)&&p.Numeric>=new Version(5,5)&&IdfVersionSupport.SupportsTarget(s.Version,"esp32s3"));
    uartDmaProject.SdkPath=actual.Path;
    string directory=Path.Combine(output,"uart-dma-firmware");
    ProjectGenerator.Generate(uartDmaProject,directory);
    int exit=await SdkRunner.RunAsync(actual.Path,directory,["build"],Console.WriteLine);
    Check(exit==0,"ESP32-S3 generated UART DMA firmware compile");
}

sealed class RecordingProgress<T>:IProgress<T>
{
    public List<T> Items { get; }=[];
    public void Report(T value)=>Items.Add(value);
}

sealed class FakeHttp(byte[] payload,string hash):HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        string url=request.RequestUri!.AbsoluteUri;
        if(url.Contains("/raw/"))return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        if(url.Contains("/releases/latest"))return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent($"{{\"tag_name\":\"v0.2.0\",\"body\":\"test\",\"draft\":false,\"prerelease\":false,\"assets\":[{{\"name\":\"ESP32CubeMX-Setup.exe\",\"state\":\"uploaded\",\"size\":{payload.Length},\"digest\":\"sha256:{hash}\"}}]}}",Encoding.UTF8,"application/json")});
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(payload)});
    }
}

sealed class FakeReleaseCheckHttp(string? mirrorTag,string? githubTag,int size,string hash,HttpStatusCode unavailableStatus,string? mirrorHash):HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        bool mirror=request.RequestUri!.Host=="gitee.com";
        string? tag=mirror?mirrorTag:githubTag;
        if(tag is null)return Task.FromResult(new HttpResponseMessage(unavailableStatus));
        string json=mirror
            ?JsonSerializer.Serialize(new{tag,size,sha256=mirrorHash??hash,notes="test",force_update=false})
            :JsonSerializer.Serialize(new{tag_name=tag,body="test",draft=false,prerelease=false,assets=new[]{
                new{name=UpdateManager.InstallerAsset,state="uploaded",size,digest="sha256:"+hash}}});
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")});
    }
}

sealed class FakeAiProvider(string sdkPath):HttpMessageHandler
{
    private int round;
    public bool ValidMessages {get;private set;}=true;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        using var doc=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var messages=doc.RootElement.GetProperty("messages");
        ValidMessages&=messages[0].GetProperty("role").GetString()=="system"&&doc.RootElement.GetProperty("tools").GetArrayLength()==11;
        round++;
        if(round>1)
        {
            var last=messages[messages.GetArrayLength()-1];
            ValidMessages&=last.GetProperty("role").GetString()=="tool"&&last.GetProperty("tool_call_id").GetString()==$"call_{round-1}";
            using var result=JsonDocument.Parse(last.GetProperty("content").GetString()!);
            ValidMessages&=result.RootElement.GetProperty("ok").GetBoolean();
        }
        object usage=round==1?new{prompt_tokens=1200,prompt_tokens_details=new{cached_tokens=400},completion_tokens=50}:new{prompt_tokens=2000,prompt_cache_hit_tokens=1000,prompt_cache_miss_tokens=1000,completion_tokens=60};
        string raw;
        if(round<3)
        {
            string name=round==1?"create_project":"apply_configuration";
            string arguments=round==1?JsonSerializer.Serialize(new{target="ESP32S3",packageId="esp32s3-qfn56",name="ai_smoke",framework=ProjectFrameworks.EspIdf,sdkPath}):"""{"pins":[{"pin":4,"function":"GPIO_Output","locked":true}],"peripherals":[{"kind":"UART","instance":"UART1","parameters":{"BaudRate":"9600"}}]}""";
            raw=JsonSerializer.Serialize(new{choices=new[]{new{message=new{role="assistant",content=(string?)null,tool_calls=new[]{new{id=$"call_{round}",type="function",function=new{name,arguments}}}},finish_reason="tool_calls"}},usage});
        }
        else raw="""{"choices":[{"message":{"role":"assistant","content":"配置完成"},"finish_reason":"stop"}]}""";
        return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(raw,Encoding.UTF8,"application/json")};
    }
}

sealed class FakeModelListProvider:HttpMessageHandler
{
    public bool ValidRequest {get;private set;}
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        ValidRequest=request.Method==HttpMethod.Get&&request.RequestUri?.AbsoluteUri=="https://example.invalid/v1/models"&&request.Headers.Authorization?.Scheme=="Bearer"&&request.Headers.Authorization.Parameter=="test-model-key";
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""{"data":[{"id":"beta"},{"id":"alpha"},{"id":"alpha"},{"id":""}]}""",Encoding.UTF8,"application/json")});
    }
}

sealed class FakeAiContinuationProvider:HttpMessageHandler
{
    public bool HadHistory {get;private set;}
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        using var doc=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var messages=doc.RootElement.GetProperty("messages");
        HadHistory=doc.RootElement.GetProperty("model").GetString()=="another-model"&&messages.EnumerateArray().Any(m=>m.GetProperty("role").GetString()=="tool")&&messages.EnumerateArray().Any(m=>m.GetProperty("role").GetString()=="assistant"&&m.GetProperty("content").ValueKind==JsonValueKind.String&&m.GetProperty("content").GetString()=="配置完成");
        return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""{"choices":[{"message":{"role":"assistant","content":"继续完成"},"finish_reason":"stop"}]}""",Encoding.UTF8,"application/json")};
    }
}
