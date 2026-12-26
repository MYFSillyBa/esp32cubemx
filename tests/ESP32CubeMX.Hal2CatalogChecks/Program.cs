using ESP32CubeMX.Core;
using System.Text.Json;
using System.Diagnostics;

var timer=Stopwatch.StartNew();
var catalog=Stm32Hal2Catalog.Open(args[0]);
Console.WriteLine($"HAL2 open {timer.ElapsedMilliseconds} ms, {catalog.Entries.Count} entries, {catalog.Diagnostics.Count} diagnostics");
int n=0;
void C(bool ok,string label){if(!ok)throw new InvalidDataException("FAIL "+label);n++;}
foreach(var (name,ppns,orders) in new[]{("stm32c5xx_dfp",178,584),("stm32g5xx_dfp",163,315),("stm32h7pxx_dfp",42,42)})
{
    var entries=catalog.Entries.Where(e=>e.PackName==name).ToArray();
    Console.WriteLine($"{name}: {entries.Length} PPN, {entries.Sum(e=>e.OrderCodes.Count)} exact ordercodes");
    C(entries.Length==ppns,name+" PPN count");C(entries.Sum(e=>e.OrderCodes.Count)==orders,name+" ordercode count");
    C(entries.All(x=>x.Complete),name+" all six descriptor groups");
    foreach(var entry in entries)
    {
        C(entry.Id.StartsWith("hal2:")&&entry.OrderCodes.Count>0&&entry.DieName.Length>0&&entry.Package.Length>0,entry.ReferenceName+" real identity");
        if(name=="stm32g5xx_dfp")
            C(entry.ExecutionEngines.Select(x=>x.Name).ToHashSet().SetEquals(["SecureOnly","Secure","NonSecure","NoTZ"])&&entry.ExecutionEngines.Single(x=>x.IsDefault).Name=="NoTZ",entry.ReferenceName+" exact security context");
        else C(entry.ExecutionEngines.Count==0,entry.ReferenceName+" no fabricated execution engine");
        foreach(var kind in new[]{"pinout","peripherals","clock","EXTI","DMA","NVIC"})
            C(catalog.ResolveDescriptor(entry,kind) is {Length:>0},entry.ReferenceName+" real descriptor "+kind);
        using var pin=catalog.ReadDescriptor(entry,"pinout");
        var c=pin.RootElement.GetProperty("characteristics");
        C(c.GetProperty("package_name").GetString()==entry.Package&&c.GetProperty("die_name").GetString()==entry.DieName,
            entry.ReferenceName+" descriptor package/die");
        C(pin.RootElement.GetProperty("package_pins").GetArrayLength()>0,entry.ReferenceName+" physical pad positions");
        C(catalog.ResolveDescriptor(entry,"not-authorized")==null,"unknown descriptor rejected");
    }
}
C(catalog.Entries.Select(e=>e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()==383,"unique HAL2 identities");
C(catalog.Diagnostics.Count==10&&catalog.Diagnostics.All(x=>x.Contains("Known upstream C5 schema declaration discrepancy")),"only witnessed schema contradictions");
C(catalog.Entries.All(e=>e.Descriptors.Values.Where(d=>d.Available).All(d=>d.ActualVersion==d.Version)),"actual descriptor data versions");
foreach(var d in catalog.Diagnostics)Console.WriteLine(d);
Console.WriteLine($"{n} HAL2 catalog checks passed; total={timer.ElapsedMilliseconds} ms");

if(args.Length==2)
{
    // Use a modified *fixture* pack version in an isolated new directory; do
    // not edit the bundled official manifests, or label this a real ST release.
    var family=catalog.Entries.First(e=>e.Family.Contains("H7P",StringComparison.Ordinal));
    var bundled=Path.GetDirectoryName(Directory.GetFiles(Path.Combine(Path.GetFullPath(args[0]),"stm32h7pxx-dfp"),"*.pdsc").Single())!;
    var managed=Path.Combine(Path.GetFullPath(args[1]),"overlay-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(managed);
    foreach(var file in Directory.EnumerateFiles(bundled,"*",SearchOption.AllDirectories))
    {
        var to=Path.Combine(managed,Path.GetRelativePath(bundled,file));
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);File.Copy(file,to,overwrite:false);
    }
    var pdsc=Directory.GetFiles(managed,"*.pdsc").Single();
    var xml=System.Xml.Linq.XDocument.Load(pdsc);
    xml.Root!.Elements().Single(x=>x.Name.LocalName=="releases").Elements().First(x=>x.Name.LocalName=="release").SetAttributeValue("version","999.0.1");
    xml.Save(pdsc);
    var overlay=Stm32Hal2Catalog.OpenInstalled(Path.GetFullPath(args[0]),[managed])!;
    C(overlay.Entries.Count==catalog.Entries.Count,"one selectable row per actual device, not per installed version");
    var latest=overlay.Entries.Single(e=>e.ReferenceName==family.ReferenceName);
    C(latest.PackVersion=="999.0.1","new projects use the newer installed pack");
    var saved=overlay.ResolveEntry(family.Id)!;
    C(saved!=null && saved.PackVersion==family.PackVersion,"saved project still resolves exact original version");
    C(overlay.ResolveDescriptor(latest,"pinout")!.StartsWith(managed+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"new device resolves correct installed version files");
    C(overlay.ResolveDescriptor(saved!,"pinout")==catalog.ResolveDescriptor(family,"pinout"),"original saved device resolves original pack files");
    var noManaged=Stm32Hal2Catalog.OpenInstalled(Path.GetFullPath(args[0]),[])!;
    C(noManaged.ResolveEntry(latest.Id) is null && noManaged.Entries.Single(e=>e.ReferenceName==family.ReferenceName).Id==family.Id,"removing a pack restores defaults without reinterpreting saved IDs");
    // Simulate a separately installed exact copy of the official H7P pack.
    // A directory pointer passed here is already verified by the package manager.
    File.Copy(Directory.GetFiles(bundled,"*.pdsc").Single(),pdsc,true);
    var external=Stm32Hal2Catalog.OpenInstalled(Path.GetFullPath(args[0]),[],[managed])!;
    C(external.Entries.Count==383 && external.ResolveEntry(family.Id)!=null,"external pack is part of the same catalog, with no duplicate device rows");
    C(external.ResolveDescriptor(family,"pinout")!.StartsWith(managed+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"identical verified external descriptor is reused without copying");
    C(Directory.Exists(bundled)&&Directory.Exists(managed),"source and standalone fixture remain untouched");
    // Exercise the application's normal Discover() path against an external CMSIS
    // pack. No copying/installing by the app, no managed-package writes and no
    // treating the separate test-data override as the actual discovery mechanism.
    string cmsis=Path.Combine(Path.GetFullPath(args[1]),"cmsis-"+Guid.NewGuid().ToString("N"));
    string extPack=Path.Combine(cmsis,"STMicroelectronics",family.PackName,family.PackVersion);
    Directory.CreateDirectory(Path.GetDirectoryName(extPack)!);Directory.Move(managed,extPack);
    string? savedCmsis=Environment.GetEnvironmentVariable("CMSIS_PACK_ROOT"),
        savedOverride=Environment.GetEnvironmentVariable("SECUBEMX_HAL2_DFP_PATH");
    try
    {
        Environment.SetEnvironmentVariable("CMSIS_PACK_ROOT",cmsis);
        Environment.SetEnvironmentVariable("SECUBEMX_HAL2_DFP_PATH",null);
        var automatic=Stm32Hal2Catalog.Discover()!;
        C(automatic.Entries.Count==383,"app discovers an external exact pack automatically without duplicate devices");
        var path=automatic.ResolveDescriptor(family,"pinout")!;
        C(path.StartsWith(extPack+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"app reads H7P pinout from external CMSIS root without import");
        var document=Stm32Hal2PinConfiguration.Create(automatic,automatic.ResolveEntry(family.Id)!,family.OrderCodes[0],"NoTZ");
        C(document.Entry.Id==family.Id,"native configuration opens directly from external support pack");
    }
    finally
    {
        Environment.SetEnvironmentVariable("CMSIS_PACK_ROOT",savedCmsis);
        Environment.SetEnvironmentVariable("SECUBEMX_HAL2_DFP_PATH",savedOverride);
    }
    Console.WriteLine("PASS installed-pack routing: one unified list, verified versions stay pinned and uninstall restores bundled defaults.");
}
