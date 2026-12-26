using ESP32CubeMX.Core;
using System.IO.Compression;
using System.Security.Cryptography;
if(args.Length<2)throw new ArgumentException("data root; scratch root; optional online");
string descriptors=Path.GetFullPath(args[0]);Environment.SetEnvironmentVariable("SECUBEMX_HAL2_DFP_PATH",descriptors);
string root=Path.Combine(Path.GetFullPath(args[1]),"pack-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
string repo=Path.Combine(root,"managed");Environment.SetEnvironmentVariable("SECUBEMX_SUPPORT_PACKAGES_PATH",repo);
var manager=new Stm32SupportPackageManager(repo);int assertions=0;
void Check(bool cond,string name){if(!cond)throw new Exception(name);assertions++;}
async Task Reject(Func<Task> action,string name){try{await action();}catch(Exception ex) when(ex is InvalidDataException or IOException or OperationCanceledException){assertions++;Console.WriteLine(name+": "+ex.GetType().Name);return;}throw new Exception(name+" accepted");}
var snap=await manager.RefreshAsync();
var refreshed=manager.Snapshot();
Check(snap.Select(x=>x.State).SequenceEqual(refreshed.Select(x=>x.State)),"online probes survive reload");
Check(snap.Count(x=>x.Kind=="DFP"&&x.Installed&&x.Bundled)==3,"bundled descriptors");
Check(snap.Any(x=>x.Family=="STM32F4"&&x.Kind=="Firmware"&&x.Available),"official firmware inventory");
string original=Path.Combine(descriptors,"stm32c5xx-dfp");var pdsc=Directory.GetFiles(original,"*.pdsc").Single();string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pdsc)));
string zip=Path.Combine(root,"dfp.zip");ZipFile.CreateFromDirectory(original,zip,CompressionLevel.Fastest,false);
await manager.ImportFileAsync(zip);
var row=manager.Snapshot().Single(x=>x.Id=="stm32c5xx-dfp"&&x.Version=="2.2.0");
Check(row.Installed&&!row.Bundled&&row.Notes.Contains("SHA256="),"managed installed receipt");
string managed=manager.GetInstalledRoot(row.Id,row.Version)!;
Check(Directory.Exists(managed)&&Stm32SupportPackageManager.GetManagedRoots("DFP","STM32C5").Contains(managed),"managed discover");
Check(Stm32Hal2Catalog.Open(managed).Entries.Count==178,"managed exact DFP usable");
await Reject(()=>manager.ImportFileAsync(zip),"duplicate does not change managed package");
var malicious=Path.Combine(root,"bad.zip");using(var arc=ZipFile.Open(malicious,ZipArchiveMode.Create)){using var w=new StreamWriter(arc.CreateEntry("../outside.txt").Open());w.Write("bad");}
await Reject(()=>manager.ImportFileAsync(malicious),"path escape blocked");
Check(!File.Exists(Path.Combine(repo,"outside.txt"))&&!File.Exists(Path.Combine(root,"outside.txt")),"no escaped file");
var duplicate=Path.Combine(root,"dupe.zip");
using(var arc=ZipFile.Open(duplicate,ZipArchiveMode.Create)){using(var writer=new StreamWriter(arc.CreateEntry("data/x.txt").Open()))writer.Write("1");using(var writer=new StreamWriter(arc.CreateEntry("data/X.txt").Open()))writer.Write("2");}
await Reject(()=>manager.ImportFileAsync(duplicate),"duplicate case-insensitive path rejected");
var reserved=Path.Combine(root,"device.zip");using(var arc=ZipFile.Open(reserved,ZipArchiveMode.Create)){using var writer=new StreamWriter(arc.CreateEntry("CON .txt").Open());writer.Write("bad");}
await Reject(()=>manager.ImportFileAsync(reserved),"Windows device path rejected");
var broken=Path.Combine(root,"broken.zip");File.WriteAllText(broken,"not a zip");
await Reject(()=>manager.ImportFileAsync(broken),"invalid ZIP rejected");
var tampered=Path.Combine(root,"tampered.zip");File.Copy(zip,tampered);
using(var arc=ZipFile.Open(tampered,ZipArchiveMode.Update)){var e=arc.Entries.First(x=>x.Name.EndsWith("_pinout.json"));using var w=new StreamWriter(e.Open());w.BaseStream.SetLength(0);w.Write("{}");}
await Reject(()=>manager.ImportFileAsync(tampered),"tampered actual descriptor hash rejected");
using(var ct=new CancellationTokenSource()){ct.Cancel();await Reject(()=>manager.ImportFileAsync(zip,cancellationToken:ct.Token),"pre-cancelled import");}
await Reject(()=>manager.ImportUrlAsync("http://localhost/evil.zip"),"untrusted URL");
await Reject(()=>manager.UninstallAsync("..","2.2.0"),"unsafe deletion identity");
await manager.UninstallAsync(row.Id,row.Version);
Check(manager.GetInstalledRoot(row.Id,row.Version)==null,"managed removed");
Check(manager.Snapshot().Single(x=>x.Id==row.Id&&x.Version==row.Version).Bundled,"bundled fallback");
Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pdsc)))==hash,"built-in preserved");
await Reject(()=>manager.UninstallAsync(row.Id,row.Version),"built-in cannot be removed");
Check(!Directory.EnumerateDirectories(repo).Any(x=>Path.GetFileName(x).StartsWith("stage-")),"staging cleaned");
if(args.Length==3)
{
    var fw=manager.Snapshot().Where(x=>x.Id=="STM32Cube_FW_F0"&&x.Version=="1.0.0").First();
    Console.WriteLine("Online install "+fw.Source);
    await manager.InstallAsync(fw,new Progress<Stm32SupportPackageProgress>(x=>{if(x.BytesReceived==x.TotalBytes)Console.WriteLine(x.Message);}));
    var r=manager.GetInstalledRoot(fw.Id,fw.Version)!;
    Check(Directory.Exists(Path.Combine(r,"Drivers"))&&Stm32SupportPackageManager.GetManagedRoots("Firmware","STM32F0").Contains(r),"online full SDK discover");
    await manager.UninstallAsync(fw.Id,fw.Version);Check(manager.GetInstalledRoot(fw.Id,fw.Version)==null,"SDK uninstall");
}
Console.WriteLine($"PASS {assertions} package manager assertions; scratch {root}");
