using System.Security.Cryptography;
using System.Text;
using ESP32CubeMX.Core;
using System.Xml.Linq;

var dbPath=Stm32OfficialDatabase.DiscoverInstallation()??throw new Exception("The local official data directory is required; no Java is used.");
var db=Stm32OfficialDatabase.Open(dbPath);
var output=args.Length>0?Path.GetFullPath(args[0]):Path.Combine(Path.GetTempPath(),"secubemx-native-gen-tests-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(output);
int checks=0;
void Check(bool ok,string label)
{
    if(!ok)throw new Exception("FAIL "+label);
    Console.WriteLine("PASS "+label);checks++;
}
Stm32OfficialProject Project(string target,string name,string extra="",string toolchain="CMake",bool split=true,string copy="copy only",bool uart=true)
{
    var entry=db.Entries.First(e=>e.ReferenceName.Equals(target,StringComparison.OrdinalIgnoreCase));
    var dev=db.LoadDevice(entry);
    var p=Stm32OfficialProjectStore.Create(entry);p.Name=name;p.Toolchain=toolchain;
    p.SplitPeripheralFiles=split;p.LibraryCopyMode=copy;
    string pin(string signal,string prefer)
    {
        var matches=dev.Pins.Where(x=>x.IsIo&&x.Signals.Any(s=>s.Name==signal)).ToArray();
        return matches.FirstOrDefault(x=>x.Name.StartsWith(prefer,StringComparison.Ordinal))?.Name??matches.First().Name;
    }
    var s=new StringBuilder($"Mcu.UserName={entry.ReferenceName}\nMcu.Name={entry.DescriptorName}\nMcu.Family={entry.Family}\nMcu.IP0=RCC\nMcu.IP1=SYS\nMcu.IP2=NVIC\n");
    if(uart)s.AppendLine("Mcu.IP3=USART1\nMcu.IPNb=4");else s.AppendLine("Mcu.IPNb=3");
    var gpio=dev.Pins.First(x=>x.IsIo&&x.Name=="PB0");
    s.AppendLine($"Mcu.Pin0={gpio.Name}\n{gpio.Name}.Signal=GPIO_Output\n{gpio.Name}.GPIO_Label=LED\n{gpio.Name}.GPIO_ModeDefaultOutputPP=GPIO_MODE_OUTPUT_PP\n{gpio.Name}.GPIO_Speed=GPIO_SPEED_FREQ_LOW\n{gpio.Name}.GPIO_PuPd=GPIO_NOPULL\n{gpio.Name}.PinState=GPIO_PIN_SET");
    if(uart)
    {
        string tx=pin("USART1_TX","PA9"),rx=pin("USART1_RX","PA10");
        s.AppendLine($"Mcu.Pin1={tx}\nMcu.Pin2={rx}\n{tx}.Signal=USART1_TX\n{rx}.Signal=USART1_RX\n{tx}.Mode=Asynchronous\n{rx}.Mode=Asynchronous\nUSART1.VirtualMode=VM_ASYNC\nUSART1.IPParameters=VirtualMode,BaudRate\nUSART1.BaudRate=57600");
        s.AppendLine("Mcu.Pin3=VP_SYS_VS_Systick\nMcu.PinsNb=4");
    }
    else s.AppendLine("Mcu.Pin1=VP_SYS_VS_Systick\nMcu.PinsNb=2");
    s.AppendLine("VP_SYS_VS_Systick.Signal=SYS_VS_Systick\nNVIC.SysTick_IRQn=true:15:0:false:false:true:false:true:false\nNVIC.PriorityGroup=NVIC_PRIORITYGROUP_4");
    s.AppendLine(extra);
    Stm32OfficialProjectStore.AdoptUnqueriedSnapshot(p,s.ToString(),Stm32OfficialProjectStore.Fingerprint(p));
    return p;
}
async Task<string> Emit(Stm32OfficialProject p)
{
    string dest=Path.Combine(output,p.Name);
    var r=p.ValidationSource=="Native"?await new Stm32NativeEngine(db).GenerateAsync(p,dest):await Stm32NativeProjectGenerator.GenerateAsync(db,p,dest);
    if(!r.Succeeded)throw new Exception(p.Name+": "+string.Join(" | ",r.Errors));
    Check(File.ReadAllText(Path.Combine(dest,p.Name+".ioc"))==p.VerifiedIoc,p.Name+" IOC exact");
    Check(File.Exists(Path.Combine(dest,".secubemx-native","manifest.json")),p.Name+" manifest");
    Check(r.Log.Contains("No STM32CubeMX/Java"),p.Name+" native log");
    return dest;
}
string f1Clock="RCC.SYSCLKSource=RCC_SYSCLKSOURCE_HSI\nRCC.SYSCLKFreq_VALUE=8000000\nRCC.AHBFreq_Value=8000000\nRCC.APB1Freq_Value=8000000\nRCC.APB2Freq_Value=8000000";
string f4Clock="RCC.SYSCLKSource=RCC_SYSCLKSOURCE_PLLCLK\nRCC.PLLSource=RCC_PLLSOURCE_HSE\nRCC.HSEState=RCC_HSE_ON\nRCC.HSE_VALUE=8000000\nRCC.PLLM=8\nRCC.PLLN=336\nRCC.PLLP=RCC_PLLP_DIV2\nRCC.PLLQ=7\nRCC.AHBCLKDivider=RCC_SYSCLK_DIV1\nRCC.APB1CLKDivider=RCC_HCLK_DIV4\nRCC.APB2CLKDivider=RCC_HCLK_DIV2\nRCC.SYSCLKFreq_VALUE=168000000\nRCC.AHBFreq_Value=168000000\nRCC.APB1Freq_Value=42000000\nRCC.APB2Freq_Value=84000000\nRCC.FLatency=FLASH_LATENCY_5";
string h7Clock="RCC.SYSCLKSource=RCC_SYSCLKSOURCE_PLLCLK\nRCC.PLLSource=RCC_PLLSOURCE_HSI\nRCC.HSIDiv=RCC_HSI_DIV1\nRCC.DIVM1=8\nRCC.DIVN1=50\nRCC.DIVP1=2\nRCC.DIVQ1=4\nRCC.DIVR1=8\nRCC.PLLFRACN=4096\nRCC.D1CPRE=RCC_SYSCLK_DIV1\nRCC.HPRE=RCC_HCLK_DIV2\nRCC.D1PPRE=RCC_APB3_DIV2\nRCC.D2PPRE1=RCC_APB1_DIV2\nRCC.D2PPRE2=RCC_APB2_DIV4\nRCC.D3PPRE=RCC_APB4_DIV2\nRCC.SYSCLKFreq_VALUE=202000000\nRCC.HCLKFreq_Value=101000000\nRCC.APB1Freq_Value=50500000\nRCC.APB2Freq_Value=25250000\nRCC.FLatency=FLASH_LATENCY_2";
var a=Project("STM32F103C8Tx","F103Native",f1Clock);
var b=Project("STM32F407VGTx","F407Native",f4Clock);
var c=Project("STM32H723VGTx","H723Native",h7Clock);
var d=Project("STM32H743ZITx","H743Native",h7Clock,split:false,copy:"copy as reference");
var f1=await Emit(a);var f4=await Emit(b);var h723=await Emit(c);var h743=await Emit(d);
Check(File.ReadAllText(Path.Combine(f1,"Core/Src/usart1.c")).Contains("__HAL_RCC_USART1_CLK_ENABLE"),"F103 UART clock");
Check(File.ReadAllText(Path.Combine(f4,"Core/Src/main.c")).Contains("osc.PLL.PLLN = 336"),"F407 PLL input honored");
Check(File.ReadAllText(Path.Combine(f4,"Core/Src/usart1.c")).Contains("BaudRate = 57600"),"F407 baud honored");
Check(File.ReadAllText(Path.Combine(h723,"Core/Src/main.c")).Contains("osc.PLL.PLLFRACN = 4096"),"H723 fractional PLL");
Check(File.ReadAllText(Path.Combine(h743,"Core/Src/main.c")).Contains("MX_USART1_UART_Init"),"H743 non-split");
Check(!Directory.Exists(Path.Combine(h743,"Drivers")),"H743 SDK reference mode");
var k=Project("STM32F407VGTx","F407Keil",f4Clock,toolchain:"MDK-ARM");
string kp=await Emit(k);
var xd=XDocument.Load(Path.Combine(kp,"F407Keil.uvprojx"));
Check(xd.Descendants("Device").Single().Value=="STM32F407VGTx","Keil device");
Check(xd.Descendants("FilePath").All(p=>File.Exists(Path.Combine(kp,p.Value))),"Keil all files exist");
var main=Path.Combine(f4,"Core/Src/main.c");var outside="/* outside edit */";
var text=File.ReadAllText(main);var edited=text.Replace("  /* USER CODE END 2 */","  volatile int preserve_me = 123;\n  (void)preserve_me;\n  /* USER CODE END 2 */");
File.WriteAllText(main,edited,new UTF8Encoding(false));
var rr=await Stm32NativeProjectGenerator.GenerateAsync(db,b,f4);
Check(rr.Succeeded&&File.ReadAllText(main).Contains("preserve_me = 123"),"regeneration preserves USER CODE");
File.AppendAllText(main,outside);
var before=File.ReadAllBytes(main);
rr=await Stm32NativeProjectGenerator.GenerateAsync(db,b,f4);
Check(!rr.Succeeded&&before.SequenceEqual(File.ReadAllBytes(main)),"outside USER CODE refusal");
File.WriteAllText(main,edited,new UTF8Encoding(false));
var unmanaged=Path.Combine(output,"Unmanaged");Directory.CreateDirectory(Path.Combine(unmanaged,"Core","Src"));
File.WriteAllText(Path.Combine(unmanaged,"Core","Src","main.c"),"sentinel");
rr=await Stm32NativeProjectGenerator.GenerateAsync(db,a,unmanaged);
Check(!rr.Succeeded&&File.ReadAllText(Path.Combine(unmanaged,"Core","Src","main.c"))=="sentinel","unmanaged file preserved");
var fresh=Stm32OfficialProjectStore.Clone(b);fresh.Name="changed_without_validation";
rr=await Stm32NativeProjectGenerator.GenerateAsync(db,fresh,Path.Combine(output,"InvalidRevision"));
Check(!rr.Succeeded&&!Directory.Exists(Path.Combine(output,"InvalidRevision")),"unconfirmed revision refused");
var invalid=Project("STM32F407VGTx","BadClock",f4Clock.Replace("42000000","41000000"));
rr=await Stm32NativeProjectGenerator.GenerateAsync(db,invalid,Path.Combine(output,"BadClock"));
Check(!rr.Succeeded&&!Directory.Exists(Path.Combine(output,"BadClock")),"readback clock mismatch refused");
var bad=Project("STM32F407VGTx","UnsupportedPeripheral",f4Clock);
string badIoc=bad.VerifiedIoc.Replace("Mcu.IPNb=4","Mcu.IPNb=5\nMcu.IP4=TIM2");
Stm32OfficialProjectStore.AdoptUnqueriedSnapshot(bad,badIoc,Stm32OfficialProjectStore.Fingerprint(bad));
rr=await Stm32NativeProjectGenerator.GenerateAsync(db,bad,Path.Combine(output,bad.Name));
Check(!rr.Succeeded&&!Directory.Exists(Path.Combine(output,bad.Name)),"unsupported active peripheral refused");

// Exercise every registered device/linker profile, including the F1 PLL with HSE.
string f1Pll="RCC.SYSCLKSource=RCC_SYSCLKSOURCE_PLLCLK\nRCC.PLLSource=RCC_PLLSOURCE_HSE\nRCC.HSEState=RCC_HSE_ON\nRCC.HSE_VALUE=8000000\nRCC.PLLMUL=RCC_PLL_MUL9\nRCC.HSEPredivValue=RCC_HSE_PREDIV_DIV1\nRCC.AHBCLKDivider=RCC_SYSCLK_DIV1\nRCC.APB1CLKDivider=RCC_HCLK_DIV2\nRCC.APB2CLKDivider=RCC_HCLK_DIV1\nRCC.SYSCLKFreq_VALUE=72000000\nRCC.AHBFreq_Value=72000000\nRCC.APB1Freq_Value=36000000\nRCC.APB2Freq_Value=72000000\nRCC.FLatency=FLASH_LATENCY_2";
string h7Default="RCC.SYSCLKSource=RCC_SYSCLKSOURCE_HSI\nRCC.HSIDiv=RCC_HSI_DIV1\nRCC.HSIState=RCC_HSI_DIV1\nRCC.SYSCLKFreq_VALUE=64000000\nRCC.HCLKFreq_Value=64000000\nRCC.APB1Freq_Value=64000000\nRCC.APB2Freq_Value=64000000";
var already=new HashSet<string>(["STM32F103C8Tx","STM32F407VGTx","STM32H723VGTx","STM32H743ZITx"]);
foreach(string target in Stm32NativeProjectGenerator.SupportedReferenceNames.Where(t=>!already.Contains(t)))
{
    var variant=Project(target,target+"Native",target.StartsWith("STM32F1")?f1Pll:target.StartsWith("STM32F4")?f4Clock:h7Default,copy:"copy as reference");
    await Emit(variant);
}
var keil1=await Emit(Project("STM32F103C8Tx","F103Keil",f1Clock,toolchain:"MDK-ARM",copy:"copy as reference"));
var keil7=await Emit(Project("STM32H723VGTx","H723Keil",h7Clock,toolchain:"MDK-ARM",copy:"copy as reference"));
var keil743=await Emit(Project("STM32H743ZITx","H743Keil",h7Clock,toolchain:"MDK-ARM",copy:"copy as reference"));
foreach(var path in new[]{keil1,keil7,keil743})
{
    var file=Path.Combine(path,Path.GetFileName(path)+".uvprojx");
    var doc=XDocument.Load(file);
    Check(doc.Descendants("FilePath").All(p=>File.Exists(Path.GetFullPath(p.Value,path))),Path.GetFileName(path)+" sources resolve");
}
var voltage=Project("STM32H723VGTx","UnsupportedVos",h7Clock+"\nPWR.VOS=VOS0");
rr=await Stm32NativeProjectGenerator.GenerateAsync(db,voltage,Path.Combine(output,voltage.Name));
Check(!rr.Succeeded&&!Directory.Exists(Path.Combine(output,voltage.Name)),"unsupported voltage profile refused");
var modeOnly=Project("STM32F407VGTx","ModeOnly",f4Clock);
modeOnly.ConfirmedPeripheralModes["TIM2"]=["Internal"];
rr=await Stm32NativeProjectGenerator.GenerateAsync(db,modeOnly,Path.Combine(output,modeOnly.Name));
Check(!rr.Succeeded&&!Directory.Exists(Path.Combine(output,modeOnly.Name)),"confirmed unsupported mode refused");
var cancelled=new CancellationTokenSource();cancelled.Cancel();
rr=await Stm32NativeProjectGenerator.GenerateAsync(db,b,Path.Combine(output,"Cancelled"),cancellationToken:cancelled.Token);
Check(!rr.Succeeded&&!Directory.Exists(Path.Combine(output,"Cancelled")),"cancel before writes");
if(args.Length>1&&File.Exists(args[1]))
{
    var oldIoc=Stm32OfficialProjectStore.ImportIoc(args[1],db);
    oldIoc.Name="HistoricalF407Snapshot";
    oldIoc.LibraryCopyMode="copy as reference";
    Stm32OfficialProjectStore.AdoptUnqueriedSnapshot(oldIoc,oldIoc.InitialIoc,Stm32OfficialProjectStore.Fingerprint(oldIoc));
    await Emit(oldIoc);
}


var legacy=Stm32ProjectRules.NewProject("LegacyNative");
legacy.Pins.Add(new Stm32PinAssignment{Pin="PA9",Function="USART1_TX"});
legacy.Pins.Add(new Stm32PinAssignment{Pin="PA10",Function="USART1_RX"});
var legacyPath=Path.Combine(output,"LegacyNative");
Stm32ProjectGenerator.Generate(legacy,legacyPath);
var legacyMain=Path.Combine(legacyPath,"Core/Src/main.c");
Check(File.ReadAllText(legacyMain).Contains("__HAL_RCC_USART1_CLK_ENABLE();"),"legacy USART clock enable");
File.AppendAllText(legacyMain,"/* user outside block */");
byte[] legacyBefore=File.ReadAllBytes(legacyMain);
bool legacyRefused=false;
try{Stm32ProjectGenerator.Generate(legacy,legacyPath);}catch(InvalidDataException){legacyRefused=true;}
Check(legacyRefused&&legacyBefore.SequenceEqual(File.ReadAllBytes(legacyMain)),"legacy protected outside-marker file");


// Actual native editor pipeline (not a hand-constructed IOC): default H7
// virtual MEMORYMAP/CORTEX seed and historical HSI-divider XML alias.
var engine=new Stm32NativeEngine(db);
foreach(var target in new[]{"STM32F407VGTx","STM32H723VGTx"})
{
    var ep=Stm32OfficialProjectStore.Create(db.Entries.First(x=>x.ReferenceName==target));
    ep.Name="Live"+target;ep.LibraryCopyMode="copy as reference";
    var confirmed=engine.Confirm(ep);
    Check(confirmed.Succeeded&&confirmed.Project is not null,target+" fresh native Confirm");
    var gpio=engine.Confirm(confirmed.Project!,[new Stm32OfficialAction(Stm32OfficialActionKind.Pin,"PB0","GPIO_Output")]);
    Check(gpio.Succeeded&&gpio.Project is not null,target+" native GPIO");
    var uart=await engine.ChangePeripheralModeAsync(gpio.Project!,"USART1","Asynchronous");
    Check(uart.Succeeded&&uart.Project is not null,target+" native USART1");
    ep=uart.Project!;
    await Emit(ep);
    if(target=="STM32H723VGTx")
    {
        var actual=Stm32IocDocument.Parse(ep.VerifiedIoc);
        Check(Stm32IocDocument.GetValue(actual,"VP_MEMORYMAP_VS_MEMORYMAP.Mode")=="CurAppReg","H723 default native MemoryMap context");
        Check(Stm32IocDocument.GetValue(actual,"RCC.HSIDiv") is "RCC_PLLSAIDIVR_1" or "RCC_HSI_DIV1","H723 native HSI divisor");
        foreach(var test in new[]{("bad-memory","VP_MEMORYMAP_VS_MEMORYMAP.Mode=CurAppReg","VP_MEMORYMAP_VS_MEMORYMAP.Mode=UnknownContext"),
            ("custom-cortex","Mcu.IP0=CORTEX_M7","Mcu.IP0=CORTEX_M7\nCORTEX_M7.IPParameters=MPU")})
        {
            var badProject=Stm32OfficialProjectStore.Clone(ep);
            string badSnapshot=badProject.VerifiedIoc.Replace(test.Item2,test.Item3,StringComparison.Ordinal);
            Check(badSnapshot!=badProject.VerifiedIoc,"patched fixture "+test.Item1);
            Stm32OfficialProjectStore.AdoptUnqueriedSnapshot(badProject,badSnapshot,Stm32OfficialProjectStore.Fingerprint(badProject));
            string outPath=Path.Combine(output,test.Item1);
            var rejected=await Stm32NativeProjectGenerator.GenerateAsync(db,badProject,outPath);
            Check(!rejected.Succeeded&&!Directory.Exists(outPath),"H723 rejected "+test.Item1);
        }
        var badClock=Stm32OfficialProjectStore.Clone(ep);
        var map=new Dictionary<string,string>(Stm32IocDocument.Parse(badClock.VerifiedIoc),StringComparer.Ordinal);
        map.Remove("RCC.HSIDiv.Ext");map["RCC.HSIDiv"]="RCC_PLLSAIDIVR_3";
        Stm32OfficialProjectStore.AdoptUnqueriedSnapshot(badClock,Stm32NativeEngine.Serialize(map),Stm32OfficialProjectStore.Fingerprint(badClock));
        string badClockDir=Path.Combine(output,"BadH7HsiDiv");
        var response=await Stm32NativeProjectGenerator.GenerateAsync(db,badClock,badClockDir);
        Check(!response.Succeeded&&!Directory.Exists(badClockDir),"H723 rejected unknown HSI divider");
    }
}


// F103's original cold seed has an exact explicit No_Debug virtual mode.
// Its generated startup must preserve that mode, and warn about SWD.
var f103Project=Stm32OfficialProjectStore.Create(db.Entries.First(x=>x.ReferenceName=="STM32F103C8Tx"));
f103Project.Name="LiveSTM32F103C8Tx";f103Project.LibraryCopyMode="copy as reference";
var f103Engine=new Stm32NativeEngine(db);
var f103Start=f103Engine.Confirm(f103Project);
Check(f103Start.Succeeded&&f103Start.Project is not null,"F103 cold native Confirm");
var f103Gpio=f103Engine.Confirm(f103Start.Project!,[new Stm32OfficialAction(Stm32OfficialActionKind.Pin,"PB0","GPIO_Output")]);
Check(f103Gpio.Succeeded&&f103Gpio.Project is not null,"F103 cold native GPIO");
var f103Uart=await f103Engine.ChangePeripheralModeAsync(f103Gpio.Project!,"USART1","Asynchronous");
Check(f103Uart.Succeeded&&f103Uart.Project is not null,"F103 cold native USART1");
f103Project=f103Uart.Project!;
Check(Stm32IocDocument.GetValue(Stm32IocDocument.Parse(f103Project.VerifiedIoc),"VP_SYS_VS_ND.Mode")=="No_Debug","F103 exact No_Debug context");
string f103NativePath=Path.Combine(output,f103Project.Name);
var life=await f103Engine.GenerateAsync(f103Project,f103NativePath);
Check(life.Succeeded,"F103 cold integrated Generate "+string.Join("|",life.Errors));
string f103GpioCode=File.ReadAllText(Path.Combine(f103NativePath,"Core/Src/gpio.c"));
Check(f103GpioCode.Contains("__HAL_AFIO_REMAP_SWJ_DISABLE();")&&!f103GpioCode.Contains("__HAL_AFIO_REMAP_SWJ_NOJTAG();"),"F103 No Debug explicitly disables both JTAG and SWD");
Check(life.Log.Contains("select Serial Wire")&&File.ReadAllText(Path.Combine(f103NativePath,"README.md")).Contains("disables JTAG and SWD"),"F103 explicit generated debugger warning");
var swSelection=await f103Engine.ChangePeripheralGroupAsync(f103Project,"SYS","Debug","Serial_Wire");
// The SYS group editor can presently refuse a mode switch because of the
// default NVIC dependency. Independently test generation of an explicitly
// imported Serial_Wire snapshot, confirmed by the native editor, not a
// silently rewritten No_Debug project.
var swMap=new Dictionary<string,string>(Stm32IocDocument.Parse(f103Project.VerifiedIoc),StringComparer.Ordinal);
var debugIndex=swMap.Single(kv=>kv.Key.StartsWith("Mcu.Pin",StringComparison.Ordinal)&&kv.Value=="VP_SYS_VS_ND").Key;
swMap[debugIndex]="PA13";
int pinsNb=int.Parse(swMap["Mcu.PinsNb"]);
swMap["Mcu.Pin"+pinsNb]="PA14";swMap["Mcu.PinsNb"]=(pinsNb+1).ToString();
swMap.Remove("VP_SYS_VS_ND.Mode");swMap.Remove("VP_SYS_VS_ND.Signal");
swMap["PA13.Signal"]="SYS_JTMS-SWDIO";swMap["PA13.Mode"]="Serial_Wire";
swMap["PA14.Signal"]="SYS_JTCK-SWCLK";swMap["PA14.Mode"]="Serial_Wire";
var swProject=Stm32OfficialProjectStore.Create(db.Entries.First(x=>x.ReferenceName=="STM32F103C8Tx"));
swProject.Name="LiveSTM32F103C8TxSerialWire";swProject.LibraryCopyMode="copy as reference";
swProject.InitialIoc=Stm32NativeEngine.Serialize(swMap);
var swConfirmed=f103Engine.Confirm(swProject);
Check(swConfirmed.Succeeded&&swConfirmed.Project is not null,"F103 native confirmation of explicit imported Serial Wire "+string.Join("|",swConfirmed.Errors));
swProject=swSelection.Succeeded?swSelection.Project!:swConfirmed.Project!; swProject.Name="LiveSTM32F103C8TxSerialWire";swProject.LibraryCopyMode="copy as reference";
Console.WriteLine("F103 actual SYS group change availability: "+swSelection.Succeeded+" "+string.Join("|",swSelection.Errors));
var swDest=Path.Combine(output,swProject.Name);
var swGen=await f103Engine.GenerateAsync(swProject,swDest);
Check(swGen.Succeeded,"F103 explicit Serial Wire native generation "+string.Join("|",swGen.Errors));
var swCode=File.ReadAllText(Path.Combine(swDest,"Core/Src/gpio.c"));
Check(swCode.Contains("__HAL_AFIO_REMAP_SWJ_NOJTAG();")&&!swCode.Contains("__HAL_AFIO_REMAP_SWJ_DISABLE();"),"F103 Serial Wire preserves SWD and disables only JTAG");
var keilF103=Stm32OfficialProjectStore.Clone(f103Project);keilF103.Name="LiveF103NoDebugKeil";keilF103.Toolchain="MDK-ARM";
var keilDest=Path.Combine(output,keilF103.Name);
var keilGen=await f103Engine.GenerateAsync(keilF103,keilDest);
Check(keilGen.Succeeded&&File.Exists(Path.Combine(keilDest,keilF103.Name+".uvprojx")),"F103 No Debug native Keil");
var badModeF1=Stm32OfficialProjectStore.Clone(f103Project);
var f103Map=new Dictionary<string,string>(Stm32IocDocument.Parse(badModeF1.VerifiedIoc),StringComparer.Ordinal);
f103Map["VP_SYS_VS_ND.Mode"]="Serial_Wire";
Stm32OfficialProjectStore.AdoptUnqueriedSnapshot(badModeF1,Stm32NativeEngine.Serialize(f103Map),Stm32OfficialProjectStore.Fingerprint(badModeF1));
var badModeDest=Path.Combine(output,"F103BadDebug");
var badModeResult=await Stm32NativeProjectGenerator.GenerateAsync(db,badModeF1,badModeDest);
Check(!badModeResult.Succeeded&&!Directory.Exists(badModeDest),"F103 conflicting virtual debug representation refused");

Console.WriteLine($"PASS {checks} assertions; output={output}");
