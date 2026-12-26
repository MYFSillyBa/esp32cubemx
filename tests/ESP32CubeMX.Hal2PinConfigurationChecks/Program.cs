using ESP32CubeMX.Core;
using System.Text.Json.Nodes;

if(args.Length is <2 or >3 || args.Length==3&&args[2]!="--all") throw new ArgumentException("Usage: Hal2PinConfigurationChecks <dfp-directory> <scratch-directory> [--all]");
var cat=Stm32Hal2Catalog.Open(args[0]);
string scratch=Path.Combine(Path.GetFullPath(args[1]),"config-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);int count=0;
void Is(bool ok,string name){if(!ok)throw new Exception(name);count++;}
void Reject(Action action,string name)
{
    try{action();}
    catch(Exception ex)when(ex is InvalidDataException or NotSupportedException){count++;return;}
    throw new Exception("Unexpectedly accepted: "+name);
}
foreach(var pack in new[]{"stm32c5xx_dfp","stm32g5xx_dfp","stm32h7pxx_dfp"})
{
    var entry=cat.Entries.First(e=>e.PackName==pack&&e.Package.StartsWith("LQFP"));
    var sku=entry.OrderCodes.First();
    var pins=Stm32Hal2Metadata.LoadPinout(cat.ResolveDescriptor(entry,"pinout")!);
    var ips=Stm32Hal2Metadata.LoadPeripherals(cat.ResolveDescriptor(entry,"peripherals")!);
    var lim=Stm32Hal2Metadata.LoadLimitations(cat.ResolveDescriptor(entry,"limitations")!).For(sku)!;
    Reject(()=>Stm32Hal2PinConfiguration.Create(cat,entry,"not-a-SKU","NoTZ"),"invented order");
    foreach(string ctx in new[]{"","SecureOnly","Secure","NonSecure","unknown"})
        Reject(()=>Stm32Hal2PinConfiguration.Create(cat,entry,sku,ctx),"unsupported context");
    var cfg=Stm32Hal2PinConfiguration.Create(cat,entry,sku,"NoTZ");
    var alias=pins.Positions.Where(p=>p.Bonds.Count!=1 || p.Bonds.Any(b=>b.HasSharing) ||
        p.Bonds.Any(b=>b.DiePad.Contains("OSC")||b.DiePad.Contains("SWD")||b.DiePad.Contains("SWCLK")));
    foreach(var p in alias)Is(cfg.Candidates(p.Position).Count==0,"shared/debug/clock/NC route rejected: "+p.Position);
    var all=pins.Positions.SelectMany(p=>cfg.Candidates(p.Position)).ToArray();
    Is(all.Length>5,"real SKU exposes candidates");
    foreach(var r in all)
    {
        var source=pins.SignalsForPad(r.DiePad).Single(s=>s.Name==r.Signal&&s.Alternate==r.Alternate);
        var ip=ips.Find(source.Instance)!;
        Is(!lim.RemovedPeripherals.Contains(ip.Name)&&!lim.RemovedPeripherals.Contains(ip.Id),"excluded SKU peripheral");
        Is(pins.ValidatePhysicalRoutes([r]).Count==0,"candidate is exact physical route");
    }
    var uart=all.First(r=>r.DiePad=="PA9"&&r.Signal=="USART1_TX");
    var gpio=all.Single(r=>r.DiePad=="PA9"&&r.Signal=="GPIO");
    var other=all.First(r=>r.DiePad!="PA9"&&r.Signal=="GPIO");
    Is(uart.Alternate==7,"PA9 USART1_TX AF7");
    cfg.Assign(gpio); cfg.Assign(other); cfg.Assign(uart);
    Is(cfg.Routes.Count==2&&cfg.Routes.Contains(uart)&&!cfg.Routes.Contains(gpio),"atomic replacement");
    Reject(()=>cfg.Assign(uart with {Alternate=4}),"invented AF");
    Reject(()=>cfg.Assign(uart with {DiePad=other.DiePad}),"wrong pad");
    Is(cfg.Routes.Contains(uart)&&cfg.Routes.Contains(other),"failed edits leave state unchanged");
    var parallel=all.Where(r=>r.Alternate!=null).GroupBy(r=>r.Signal).First(g=>g.Select(r=>r.Position).Distinct().Count()>1);
    var trial=Stm32Hal2PinConfiguration.Create(cat,entry,sku,"NoTZ");
    var first=parallel.First();var second=parallel.First(r=>r.Position!=first.Position);
    trial.Assign(first);Reject(()=>trial.Assign(second),"duplicate AF signal");Is(trial.Routes.Count==1&&!trial.Routes.Contains(second),"duplicate atomic");
    Is(cfg.Undo()&&cfg.Routes.Contains(gpio),"undo restore GPIO");
    Is(cfg.Remove(other.Position)&&!cfg.Routes.Contains(other)&&cfg.Undo()&&cfg.Routes.Contains(other),"clear undo");
    string file=Path.Combine(scratch,entry.ReferenceName+".stmx");
    cfg.Save(file);cfg.Save(file);
    var read=Stm32Hal2PinConfiguration.Load(cat,file);
    Is(read.Entry.Id==entry.Id&&read.OrderCode==sku&&read.Context=="NoTZ"&&read.Routes.SequenceEqual(cfg.Routes)&&!read.CanUndo,"round trip");
    Reject(()=>cfg.Save(Path.Combine(scratch,"do-not-touch.ioc")),"old format");
    var json=JsonNode.Parse(File.ReadAllText(file))!.AsObject();
    var bad=Path.Combine(scratch,"tampered.stmx");
    foreach(string key in new[]{"DescriptorFingerprint","Die","Package","Device","OrderCode","Context","Format"})
    {
        var copy=json.DeepClone();copy[key]="WRONG";File.WriteAllText(bad,copy.ToJsonString());
        Reject(()=>Stm32Hal2PinConfiguration.Load(cat,bad),"invalid "+key);
    }
    var duplicate=json.DeepClone();var arr=duplicate["Routes"]!.AsArray();arr.Add(arr[0]!.DeepClone());File.WriteAllText(bad,duplicate.ToJsonString());
    Reject(()=>Stm32Hal2PinConfiguration.Load(cat,bad),"duplicate stored position");
    File.WriteAllText(bad,"{\"foreign\":true}");Reject(()=>cfg.Save(bad),"foreign document overwrite");
    Is(File.ReadAllText(bad)=="{\"foreign\":true}","foreign document preserved");
    Console.WriteLine($"{sku}/{entry.Package}: {all.Length} editable package-level candidates; PA9/{uart.Position}/AF{uart.Alternate}, NoTZ");
}
foreach(var sku in new[]{"STM32C531CBT6","STM32G553CBT6","STM32H7P4VGT6"})
{
    var entry=cat.Entries.Single(e=>e.OrderCodes.Contains(sku));
    var pins=Stm32Hal2Metadata.LoadPinout(cat.ResolveDescriptor(entry,"pinout")!);
    var cfg=Stm32Hal2PinConfiguration.Create(cat,entry,sku,"NoTZ");
    var pa9=pins.Bonds.Single(b=>b.DiePad=="PA9").Position;
    var c=cfg.Candidates(pa9); var gpio=c.Single(r=>r.Signal=="GPIO"); var uart=c.Single(r=>r.Signal=="USART1_TX");
    Is(!cfg.SupportsGpioSettings(pa9)&&cfg.GetGpio(pa9)==null,"no electrical inference before routing");
    cfg.Assign(gpio);
    Is(cfg.SupportsGpioSettings(pa9)&&cfg.GetGpio(pa9)==null,"GPIO must be explicit");
    foreach(var pull in new[]{"None","Up","Down"})
    foreach(var setting in new[]{new Stm32Hal2GpioSettings("Input",pull,null),new("OutputPushPull",pull,false),new("OutputPushPull",pull,true)})
    {
        cfg.SetGpio(pa9,setting);Is(cfg.GetGpio(pa9)==setting,"explicit GPIO matrix");
    }
    var expected=cfg.GetGpio(pa9)!;
    foreach(var bad in new[]{new Stm32Hal2GpioSettings("Input","None",false),new("OutputPushPull","Up",null),new("OpenDrain","Down",false),new("Input","unknown",null)})
        Reject(()=>cfg.SetGpio(pa9,bad),"invalid electrical parameter");
    Is(cfg.GetGpio(pa9)==expected,"bad GPIO edits atomic");
    cfg.Assign(uart);Is(cfg.GetGpio(pa9)==null&&!cfg.SupportsGpioSettings(pa9),"AF clears GPIO intent");
    Reject(()=>cfg.SetGpio(pa9,expected),"no electrical write to AF");
    Is(cfg.Undo()&&cfg.GetGpio(pa9)==expected&&cfg.Routes.Contains(gpio),"undo restores explicit settings");
    cfg.Remove(pa9);Is(cfg.GetGpio(pa9)==null&&cfg.Undo()&&cfg.GetGpio(pa9)==expected,"remove/undo electrical state");
    cfg.Assign(uart);cfg.Assign(gpio);Is(cfg.GetGpio(pa9)==null,"fresh GPIO not inferred from history");
    cfg.SetGpio(pa9,expected);
    string path=Path.Combine(scratch,sku+".stmx");cfg.Save(path);
    var read=Stm32Hal2PinConfiguration.Load(cat,path);
    Is(!read.CanUndo&&read.Routes.SequenceEqual(cfg.Routes)&&read.GetGpio(pa9)==expected,"roundtrip electrical state");
    var json=JsonNode.Parse(File.ReadAllText(path))!;
    json["Gpio"]![pa9]!["Mode"]="unsupported";File.WriteAllText(path,json.ToJsonString());
    Reject(()=>Stm32Hal2PinConfiguration.Load(cat,path),"tampered electrical state");
    Reject(()=>cfg.Save(path),"tampered HAL2 file cannot be overwritten"); path=Path.Combine(scratch,sku+"-copy.stmx"); cfg.Save(path);json=JsonNode.Parse(File.ReadAllText(path))!;json.AsObject().Remove("Gpio");File.WriteAllText(path,json.ToJsonString());
    Is(Stm32Hal2PinConfiguration.Load(cat,path).GetGpio(pa9)==null,"legacy routes have no implicit settings");
    Console.WriteLine($"{sku}/{entry.Package}: exact explicit electrical GPIO profiles pass");
}
var testEntry=cat.Entries.First(e=>e.PackName=="stm32c5xx_dfp");
var testCfg=Stm32Hal2PinConfiguration.Create(cat,testEntry,testEntry.OrderCodes[0],"NoTZ");
string unified=Path.Combine(scratch,"hal2.stmx"), legacy=Path.Combine(scratch,"legacy.stmx"), official=Path.Combine(scratch,"official.stmx"), old=Path.Combine(scratch,"old.stm2mx");
testCfg.Save(unified);
File.Copy(unified,old);
Is(Stm32Hal2PinConfiguration.Load(cat,old).Entry.Id==testEntry.Id,"old internal extension remains readable");
Reject(()=>testCfg.Save(old),"old extension not saved");
var l=new Stm32ProjectConfig();
var o=new Stm32OfficialProject{DeviceId="STM32H723VGT6",ReferenceName="STM32H723VGT6"};
Stm32ProjectStore.Save(l,legacy); Stm32OfficialProjectStore.Save(o,official);
Is(Stm32ProjectFileFormat.Detect(unified)==Stm32ProjectFormat.Hal2,"HAL2 routed by content");
Is(Stm32ProjectFileFormat.Detect(legacy)==Stm32ProjectFormat.Legacy,"legacy routed by content");
Is(Stm32ProjectFileFormat.Detect(official)==Stm32ProjectFormat.Official,"official routed by content");
var allFiles=new[]{unified,legacy,official};
var before=allFiles.ToDictionary(p=>p,File.ReadAllText);
Reject(()=>Stm32ProjectStore.Save(l,unified),"legacy cannot overwrite HAL2");
Reject(()=>Stm32ProjectStore.Save(l,official),"legacy cannot overwrite official");
Reject(()=>Stm32OfficialProjectStore.Save(o,unified),"official cannot overwrite HAL2");
Reject(()=>Stm32OfficialProjectStore.Save(o,legacy),"official cannot overwrite legacy");
Reject(()=>testCfg.Save(legacy),"HAL2 cannot overwrite legacy");
Reject(()=>testCfg.Save(official),"HAL2 cannot overwrite official");
foreach(var p in allFiles)Is(File.ReadAllText(p)==before[p],"cross-format failures preserve files");
Reject(()=>Stm32ProjectStore.Load(unified),"legacy cannot load HAL2");
Reject(()=>Stm32OfficialProjectStore.Load(unified),"official cannot load HAL2");
string malformed=Path.Combine(scratch,"unsupported.stmx");
foreach(string raw in new[]{"{", "{}", "{\"FormatVersion\":100}", "{\"Format\":\"SECubemx.HAL2.PinRouting/2\"}", "{\"FormatVersion\":2,\"formatversion\":1}"})
{
    File.WriteAllText(malformed,raw);
    Reject(()=>testCfg.Save(malformed),"HAL2 protects unrecognized content");
    Reject(()=>Stm32ProjectStore.Save(l,malformed),"legacy protects unrecognized content");
    Reject(()=>Stm32OfficialProjectStore.Save(o,malformed),"official protects unrecognized content");
    Is(File.ReadAllText(malformed)==raw,"unrecognized content unchanged");
}
Stm32ProjectStore.Save(l,legacy);Stm32OfficialProjectStore.Save(o,official);testCfg.Save(unified);
Is(Stm32ProjectStore.Load(legacy).Target==l.Target&&Stm32OfficialProjectStore.Load(official).DeviceId==o.DeviceId,"normal same-format update");

if(args.Length==3)
{
    int skus=0, options=0, gpioModels=0; var counts=new Dictionary<string,int>();
    foreach(var entry in cat.Entries)
    {
        var pins=Stm32Hal2Metadata.LoadPinout(cat.ResolveDescriptor(entry,"pinout")!);
        foreach(var sku in entry.OrderCodes)
        {
            var profile=Stm32Hal2PinConfiguration.Create(cat,entry,sku,"NoTZ");
            int n=0; Stm32Hal2Route? probe=null;
            foreach(var p in pins.Positions)
            {
                var candidates=profile.Candidates(p.Position);n+=candidates.Count;
                probe??=candidates.FirstOrDefault(r=>r.Signal=="GPIO");
                Is(candidates.All(r=>r.Position==p.Position && p.Bonds.Count==1 && p.Bonds[0].DiePad==r.DiePad),"SKU package positions "+sku);
            }
            Is(probe!=null,"SKU exposes at least one ordinary GPIO: "+sku);
            profile.Assign(probe!);Is(profile.Routes.Contains(probe!),"SKU assign "+sku);
            if(profile.SupportsGpioSettings(probe!.Position))gpioModels++;
            options+=n;skus++;
        }
        counts[entry.Family]=counts.GetValueOrDefault(entry.Family)+1;
    }
    Console.WriteLine($"Exhaustive: {cat.Entries.Count} PPN / {skus} exact order codes; {options} per-order candidate routes; {gpioModels} explicit electrical settings profiles.");
    Is(cat.Entries.Count==383 && skus==941 && gpioModels==55,"current audited inventory");
}
Console.WriteLine($"PASS {count} assertions; real DFPs, transactions, exact identities, persistence. No hardware or firmware tested.");
