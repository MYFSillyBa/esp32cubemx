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
