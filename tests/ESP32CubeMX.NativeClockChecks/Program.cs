using ESP32CubeMX.Core;
using System.Diagnostics;
using System.Globalization;
var db=Stm32OfficialDatabase.Open(Stm32OfficialDatabase.DiscoverInstallation()??throw new Exception("Missing static device XML"));
if(args.Length==2&&args[0]=="--coverage")return ClockCoverage.Run(db,args[1]);
if(args.Length==3&&args[0]=="--witness")return WitnessCorpus.Run(db,args[1],args[2]);
if(args.Length==2&&args[0]=="--catalog")return ClockCatalog.Run(db,args[1]);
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