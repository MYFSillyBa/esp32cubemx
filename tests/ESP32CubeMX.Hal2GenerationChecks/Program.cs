using System.Diagnostics;
using System.Text.RegularExpressions;
using ESP32CubeMX.Core;

if(args.Length!=2)throw new ArgumentException("Usage: Hal2GenerationChecks <hal2-catalog-root> <scratch-parent>");
var catalog=Stm32Hal2Catalog.Open(args[0]); string scratch=Path.Combine(Path.GetFullPath(args[1]),"generation "+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch); int checks=0;
void Check(bool value,string message){if(!value)throw new Exception(message);Interlocked.Increment(ref checks);}
void Reject(Action action){try{action();}catch(Exception ex) when(ex is NotSupportedException or InvalidDataException or IOException){Interlocked.Increment(ref checks);return;}throw new Exception("Unexpected acceptance");}
string Run(string dir,string command,params string[] arguments)
{
    var start=new ProcessStartInfo(command){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=dir};
    foreach(var arg in arguments)start.ArgumentList.Add(arg);
    using var proc=Process.Start(start)!;var stdout=proc.StandardOutput.ReadToEndAsync();var stderr=proc.StandardError.ReadToEndAsync();
    proc.WaitForExit();string log=stdout.Result+"\n"+stderr.Result;File.AppendAllText(Path.Combine(dir,"validation.log"),log);
    if(proc.ExitCode!=0)throw new Exception(command+" exited "+proc.ExitCode+": "+log);return log;
}
var supported=catalog.Entries.SelectMany(e=>e.OrderCodes.Where(s=>Stm32Hal2ProjectGenerator.IsSupported(e.Ppn,s,"NoTZ"))).Order().ToArray();
Check(supported.Length==55,"expected 55 exact orders");
var failed=new System.Collections.Concurrent.ConcurrentQueue<string>();
Parallel.ForEach(supported,new ParallelOptions{MaxDegreeOfParallelism=3},sku=>
{
    try {
    var entry=catalog.Entries.Single(x=>x.OrderCodes.Contains(sku));
    Check(Stm32Hal2ProjectGenerator.IsSupported(entry.ReferenceName,sku,"NoTZ"),sku);
    Check(!Stm32Hal2ProjectGenerator.IsSupported(entry.ReferenceName,sku,"Secure"),"no guessed secure mode");
    Check(!Stm32Hal2ProjectGenerator.IsSupported(entry.ReferenceName,"invalid","NoTZ"),"exact order");
    var doc=Stm32Hal2PinConfiguration.Create(catalog,entry,sku,"NoTZ");
    var pinout=Stm32Hal2Metadata.LoadPinout(catalog.ResolveDescriptor(entry,"pinout")!);
    var routes=pinout.Positions.SelectMany(p=>doc.Candidates(p.Position)).ToArray();
    var gpios=routes.Where(x=>x.Signal=="GPIO").ToArray();
    var a=gpios.Where(g=>routes.Any(x=>x.Position==g.Position && x.Alternate!=null))
               .OrderBy(g=>g.DiePad=="PA9"?0:1).ThenBy(g=>g.DiePad,StringComparer.Ordinal).First();
    var b=gpios.Where(g=>g.DiePad[1]!=a.DiePad[1]).OrderBy(g=>g.DiePad.StartsWith("PB",StringComparison.Ordinal)?0:1)
               .ThenBy(g=>g.DiePad,StringComparer.Ordinal).First();
    var path=Path.Combine(scratch,sku+" GPIO project");
    Reject(()=>Stm32Hal2ProjectGenerator.Generate(doc,path));Check(!Directory.Exists(path),"empty route produced no files");
    doc.Assign(a);Reject(()=>Stm32Hal2ProjectGenerator.Generate(doc,path));Check(!Directory.Exists(path),"missing intent produced no files");
    doc.SetGpio(a.Position,new("OutputPushPull","Up",true));doc.Assign(b);doc.SetGpio(b.Position,new("Input","Down",null));
    var af=routes.First(x=>x.Position==a.Position && x.Alternate!=null);doc.Assign(af);
    Reject(()=>Stm32Hal2ProjectGenerator.Generate(doc,path));Check(!Directory.Exists(path),"unsupported AF produced no files");doc.Undo();
    Stm32Hal2ProjectGenerator.Generate(doc,path);var main=File.ReadAllText(Path.Combine(path,"Core","Src","main.c"));
    Check(main.Contains("HAL_GPIO_PIN_SET")&&main.Contains("HAL_GPIO_PULL_UP")&&main.Contains("HAL_GPIO_PULL_DOWN"),"explicit choices");
    Check(main.Contains("HAL_GPIO_MODE_INPUT")&&main.Contains("HAL_GPIO_MODE_OUTPUT"),"both modes");
    Check(main.Contains($"HAL_RCC_GPIO{b.DiePad[1]}_EnableClock")&&main.Contains($"HAL_GPIO{a.DiePad[1]}, HAL_GPIO_PIN_{a.DiePad[2..]}"),"actual pins");
    Reject(()=>Stm32Hal2ProjectGenerator.Generate(doc,path));Check(File.ReadAllText(Path.Combine(path,"Core","Src","main.c"))==main,"preserved existing output");
    string snap=Path.Combine(path,sku+".stmx");var reopened=Stm32Hal2PinConfiguration.Load(catalog,snap);
    Check(reopened.GetGpio(a.Position)==doc.GetGpio(a.Position) && reopened.GetGpio(b.Position)==doc.GetGpio(b.Position),"reopen");
    Run(path,"cmake","-S",".","-B","build","-G","Ninja");
    Run(path,"cmake","--build","build","--parallel","2");
    var elf=Path.Combine(path,"build",sku+".elf");var bin=Path.Combine(path,"build",sku+".bin");
    Check(File.Exists(elf) && File.Exists(bin),"ELF and BIN");
    var sections=Run(path,"arm-none-eabi-objdump","-h",elf);Check(Regex.IsMatch(sections,@"\.vectors\s+[\da-fA-F]+\s+08000000\b"),"Flash vector base");
    var bytes=File.ReadAllBytes(bin);Check(bytes.Length>100 && bytes.Length<128*1024,"reasonable actual binary size");
    Check((BitConverter.ToUInt32(bytes,4)&0xff000001)==0x08000001,"Thumb Reset vector in flash");
    Console.WriteLine($"{sku} {a.DiePad}=output-high/pull-up, {b.DiePad}=input/pull-down; ELF {new FileInfo(elf).Length}, BIN {bytes.Length} bytes.");
    } catch(Exception ex){failed.Enqueue(sku+": "+ex);Console.Error.WriteLine(sku+": "+ex.Message);}
});
if(!failed.IsEmpty) throw new Exception(string.Join("\n",failed));
Console.WriteLine($"{checks} checks; artifacts: {scratch}");
