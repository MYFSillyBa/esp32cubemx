using ESP32CubeMX.Core;
using System.Diagnostics;
using System.Globalization;
var db=Stm32OfficialDatabase.Open(Stm32OfficialDatabase.DiscoverInstallation()??throw new Exception("Missing static device XML"));
if(args.Length==2&&args[0]=="--coverage")return ClockCoverage.Run(db,args[1]);
if(args.Length==3&&args[0]=="--witness")return WitnessCorpus.Run(db,args[1],args[2]);
if(args.Length==2&&args[0]=="--catalog")return ClockCatalog.Run(db,args[1]);
if(args.Length==2&&args[0]=="--targets")return TargetSweep.Run(db,args[1]);
if(args.SequenceEqual(["--import-resolve"]))return ImportResolveChecks.Run(db);
ImportResolveChecks.Run(db);
int checks=0;void Check(bool ok,string label){if(!ok)throw new InvalidDataException(label);checks++;}
static string? Raw(string i,string f)=>Stm32ClockReadback.Raw(Stm32ClockReadback.Fields(i),f);
Stm32OfficialDevice Device(string r)=>db.LoadDevice(db.Entries.First(e=>e.ReferenceName==r));
foreach(var (part,targets,active) in new (string,decimal[],string)[]{("STM32H723VGTx",[32,100,200,400],"D1CPREFreq_Value"),("STM32F407VGTx",[8,48,80],"HCLKFreq_Value"),("STM32G474RETx",[8,48,80],"HCLKFreq_Value"),("STM32F103C8Tx",[4,8],"HCLKFreq_Value")}){
    var d=Device(part);var timer=Stopwatch.StartNew();var input=$"Mcu.UserName={part}\nPA0.Signal=GPIO_Output\nPA0.GPIO_Label=UNCHANGED\n";var ioc=Stm32NativeClock.ApplyDefaults(db,d,input);
    var n=db.LoadClock(d).Nodes.First(p=>p.Kind.ToLowerInvariant()=="activeoutput"&&p.Parameter==active);
    Console.WriteLine($"{part} cold {timer.Elapsed.TotalMilliseconds:F1}ms; default {active}={Raw(ioc,active)}");Check(decimal.TryParse(Raw(ioc,active),out var first)&&first>0,"default frequency");
    foreach(var mhz in targets){timer.Restart();var solved=Stm32NativeClock.ApplyTarget(db,d,ioc,n.Id,active,mhz*1000000);
        Console.WriteLine($"  target {mhz}MHz reached in {timer.Elapsed.TotalMilliseconds:F1}ms; SYS={Raw(solved,"SYSCLKFreq_VALUE")} HCLK={Raw(solved,"HCLKFreq_Value")} APB1={Raw(solved,"APB1Freq_Value")} latency={Raw(solved,"FLatency")}");
        Check(Raw(solved,active)==(mhz*1000000).ToString(CultureInfo.InvariantCulture),"exact active target");
        Check(solved.Contains("PA0.GPIO_Label=UNCHANGED")&&solved.Contains("PA0.Signal=GPIO_Output"),"pin ownership preserved");
        Check(Raw(Stm32NativeClock.ApplyDefaults(db,d,solved),active)==Raw(solved,active),"reloading re-evaluates to same frequency from real controls");
        var spoof=solved.Replace("RCC."+active+"="+Raw(solved,active),"RCC."+active+"=1234");
        Check(Raw(Stm32NativeClock.ApplyDefaults(db,d,spoof),active)==Raw(solved,active),"derived spoof never drives the result");
    }
    try{Stm32NativeClock.ApplyTarget(db,d,ioc,n.Id,active,999999999999);throw new Exception("impossible target accepted");}catch(InvalidDataException){checks++;}
    Check(Raw(ioc,active)==first.ToString(CultureInfo.InvariantCulture),"impossible target leaves immutable input");
}
foreach(var (name,hsi) in new[]{("STM32H723VGTx","64000000"),("STM32H743VITx","64000000"),("STM32G474RETx","16000000"),("STM32F407VGTx","16000000"),("STM32F103C8Tx","8000000")}){
    var f=Stm32NativeClock.ApplyDefaults(db,Device(name),$"Mcu.UserName={name}\n");
    var values=Stm32ClockReadback.Fields(f);
    Check(values.GetValueOrDefault("RCC.HSI_VALUE.Ext")==hsi,"fresh displayed HSI must match the model: "+name);
    Check(values.ContainsKey("RCC.HSE_VALUE.Ext")&&values.ContainsKey("RCC.SYSCLKSource.Ext"),"fresh physical source and mux selectors present: "+name);
}
{
    var h=Device("STM32H723VGTx");string original="Mcu.UserName=STM32H723VGTx\nRCC.UnsupportedClockFreq_Value=314159\nRCC.IPParameters=UnsupportedClockFreq_Value\n";
    Check(Stm32NativeClock.ApplyDefaults(db,h,original)==original,"unknown imported output preserved byte-for-byte");
    try{Stm32NativeClock.ApplyDefaults(db,h,original,true);throw new Exception("uncertain historic frequency incorrectly accepted");}
    catch(InvalidDataException ex){Check(ex.Message.Contains("UnsupportedClockFreq_Value"),"strict RCC changes roll back and name unresolved historical output");}
}
// Representative corrections proved by historic initialization witnesses, never
// by the stored derived output as a graph input.
foreach(var (part,node,frequency) in new (string,string,decimal)[]{
    ("STM32F412RETx","I2S1output",96000000),
    ("STM32F413RGTx","I2S2output",96000000),
    ("STM32H7A3IGTx","DFSDM2output",64000000),
    ("STM32H723VETx","QSPIoutput",64000000),
    ("STM32U031C6Tx","RNGoutput",4000000),
    ("STM32WBA23CEUx","SAI1output",16000000),
    ("STM32WBA62CGUx","SAI1output",16000000),
    ("STM32MP231AAJx","FOUTPOSTDIV4",1600000000),
    ("STM32N645A0HxQ","FOUTPOSTDIV1",1600000000)
}){
    var initial=Stm32NativeClock.InspectNodes(db,Device(part),"Mcu.UserName="+part+"\n");
    Check(initial.GetValueOrDefault(node)==frequency,"documented correction: "+part+"/"+node);
}
{
    var wb=Device("STM32WB35CCUxA");
    var ioc=Stm32NativeClock.ApplyDefaults(db,wb,"Mcu.UserName=STM32WB35CCUxA\n");
    Check(Raw(ioc,"SAI1CLockSelection")=="RCC_SAI1CLKSOURCE_PLLSAI1","WB SAI1 reset selector per RM0434");
    var clocks=Stm32NativeClock.InspectNodes(db,wb,ioc);
    Check(clocks["SAI1output"]==clocks["PLLSAI1P"]&&clocks["SAI1output"]>0,"WB SAI1 uses PLLSAI1P (not arbitrary display value)");
}
{
    string Fresh(string name,string tail="")=>Stm32NativeClock.ApplyDefaults(db,Device(name),"Mcu.UserName="+name+"\n"+tail);
    string Solve(string part,string initial,string id,string key,decimal mhz)=>Stm32NativeClock.ApplyTarget(db,Device(part),initial,id,key,mhz*1000000m);
    string f103=Fresh("STM32F103C8Tx");
    var f64=Solve("STM32F103C8Tx",f103,"AHBOutput","HCLKFreq_Value",64);
    Check(Raw(f64,"FLatency")=="FLASH_LATENCY_2"&&Raw(f64,"APB1Freq_Value")=="32000000","F103 high target flash and bus limit");
    var f4=Fresh("STM32F407VGTx","Mcu.IP0=RCC\nMcu.IP1=USB_OTG_FS\nMcu.IPNb=2\nRCC.PLLSource=RCC_PLLSOURCE_HSI\nRCC.PLLM=16\nRCC.PLLN=192\nRCC.PLLQ=4\nRCC.IPParameters=PLLSource,PLLM,PLLN,PLLQ\n");
    Check(Raw(f4,"48MHZClocksFreq_Value")=="48000000","F407 active USB baseline 48MHz");
    var high=Solve("STM32F407VGTx",f4,"AHBOutput","HCLKFreq_Value",168);
    Check(Raw(high,"HCLKFreq_Value")=="168000000"&&Raw(high,"48MHZClocksFreq_Value")=="48000000","F407 CPU168 with independent USB still48");
    Check(Raw(high,"PLLQ")=="7"&&Raw(high,"FLatency")=="FLASH_LATENCY_5"&&Raw(high,"FamilyName")=="M","F407 real PLLQ, physical class, flash latency");
    var f446=Fresh("STM32F446RCTx");
    var over=Solve("STM32F446RCTx",f446,"AHBOutput","HCLKFreq_Value",180);
    Check(Raw(over,"PWREXT_OverDrive")=="PWREXT_OverDrive_ACTIVATED","F446180 requires overdrive");
    var low=Fresh("STM32F446RCTx","RCC.VDD_VALUE=1.8\nRCC.IPParameters=VDD_VALUE\n");
    try{Solve("STM32F446RCTx",low,"AHBOutput","HCLKFreq_Value",180);throw new Exception("low supply overdrive accepted");}
    catch(InvalidDataException){checks++;}
    var h723=Fresh("STM32H723VGTx");var h520=Solve("STM32H723VGTx",h723,"D1CPREOutput","D1CPREFreq_Value",520);
    Check(Raw(h520,"HCLKFreq_Value")=="260000000"&&Raw(h520,"FLatency")=="FLASH_LATENCY_3"&&Raw(h520,"PWR_Regulator_Voltage_Scale")=="PWR_REGULATOR_VOLTAGE_SCALE0","H723520 needs VOS0, 260MHz HCLK, flash3");
    try{Solve("STM32H723VGTx",h723,"D1CPREOutput","D1CPREFreq_Value",550);throw new Exception("unconfirmed option byte accepted");}
    catch(InvalidDataException ex){Check(ex.Message.Contains("CPU_FREQ_BOOST"),"550MHz prerequisite explained");}
    var h743y=Fresh("STM32H743VITx","RCC.ProductRev=revY\nRCC.IPParameters=ProductRev\n");
    try{Solve("STM32H743VITx",h743y,"D1CPREOutput","D1CPREFreq_Value",480);throw new Exception("revY overclock accepted");}
    catch(InvalidDataException){checks++;}
    var g4=Fresh("STM32G474RETx");var g170=Solve("STM32G474RETx",g4,"AHBOutput","HCLKFreq_Value",170);
    Check(Raw(g170,"PWR_Regulator_Voltage_Scale")=="PWR_REGULATOR_VOLTAGE_SCALE1_BOOST"&&Raw(g170,"FLatency")=="FLASH_LATENCY_4","G474 170MHz VOS BOOST/latency");
    var u5=Fresh("STM32U575ZITx","Mcu.ContextProject=TrustZoneDisabled\n");
    var u160=Solve("STM32U575ZITx",u5,"AHBOutput","HCLKFreq_Value",160);
    Check(Raw(u160,"PWR_Regulator_Voltage_Scale")=="PWR_REGULATOR_VOLTAGE_SCALE1"&&Raw(u160,"FLatency")=="FLASH_LATENCY_4","U5 non-secure exact 160MHz scale1/flash4");
    var wba=Fresh("STM32WBA23CEUx","Mcu.ContextProject=TrustZoneDisabled\nMxDb.Version=DB.6.0.170\n");
    var w64=Solve("STM32WBA23CEUx",wba,"AHBOutput","HCLKFreq_Value",64);
    Check(Raw(w64,"HCLK5Freq_Value")=="32000000"&&Raw(w64,"AHB5CLKDivider")=="RCC_SYSCLK_PLL1_DIV2","WBA2 same-schema official dual bus divider");
    var secure=Fresh("STM32U575ZITx","Mcu.ContextProject=TrustZoneEnabled\n");
    try{Solve("STM32U575ZITx",secure,"AHBOutput","HCLKFreq_Value",160);throw new Exception("secure clock edit accepted");}
    catch(InvalidDataException){checks++;}
}
var lists=args.Where(a=>!a.StartsWith("--")).SelectMany(a=>Directory.Exists(a)?Directory.GetFiles(a,"*.ioc"):new[]{a}).ToArray();
int read=0,agree=0,unknown=0,diff=0;foreach(var path in lists){
    string ioc=path.EndsWith(".stmx",StringComparison.OrdinalIgnoreCase)?Stm32OfficialProjectStore.Load(path).VerifiedIoc:File.ReadAllText(path);
    var fields=Stm32ClockReadback.Fields(ioc);var r=Stm32IocDocument.IdentifyReference(fields);if(r==null)continue;
    var entry=db.Entries.FirstOrDefault(e=>e.ReferenceName==r||e.DescriptorName==r);if(entry==null)continue;
    var after=Stm32ClockReadback.Fields(Stm32NativeClock.ApplyDefaults(db,db.LoadDevice(entry),ioc));read++;
    foreach(var (key,v) in fields.Where(k=>k.Key.StartsWith("RCC.")&&k.Key.Contains("Freq",StringComparison.OrdinalIgnoreCase)&&!k.Key.EndsWith(".Ext")&&decimal.TryParse(k.Value,out _))){
        var raw=Stm32ClockReadback.Raw(after,key[4..]);if(raw==null){unknown++;Console.WriteLine($"UNKNOWN {entry.ReferenceName} {Path.GetFileName(path)} {key}");continue;}
        if(decimal.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out var x)&&Math.Abs(x-decimal.Parse(v,CultureInfo.InvariantCulture))<=1){agree++;continue;}
        diff++;Console.WriteLine($"MISMATCH {entry.ReferenceName} {Path.GetFileName(path)} {key} original={v} native={raw}");}
}
Console.WriteLine($"Native checks={checks}; offline reference snapshots={read}, ±1 Hz matches={agree}, unknown={unknown}, mismatches={diff}.");
return args.Contains("--strict")&&(diff!=0||unknown!=0)?2:0;