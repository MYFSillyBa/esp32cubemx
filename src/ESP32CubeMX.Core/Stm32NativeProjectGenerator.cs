using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

/// <summary>Standalone, offline HAL generator. An IOC is input, not a command script.
/// Only configurations with an implemented hardware/SDK renderer can be emitted.</summary>
public static partial class Stm32NativeProjectGenerator
{
    private static readonly StringComparer Eq = StringComparer.OrdinalIgnoreCase;
    private static readonly UTF8Encoding Utf8 = new(false);
    private const string ManifestPath = ".secubemx-native/manifest.json";
    private sealed record Spec(string Reference, string Family, string Define, string Startup, string Cpu,
        string Flags, int FlashK, uint RamBase, int RamK);
    // Deliberately bounded target/linker profiles, not a guessed mapping for all chips.
    // SRAM excludes CCM/backup RAM; H7 uses the AXI SRAM bank, not DTCM.
    private static readonly Spec[] Devices =
    [
        new("STM32F103C8Tx","F1","STM32F103xB","stm32f103xb","Cortex-M3","-mcpu=cortex-m3 -mthumb",64,0x20000000,20),
        new("STM32F103RBTx","F1","STM32F103xB","stm32f103xb","Cortex-M3","-mcpu=cortex-m3 -mthumb",128,0x20000000,20),
        new("STM32F407VGTx","F4","STM32F407xx","stm32f407xx","Cortex-M4","-mcpu=cortex-m4 -mthumb -mfpu=fpv4-sp-d16 -mfloat-abi=hard",1024,0x20000000,128),
        new("STM32F407ZGTx","F4","STM32F407xx","stm32f407xx","Cortex-M4","-mcpu=cortex-m4 -mthumb -mfpu=fpv4-sp-d16 -mfloat-abi=hard",1024,0x20000000,128),
        new("STM32F407VETx","F4","STM32F407xx","stm32f407xx","Cortex-M4","-mcpu=cortex-m4 -mthumb -mfpu=fpv4-sp-d16 -mfloat-abi=hard",512,0x20000000,128),
        new("STM32H723VGTx","H7","STM32H723xx","stm32h723xx","Cortex-M7","-mcpu=cortex-m7 -mthumb -mfpu=fpv5-d16 -mfloat-abi=hard",1024,0x24000000,320),
        new("STM32H723ZGTx","H7","STM32H723xx","stm32h723xx","Cortex-M7","-mcpu=cortex-m7 -mthumb -mfpu=fpv5-d16 -mfloat-abi=hard",1024,0x24000000,320),
        new("STM32H743ZITx","H7","STM32H743xx","stm32h743xx","Cortex-M7","-mcpu=cortex-m7 -mthumb -mfpu=fpv5-d16 -mfloat-abi=hard",2048,0x24000000,512),
        new("STM32H743VITx","H7","STM32H743xx","stm32h743xx","Cortex-M7","-mcpu=cortex-m7 -mthumb -mfpu=fpv5-d16 -mfloat-abi=hard",2048,0x24000000,512),
        new("STM32G474RETx","G4","STM32G474xx","stm32g474xx","Cortex-M4","-mcpu=cortex-m4 -mthumb -mfpu=fpv4-sp-d16 -mfloat-abi=hard",512,0x20000000,128),
        new("STM32G071RBTx","G0","STM32G071xx","stm32g071xx","Cortex-M0+","-mcpu=cortex-m0plus -mthumb",128,0x20000000,36),
        new("STM32L476RGTx","L4","STM32L476xx","stm32l476xx","Cortex-M4","-mcpu=cortex-m4 -mthumb -mfpu=fpv4-sp-d16 -mfloat-abi=hard",1024,0x20000000,96)
    ];
    public static IReadOnlyList<string> SupportedReferenceNames => Devices.Select(s=>s.Reference).ToArray();

    public static Task<Stm32OfficialRun> GenerateAsync(Stm32OfficialDatabase db, Stm32OfficialProject project,
        string output, Action<string>? progress = null, CancellationToken cancellationToken = default)
        => Task.Run(() => Generate(db, project, output, progress, cancellationToken));

    private static Stm32OfficialRun Generate(Stm32OfficialDatabase db, Stm32OfficialProject project, string output,
        Action<string>? progress, CancellationToken token)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(db); ArgumentNullException.ThrowIfNull(project);
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(project.VerifiedIoc) ||
                !string.Equals(project.VerifiedFingerprint, Stm32OfficialProjectStore.Fingerprint(project), StringComparison.Ordinal))
                throw Bad("The IOC must be validated for the current revision by the native configuration engine before generation.");
            var device = db.LoadDevice(project.DeviceId);
            var spec = Devices.FirstOrDefault(s=>Eq.Equals(s.Reference,device.Entry.ReferenceName))
                ?? throw Bad($"No verified standalone generator profile for {device.Entry.ReferenceName}; no files were generated.");
            if (!Eq.Equals(project.ReferenceName, device.Entry.ReferenceName) ||
                !Stm32IocDocument.MatchesReference(Stm32IocDocument.Parse(project.VerifiedIoc),device.Entry.ReferenceName))
                throw Bad("The IOC device does not match the selected part.");
            if (project.TrustZoneMode is not null || !string.IsNullOrWhiteSpace(project.ContextProjectName))
                throw Bad("Secure/multi-context projects do not have a standalone generator profile.");
            if (project.Toolchain is not ("CMake" or "MDK-ARM"))
                throw Bad("This native generator emits CMake/GCC or Keil MDK-ARM; this toolchain is not implemented.");
            if (project.Toolchain=="CMake" && !Eq.Equals(project.Compiler,"GCC"))
                throw Bad("CMake native generation currently supports GCC, not ST Arm Clang.");
            if (project.LibraryCopyMode is not ("copy only" or "copy as reference"))
                throw Bad("Native generation supports copy only (used HAL modules) or copy as reference, not copy all.");
            if (project.Actions.Any(a=>a.Kind is Stm32OfficialActionKind.Driver or Stm32OfficialActionKind.PackEnable or
                Stm32OfficialActionKind.Context or Stm32OfficialActionKind.ContextProject or Stm32OfficialActionKind.UserConstant
                or Stm32OfficialActionKind.DmaAdd or Stm32OfficialActionKind.DmaFlow or Stm32OfficialActionKind.DmaParameter or
                Stm32OfficialActionKind.NvicFreeRtos or Stm32OfficialActionKind.NvicHandler))
                throw Bad("Native generator cannot emit this driver, pack, context, custom constant, DMA or interrupt customization.");
            var ioc = Stm32IocDocument.Parse(project.VerifiedIoc);
            if(IsModern(spec))CheckModernScope(spec,project,ioc);
            CheckUnsupportedIoc(ioc);
            var sdk = FindSdk(spec, project.FirmwarePath);
            var name = Stm32ProjectGenerator.SafeName(project.Name);
            if (name.Length>96 || !Regex.IsMatch(name,@"^[A-Za-z_][A-Za-z0-9_]*$"))
                throw Bad("Use an ASCII C identifier for the generated project name.");
            progress?.Invoke("Preparing native HAL sources and build files...");
            var generated = new Dictionary<string,byte[]>(Eq);
            void Text(string path,string data)=>generated.Add(path,Utf8.GetBytes(data));
            var model = ReadModel(spec, device, ioc, project.VerifiedIoc);
            if(model.F1NoDebug && project.ConfirmedPeripheralModes is not null && project.ConfirmedPeripheralModes.TryGetValue("SYS",out var sysModes) &&
                sysModes.Any(m=>m is not ("No_Debug" or "SysTick")))
                throw Bad("F1 SYS No Debug conflicts with another confirmed SYS mode.");
            var coreIp = new HashSet<string>(["RCC","PWR","SYS","NVIC","DEBUG","GPIO"],Eq);
            foreach (var mode in project.ConfirmedPeripheralModes ?? new(Eq))
                if ((mode.Value?.Length??0)>0 && !coreIp.Contains(mode.Key) && !model.Uarts.Any(u=>Eq.Equals(u.Instance,mode.Key)) && !model.Buses.Any(b=>Eq.Equals(b.Instance,mode.Key))
                    && !(spec.Family=="H7"&&mode.Key=="MEMORYMAP"&&mode.Value!.SequenceEqual(new[]{"CurAppReg"},StringComparer.Ordinal)
                        && Read(ioc,"VP_MEMORYMAP_VS_MEMORYMAP.Mode")=="CurAppReg"))
                    throw Bad($"Confirmed mode on '{mode.Key}' is not implemented by native generation.");
            foreach (var mode in project.ConfirmedPeripheralModes ?? new(Eq))
            {
                if(model.Uarts.Any(u=>Eq.Equals(u.Instance,mode.Key)) && (mode.Value??[]).Any(v=>v!="Asynchronous"))
                    throw Bad($"Unsupported confirmed UART mode on '{mode.Key}'.");
                var bus=model.Buses.FirstOrDefault(b=>Eq.Equals(b.Instance,mode.Key));
                if(bus is not null && (mode.Value??[]).Any(v=>v!=(bus.Kind=="SPI"?"Full_Duplex_Master":"I2C")))
                    throw Bad($"Unsupported confirmed {bus.Kind} mode on '{mode.Key}'.");
            }
            var sourceFiles = new List<string>();
            void Source(string path,string data){Text(path,data);sourceFiles.Add(path);}
            foreach (var pair in RenderHal(spec, model, name, project.SplitPeripheralFiles))
            {
                if (pair.Key.EndsWith(".c",StringComparison.Ordinal)) Source(pair.Key,pair.Value);
                else Text(pair.Key,pair.Value);
            }
            var prefix = Prefix(spec);
            var sdkLayout = GetSdkLayout(spec,sdk);
            Text($"Core/Inc/{prefix}_hal_conf.h",RenderHalConf(sdkLayout, spec, model));
            var halSources = SourceNames(sdkLayout, spec, model.Modules);
            bool reference = project.LibraryCopyMode=="copy as reference";
            string sdkFile(string relative)
            {
                var safe = SafePath(sdk,relative); RefuseReparse(safe);
                if (!File.Exists(safe)) throw Bad($"Missing SDK file '{relative}'.");
                if (reference) return safe.Replace('\\','/');
                if (!generated.ContainsKey(relative))generated.Add(relative,File.ReadAllBytes(safe));
                return relative;
            }
            string devFolder = sdkLayout.DeviceRelative;
            string halFolder = sdkLayout.HalRelative;
            string cmsis = sdkLayout.CmsisRelative;
            var includes=new[]{ "Core/Inc", $"{halFolder}/Inc", $"{cmsis}/Include", $"{devFolder}/Include" };
            if (reference)
                includes=includes.Select(p=>p=="Core/Inc"?p:SafePath(sdk,p).Replace('\\','/')).ToArray();
            else
            {
                // Keep license notices and original headers intact; copy selected sources only.
                foreach (var rel in new[]{ $"{halFolder}/Inc", $"{cmsis}/Include", $"{devFolder}/Include" })
                    foreach (var file in Directory.EnumerateFiles(SafePath(sdk,rel),"*",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint}))
                    {
                        token.ThrowIfCancellationRequested();
                        var path=Path.GetRelativePath(sdk,file).Replace('\\','/');
                        if (path.EndsWith(".h",StringComparison.OrdinalIgnoreCase) || path.EndsWith(".txt",StringComparison.OrdinalIgnoreCase)
                            || path.EndsWith(".md",StringComparison.OrdinalIgnoreCase)) sdkFile(path);
                    }
                foreach (var rel in new[]{halFolder,cmsis,devFolder})
                    foreach(var license in Directory.EnumerateFiles(SafePath(sdk,rel),"LICENSE*",SearchOption.TopDirectoryOnly))
                        sdkFile(Path.GetRelativePath(sdk,license).Replace('\\','/'));
            }
            var system = $"{devFolder}/Source/Templates/system_{prefix}.c";
            if(spec.Family=="H7" && File.Exists(SafePath(sdk,$"{devFolder}/Source/Templates/system_{prefix}_singlecore.c")))
                system=$"{devFolder}/Source/Templates/system_{prefix}_singlecore.c";
            var systemFile = sdkFile(system);
            string startup = sdkFile($"{devFolder}/Source/Templates/{(project.Toolchain=="CMake"?"gcc":"arm")}/startup_{spec.Startup}.s");
            sourceFiles.Add(systemFile);
            sourceFiles.AddRange(halSources.Select(sdkFile));
            sourceFiles.Add(startup);
            if (project.Toolchain=="CMake")
            {
                Text("CMakeLists.txt",RenderCMakeNative(spec,name,sourceFiles,includes));
                Text("cmake/gcc-arm-none-eabi.cmake",NativeToolchain);
                Text("memory.ld",RenderLinker(spec));
            }
            else Text(name+".uvprojx",RenderKeilNative(spec,name,sourceFiles,includes,model));
            Text(name+".ioc",project.VerifiedIoc);
            Text(name+".stmx",JsonSerializer.Serialize(project,new JsonSerializerOptions{
                WriteIndented=true,Converters={new JsonStringEnumConverter()}
            }));
            Text("README.md",RenderNativeReadme(spec, project, name, model, sdk));
            token.ThrowIfCancellationRequested();
            progress?.Invoke("Checking generated files and user-code protection...");
            ApplySafe(output,generated,token);
            return new(true,project.VerifiedIoc,
                $"SECubemx native HAL generation: {spec.Reference}, {project.Toolchain}; {generated.Count} managed files. No STM32CubeMX/Java process used."+(model.F1NoDebug?" Warning: SYS No Debug disables JTAG/SWD in the generated firmware; select Serial Wire to retain debugging.":""),[],Path.GetFullPath(output));
        }
        catch (OperationCanceledException)
        { return new(false,"","",["Native generation cancelled."]); }
        catch (Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or JsonException)
        { return new(false,"","",[ex.Message]); }
    }

    private static InvalidDataException Bad(string message)=>new(message);
    private static string Prefix(Spec spec)=>"stm32"+spec.Family.ToLowerInvariant()+"xx";
    private static void CheckUnsupportedIoc(IReadOnlyDictionary<string,string> values)
    {
        if (values.Any(p=>(p.Key.StartsWith("Dma.",StringComparison.OrdinalIgnoreCase) &&
                (p.Key.Contains("Request",StringComparison.OrdinalIgnoreCase)||p.Key.Contains("Instance",StringComparison.OrdinalIgnoreCase)) &&
                !string.IsNullOrWhiteSpace(p.Value)) ||
                (p.Key.StartsWith("Mcu.ThirdParty",StringComparison.OrdinalIgnoreCase) && p.Value is not ("" or "0"))))
            throw Bad("DMA/third-party components are not implemented by this native HAL renderer.");
        var coreIrqs=new HashSet<string>(["NonMaskableInt","HardFault","MemoryManagement","BusFault","UsageFault","SVCall","DebugMonitor","PendSV","SysTick"],Eq);
        foreach(var (k,v) in values.Where(p=>p.Key.StartsWith("NVIC.",StringComparison.OrdinalIgnoreCase) && p.Key.EndsWith("_IRQn",StringComparison.OrdinalIgnoreCase)))
            if(!coreIrqs.Contains(k[5..^5]) && v.StartsWith("true:",StringComparison.OrdinalIgnoreCase))
                throw Bad($"Native generator does not yet emit enabled IRQ '{k}'.");
        var group=Read(values,"NVIC.PriorityGroup");
        if(group is not (null or "" or "NVIC_PRIORITYGROUP_4")) throw Bad("Non-default NVIC priority grouping is unsupported.");
    }

    private static string? Read(IReadOnlyDictionary<string,string> v,params string[] keys)
    {
        foreach(var key in keys)
        {
            var x=Stm32IocDocument.GetValue(v,key);
            if(!string.IsNullOrWhiteSpace(x))return x.Trim();
        }
        return null;
    }
    private static int ReadInt(IReadOnlyDictionary<string,string> v,int min,int max,int fallback,params string[] keys)
    {
        var text=Read(v,keys);
        if(text is null) return fallback;
        if(!int.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out int n)||n<min||n>max)
            throw Bad($"Unsupported numeric value '{text}' for {keys[0]}.");
        return n;
    }
    private static bool IsOn(string? value)=>value is "1" or "true" or "True" or "ENABLE" or "Enabled";
    private static string Pick(string? value,string fallback,params string[] allowed)
    {
        if (value is null)return fallback;
        if (!allowed.Contains(value,StringComparer.Ordinal))throw Bad($"Unsupported configuration value '{value}'.");
        return value;
    }

    private sealed record SdkLayout(string Root,string CmsisRelative,string DeviceRelative,string HalRelative);
    private static SdkLayout GetSdkLayout(Spec spec,string sdk)
        =>new(sdk,"Drivers/CMSIS",$"Drivers/CMSIS/Device/ST/STM32{spec.Family}xx",$"Drivers/STM32{spec.Family}xx_HAL_Driver");
    private static bool IsSdk(Spec spec,string path)
    {
        if(!Directory.Exists(path))return false;
        var l=GetSdkLayout(spec,path);
        return File.Exists(Path.Combine(path,l.HalRelative,"Inc",Prefix(spec)+"_hal_conf_template.h"))
            && File.Exists(Path.Combine(path,l.DeviceRelative,"Include",Prefix(spec)+".h"))
            && File.Exists(Path.Combine(path,l.DeviceRelative,"Source/Templates/gcc","startup_"+spec.Startup+".s"))
            && File.Exists(Path.Combine(path,l.CmsisRelative,"Include","core_cm"+(spec.Family switch {"F1"=>"3","F4" or "G4" or "L4"=>"4","G0"=>"0plus",_=>"7"})+".h"));
    }
    private static string FindSdk(Spec spec,string explicitPath)
    {
        if(!string.IsNullOrWhiteSpace(explicitPath))
        {
            string p=Path.GetFullPath(explicitPath);
            if(IsSdk(spec,p))return p;
            if(Directory.Exists(p))
            {
                var child=PickSdk(spec,p);
                if(child is not null)return child;
            }
            throw Bad($"The specified STM32Cube{spec.Family} firmware path is not a matching complete SDK.");
        }
        foreach(var env in new[]{$"STM32_CUBE_{spec.Family}_PATH",$"STM32CUBE{spec.Family}_PATH"})
        {
            var path=Environment.GetEnvironmentVariable(env);
            if(!string.IsNullOrWhiteSpace(path) && IsSdk(spec,path))return Path.GetFullPath(path);
        }
        foreach(var managed in Stm32SupportPackageManager.GetManagedRoots("Firmware","STM32"+spec.Family))
            if(IsSdk(spec,managed))return managed;
        foreach(var external in Stm32SupportPackageManager.GetExternalRoots("Firmware","STM32"+spec.Family))
            if(IsSdk(spec,external))return external;
        foreach(var root in new[]{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"STM32Cube","Repository"),
                                  @"C:\STM32Cube_FW",@"D:\STM32Cube_FW"})
        {
            var found=PickSdk(spec,root);
            if(found is not null)return found;
        }
        throw Bad($"A local STM32Cube{spec.Family} firmware SDK is required for native generation. No download or Java fallback was attempted.");
    }
    private static string? PickSdk(Spec s,string root)
    {
        if(!Directory.Exists(root))return null;
        return Directory.EnumerateDirectories(root,$"STM32Cube_FW_{s.Family}_*").Where(p=>IsSdk(s,p))
            .OrderByDescending(p=>Version.TryParse(Path.GetFileName(p).Split("_V").Last(),out var v)?v:new Version(0,0))
            .FirstOrDefault();
    }
    private static IReadOnlyList<string> SourceNames(SdkLayout sdk,Spec spec,IReadOnlySet<string> modules)
    {
        var p=Prefix(spec);var list=new List<string>{$"{sdk.HalRelative}/Src/{p}_hal.c"};
        foreach(var module in modules.Where(m=>m!="HAL").OrderBy(m=>m,StringComparer.Ordinal))
        {
            string n=module.ToLowerInvariant();
            string main=$"{sdk.HalRelative}/Src/{p}_hal_{n}.c";
            if(!File.Exists(SafePath(sdk.Root,main)))throw Bad($"Missing HAL module source: {main}.");
            list.Add(main);
            string extra=$"{sdk.HalRelative}/Src/{p}_hal_{n}_ex.c";
            if(File.Exists(SafePath(sdk.Root,extra)))list.Add(extra);
        }
        return list;
    }

    private sealed class NativeManifest
    {
        public int Schema { get; set; }=1;
        public Dictionary<string,string> Files { get; set; }=new(Eq);
    }
    private sealed record WriteEntry(string Path,byte[]? Before,byte[] After);
    private static string SafePath(string root,string relative)
    {
        if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative)||relative.Split('/','\\').Any(x=>x is "" or "." or ".."))
            throw Bad($"Invalid generated relative path '{relative}'.");
        string p=Path.GetFullPath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
        if(!p.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw Bad("Generated path escaped output.");
        return p;
    }
    private static void RefuseReparse(string path)
    {
        string? p=Path.GetFullPath(path);
        while(p is not null)
        {
            if((Directory.Exists(p)||File.Exists(p)) && (File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                throw Bad($"Refusing to traverse a symbolic link or junction at '{p}'.");
            p=Path.GetDirectoryName(p);
        }
    }
    private static string Digest(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
    private static bool ManagedUserCode(string relative)=>relative.StartsWith("Core/",StringComparison.OrdinalIgnoreCase)&&
        (relative.EndsWith(".c",StringComparison.OrdinalIgnoreCase)||relative.EndsWith(".h",StringComparison.OrdinalIgnoreCase));
    private static string ManagedHash(string relative,byte[] data)
        => ManagedUserCode(relative)?Digest(Utf8.GetBytes(new UserCodeMerger(Utf8.GetString(data)).Skeleton)):Digest(data);
    private static byte[]? ReadIfExists(string path)=>File.Exists(path)?File.ReadAllBytes(path):null;
    private static bool Same(byte[]? a,byte[]? b)=>a is null?b is null:b is not null&&a.AsSpan().SequenceEqual(b);
    private static void WriteAtomic(string path,byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);RefuseReparse(path);
        string tmp=path+".secubemx-"+Guid.NewGuid().ToString("N");
        try { File.WriteAllBytes(tmp,data);File.Move(tmp,path,true); }
        finally { if(File.Exists(tmp))File.Delete(tmp); }
    }
    internal static void ApplySafe(string output,Dictionary<string,byte[]> generated,CancellationToken token)
    {
        if(string.IsNullOrWhiteSpace(output))throw Bad("Output directory is required.");
        string root=Path.GetFullPath(output);
        RefuseReparse(root);
        string manifestPath=SafePath(root,ManifestPath);
        RefuseReparse(manifestPath);
        var manifestBytes=ReadIfExists(manifestPath);
        var old=manifestBytes is null?new NativeManifest():
            JsonSerializer.Deserialize<NativeManifest>(manifestBytes)??throw Bad("Invalid native generation manifest.");
        if(old.Schema!=1||old.Files is null)throw Bad("Unsupported native generation manifest.");
        if(old.Files.Keys.Any(k=>!generated.ContainsKey(k)))
            throw Bad("The generated file set changed; choose a new output directory to preserve old files and USER CODE.");
        var next=new NativeManifest();
        var plan=new List<WriteEntry>();
        foreach(var (relative,data) in generated)
        {
            token.ThrowIfCancellationRequested();
            string path=SafePath(root,relative);
            RefuseReparse(path);
            if(Directory.Exists(path))throw Bad($"Generated file conflicts with directory '{relative}'.");
            byte[]? previous=ReadIfExists(path);
            byte[] content=data;
            if(previous is not null)
            {
                if(!old.Files.TryGetValue(relative,out var hash))
                    throw Bad($"Refusing to overwrite unmanaged '{relative}'. Generate to a new directory.");
                if(!Eq.Equals(hash,ManagedHash(relative,previous)))
                    throw Bad($"Managed file '{relative}' was modified outside protected USER CODE; refusing to overwrite.");
                if(ManagedUserCode(relative))
                {
                    var fresh=new UserCodeMerger(Utf8.GetString(data));
                    var prev=new UserCodeMerger(Utf8.GetString(previous));
                    content=Utf8.GetBytes(fresh.Merge(prev));
                }
            }
            next.Files.Add(relative,ManagedHash(relative,content));
            if(!Same(previous,content))plan.Add(new(path,previous,content));
        }
        var nextJson=JsonSerializer.SerializeToUtf8Bytes(next,new JsonSerializerOptions{WriteIndented=true});
        if(!Same(manifestBytes,nextJson))plan.Add(new(manifestPath,manifestBytes,nextJson));
        // The complete plan is validated before the first write. Keep in-memory backups
        // (including the old manifest and IOC). On failure restore only our own writes.
        var written=new List<WriteEntry>();
        try
        {
            foreach(var entry in plan)
            {
                token.ThrowIfCancellationRequested();RefuseReparse(entry.Path);
                if(!Same(ReadIfExists(entry.Path),entry.Before))throw Bad("An output file changed while preparing generation.");
                WriteAtomic(entry.Path,entry.After);written.Add(entry);
            }
        }
        catch
        {
            foreach(var entry in written.AsEnumerable().Reverse())
            {
                try
                {
                    if(!Same(ReadIfExists(entry.Path),entry.After))continue;
                    if(entry.Before is null)File.Delete(entry.Path);else WriteAtomic(entry.Path,entry.Before);
                }
                catch(IOException){ /* do not hide the original failure */ }
                catch(UnauthorizedAccessException){ }
            }
            throw;
        }
    }
}
