using ESP32CubeMX.Core;
using System.Diagnostics;
if(args.Length!=2)throw new ArgumentException("DFP root and scratch root required.");
string src=Path.GetFullPath(args[0]),scratch=Path.Combine(Path.GetFullPath(args[1]),"discovery-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);Environment.SetEnvironmentVariable("SECUBEMX_HAL2_DFP_PATH",src);
int checks=0;void Check(bool b,string name){if(!b)throw new Exception(name);checks++;}
var sw=Stopwatch.StartNew();var mgr=new Stm32SupportPackageManager(Path.Combine(scratch,"empty-managed"));var actual=mgr.Snapshot().Where(r=>r.Installed&&r.Bundled&&Path.IsPathFullyQualified(r.Source)).ToArray();
foreach(var row in actual)Console.WriteLine($"{row.Kind}|{row.Family}|{row.Id}|{row.Version}|{row.Source}");
Console.WriteLine($"Actual installed rows: {actual.Length}; snapshot {sw.ElapsedMilliseconds} ms");
foreach(var row in actual.Where(r=>r.Kind=="Firmware"))
{
    sw.Restart();var roots=Stm32SupportPackageManager.GetExternalRoots("Firmware",row.Family);
    Console.WriteLine($"{row.Family} native roots: {roots.Count}, {sw.ElapsedMilliseconds} ms");
    Check(roots.Contains(row.Source,StringComparer.OrdinalIgnoreCase),"actual compatible firmware root");
}
var nativeDfp=Stm32SupportPackageManager.GetExternalRoots("DFP");
Check(!actual.Where(r=>r.Kind=="CMSIS DFP").Any(r=>nativeDfp.Contains(r.Source,StringComparer.OrdinalIgnoreCase)),
    "generic CMSIS DFPs not silently treated as native compatible data");
var root=Path.Combine(scratch,"custom-cmsis");var external=Path.Combine(root,"STMicroelectronics","stm32h7pxx_dfp","2.0.0");string from=Path.Combine(src,"stm32h7pxx-dfp");
foreach(string file in Directory.EnumerateFiles(from,"*",SearchOption.AllDirectories))
{var dest=Path.Combine(external,Path.GetRelativePath(from,file));Directory.CreateDirectory(Path.GetDirectoryName(dest)!);File.Copy(file,dest);}
var bad=Path.Combine(root,"Keil","STM32F4xx_DFP","99.0.0");Directory.CreateDirectory(bad);
File.WriteAllText(Path.Combine(bad,"Keil.STM32F4xx_DFP.pdsc"),"<package><vendor>Keil</vendor><name>STM32F4xx_DFP</name><releases><release version='99.0.0'/></releases></package>");
Environment.SetEnvironmentVariable("CMSIS_PACK_ROOT",root);
Check(Stm32SupportPackageManager.GetExternalRoots("DFP","STM32H7P").Contains(external,StringComparer.OrdinalIgnoreCase),"actual valid external DFP fixture usable");
var discovered=mgr.Snapshot();Check(!discovered.Any(r=>r.Version=="99.0.0"),"descriptor-only placeholder ignored");
Check(discovered.Single(r=>r.Id=="stm32h7pxx-dfp"&&r.Version=="2.0.0").Source==external,"same-version external path shown instead of bundled duplicate");
Check(discovered.GroupBy(r=>(r.Id,r.Version)).All(g=>g.Count()==1),"inventory versions deduplicated");
foreach(var row in actual.Where(r=>r.Kind is "Firmware" or "CMSIS DFP"))
{
    try{await mgr.UninstallAsync(row.Id,row.Version);throw new Exception("removed external package");}
    catch(InvalidDataException){checks++;}
    Check(Directory.Exists(row.Source),"external folder preserved");
}
Console.WriteLine($"PASS {checks} discovery assertions");
