using ESP32CubeMX.Core;

if(args.Length!=2)throw new ArgumentException("Specify SDK root and new output directory.");
var db=Stm32OfficialDatabase.Open(Stm32OfficialDatabase.DiscoverInstallation()!);
var eng=new Stm32NativeEngine(db);
string sdkRoot=Path.GetFullPath(args[0]),root=Path.GetFullPath(args[1]);
if(Directory.Exists(root))throw new ArgumentException("Use a new smoke-output directory.");
Directory.CreateDirectory(root);
int passed=0,failed=0;
void Check(bool c,string text)
{
    Console.WriteLine((c?"PASS ":"FAIL ")+text);
    if(c)passed++;else failed++;
}
foreach(var (reference,sdkName,flash,ram,cpu) in new[]{
    ("STM32G474RETx","STM32Cube_FW_G4_V1.6.2",512,128,"cortex-m4"),
    ("STM32G071RBTx","STM32Cube_FW_G0_V1.6.2",128,36,"cortex-m0plus"),
    ("STM32L476RGTx","STM32Cube_FW_L4_V1.18.2",1024,96,"cortex-m4")})
{
    var p=Stm32OfficialProjectStore.Create(db.Entries.First(e=>e.ReferenceName==reference));
    p.Name=reference;
    p.FirmwarePath=Path.Combine(sdkRoot,sdkName);
    p.Toolchain="CMake";
    p.LibraryCopyMode="copy as reference";
    var f=eng.Confirm(p);Check(f.Succeeded,reference+" Confirm "+string.Join("|",f.Errors));if(!f.Succeeded)continue;
    var io=eng.Confirm(f.Project!,[new Stm32OfficialAction(Stm32OfficialActionKind.Pin,"PB0","GPIO_Output")]);
    Check(io.Succeeded,reference+" GPIO "+string.Join("|",io.Errors));if(!io.Succeeded)continue;
    var u=await eng.ChangePeripheralModeAsync(io.Project!,"USART1","Asynchronous");
    Check(u.Succeeded,reference+" UART "+string.Join("|",u.Errors));if(!u.Succeeded)continue;
    var spi=await eng.ChangePeripheralModeAsync(u.Project!,"SPI1","Full_Duplex_Master");
    Check(spi.Succeeded,reference+" full-duplex SPI1 "+string.Join("|",spi.Errors));if(!spi.Succeeded)continue;
    p=spi.Project!;
    // Use the same validated parameter actions as the editor for writable fields.
    var phase=eng.Confirm(p,[new Stm32OfficialAction(Stm32OfficialActionKind.IpParameter,"SPI1","CLKPhase","SPI_PHASE_2EDGE")]);
    Check(phase.Succeeded,reference+" phase "+string.Join("|",phase.Errors));if(phase.Succeeded)p=phase.Project!;
    var divide=eng.Confirm(p,[new Stm32OfficialAction(Stm32OfficialActionKind.IpParameter,"SPI1","BaudRatePrescaler","SPI_BAUDRATEPRESCALER_8")]);
    Check(divide.Succeeded,reference+" divider "+string.Join("|",divide.Errors));if(divide.Succeeded)p=divide.Project!;
    var device=db.LoadDevice(p.DeviceId);
    var profile=db.LoadProfile(device.Peripherals.Single(ip=>ip.Instance=="SPI1"));
    var mixed=Stm32PeripheralParameters.Project(device,profile,["Full_Duplex_Master","Full_Duplex_Slave"],Stm32IocDocument.Parse(p.VerifiedIoc),[]);
    Check(!mixed.Any(row=>row.Parameter.Name=="BaudRatePrescaler"&&row.Editable),reference+" mixed role must not enable SPI master divider");
    string dest=Path.Combine(root,reference);
    var result=await eng.GenerateAsync(p,dest);
    Check(result.Succeeded,reference+" Generate "+string.Join("|",result.Errors));if(!result.Succeeded)continue;
    string main=File.ReadAllText(Path.Combine(dest,"Core","Src","main.c"));
    string allSources=string.Join("\n",Directory.GetFiles(Path.Combine(dest,"Core","Src"),"*.c").Select(File.ReadAllText));
    var cmake=File.ReadAllText(Path.Combine(dest,"CMakeLists.txt"));
    string ld=string.Join("\n",Directory.GetFiles(dest,"*.ld",SearchOption.AllDirectories).Select(File.ReadAllText));
    Check(cmake.Contains(cpu),reference+" target CPU");
    Check(ld.Contains($"{flash}K")&&ld.Contains($"{ram}K"),reference+" official flash/RAM");
    Check(allSources.Contains("GPIO_PIN_0")&&allSources.Contains("HAL_UART_Init"),reference+" actual GPIO+UART");
    Check(allSources.Contains("HAL_SPI_Init(&hspi1)")&&allSources.Contains("SPI_NSS_SOFT")&&allSources.Contains("hspi1.Init.CRCLength")&&allSources.Contains("hspi1.Init.NSSPMode"),reference+" SPI1 initialized by native HAL");
    Check(allSources.Contains("MX_SPI1_Init();")&&cmake.Contains("_hal_spi.c"),reference+" SPI1 linked and called");
    Check(allSources.Contains("SPI_DATASIZE_8BIT")&&allSources.Contains("SPI_BAUDRATEPRESCALER_8")&&allSources.Contains("SPI_PHASE_2EDGE")&&allSources.Contains(reference.Contains("L476")?"SCK 500000 Hz":"SCK 2000000 Hz"),reference+" mode/divider/phase and exact SCK");
    if(reference.Contains("G071"))
    {
        Check(allSources.Contains("GPIO_PIN_11")&&allSources.Contains("GPIO_PIN_12")&&p.VerifiedIoc.Contains("SPI1_MISO"),reference+" default PA11/PA12 are generated on the unremapped pads");
        var remap=Stm32OfficialProjectStore.Clone(p);remap.VerifiedIoc+="\nSYS.Pin_Remapping_9_11=SYSCFG_REMAP_PA11\n";
        var remapDir=Path.Combine(root,reference+"-pinremap");
        var rejectedRemap=await Stm32NativeProjectGenerator.GenerateAsync(db,remap,remapDir);
        Check(!rejectedRemap.Succeeded&&!Directory.Exists(remapDir)&&rejectedRemap.Errors.Any(e=>e.Contains("reset-map")),reference+" refuses remapped GPIO");
    }
    if(reference.Contains("G474"))Check(allSources.Contains("HAL_PWREx_DisableUCPDDeadBattery()"),reference+" confirms UCPD default");
    if(reference.Contains("G071"))Check(main.Contains("RCC_HSI_DIV1")&&!main.Contains("clk.APB2CLKDivider"),reference+" M0+ single APB");
    if(reference.Contains("L476"))Check(main.Contains("RCC_MSIRANGE_6")&&main.Contains("RCC_SYSCLKSOURCE_MSI")&&!allSources.Contains(".Init.ClockPrescaler"),reference+" MSI and L476 UART layout");
    // A successful repeat must preserve the user's protected code.
    string mainPath=Path.Combine(dest,"Core","Src","main.c");
    File.WriteAllText(mainPath,main.Replace("/* USER CODE BEGIN 3 */","/* USER CODE BEGIN 3 */\n    /* retain user marker */"));
    var repeat=await eng.GenerateAsync(p,dest);
    Check(repeat.Succeeded&&File.ReadAllText(mainPath).Contains("retain user marker"),reference+" preserves user code");
    var wrong=Stm32OfficialProjectStore.Clone(p);
    wrong.VerifiedIoc=wrong.VerifiedIoc.Replace(reference.Contains("L476")?"RCC_SYSCLKSOURCE_MSI":"RCC_SYSCLKSOURCE_HSI","RCC_SYSCLKSOURCE_PLLCLK");
    var rejectDir=Path.Combine(root,reference+"-unsupported");
    var rejected=await Stm32NativeProjectGenerator.GenerateAsync(db,wrong,rejectDir);
    Check(!rejected.Succeeded&&!Directory.Exists(rejectDir)&&rejected.Errors.Any(e=>e.Contains("clock rendering currently supports",StringComparison.Ordinal)),reference+" refuses unimplemented clock before writing: "+string.Join("|",rejected.Errors));
    foreach(var (label,key,reason) in new[]{
        ("ADC","ADC1.IPParameters=Resolution","cannot emit"),
        ("SPI2","SPI2.IPParameters=Mode","cannot emit"),
        ("orphan-field","SPI1.NonexistentParam=42","unsupported parameter"),
        ("hardware-NSS","SPI1.NSS=SPI_NSS_HARD_OUTPUT",""),
        ("SPI-readback","RCC.SPI1Freq_Value=123","disagrees"),
        ("I2C","I2C1.IPParameters=Timing","cannot emit"),
        ("DMA","Dma.Request0=USART1_RX","cannot emit DMA"),
        ("IRQ",@"NVIC.USART1_IRQn=true\:0\:0\:false\:false","cannot emit IRQ")})
    {
        var bad=Stm32OfficialProjectStore.Clone(p);bad.VerifiedIoc+="\n"+key+"\n";
        var target=Path.Combine(root,reference+"-"+label);
        var refused=await Stm32NativeProjectGenerator.GenerateAsync(db,bad,target);
        Check(!refused.Succeeded&&!Directory.Exists(target)&&refused.Errors.Any(e=>e.Contains(reason,StringComparison.Ordinal)),reference+" blocks "+label+" "+string.Join("|",refused.Errors));
    }
}
Console.WriteLine($"Modern native smoke passed={passed} failed={failed}");
Environment.ExitCode=failed>0?1:0;