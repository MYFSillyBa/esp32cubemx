using System.Text.Json;
using System.Text.Json.Nodes;

namespace ESP32CubeMX.Core;

public sealed record AiProjectResult(bool Ok,string Message,object? Data=null,ProjectConfig? ChangedProject=null)
{
    public string ToToolOutput()=>JsonSerializer.Serialize(new{ok=Ok,message=Message,data=Data},AiToolCatalog.Json);
}

/// <summary>Allowlisted project operations used by the AI assistant. Changes are made on a copy and validated before commit.</summary>
public static class AiProjectTools
{
    public static AiProjectResult Execute(string name,string arguments,ProjectConfig? current)
    {
        try
        {
            var args=JsonNode.Parse(arguments,new JsonNodeOptions{PropertyNameCaseInsensitive=true}) as JsonObject??throw new ArgumentException("工具参数必须是 JSON 对象。");
            return name switch
            {
                "get_catalog"=>Catalog(args),
                "get_project"=>current is null?new(true,"尚未打开工程。",new{hasProject=false}):new(true,"当前工程配置。",Describe(current)),
                "inspect_hardware"=>Inspect(args,current),
                "search_datasheet"=>current is null?new(false,"请先打开工程。"):SearchManual(args,current),
                "analyze_timing"=>current is null?new(false,"请先打开工程。"):new(true,"任务时序分析完成。",RtosTiming.Analyze(current)),
                "simulate_firmware"=>current is null?new(false,"请先打开工程。"):SimulateFirmware(current),
                "preview_migration"=>current is null?new(false,"请先打开工程。"):PreviewMigration(args,current),
                "create_project"=>Create(args),
                "apply_configuration"=>current is null?new(false,"请先创建或打开工程。\n") : Apply(args,current),
                _=>new(false,$"不支持工具 {name}。")
            };
        }
        catch(Exception error) when(error is JsonException or ArgumentException or InvalidOperationException or IOException or FormatException or OverflowException)
        {
            return new(false,error.Message);
        }
    }

    private static AiProjectResult SearchManual(JsonObject args,ProjectConfig project)
    {
        Keys(args,["query","part"]);string query=RequiredText(args,"query");string? part=Text(args,"part");
        var excerpts=project.Datasheets.Where(d=>part is null||d.Part.Contains(part,StringComparison.OrdinalIgnoreCase))
            .SelectMany(d=>DatasheetLibrary.Search(d,query,limit:6)).OrderByDescending(e=>e.Score).Take(12).ToArray();
        return new(true,"手册检索完成。",excerpts);
    }

    private static AiProjectResult SimulateFirmware(ProjectConfig project)
    {
        var report=FirmwareSimulation.Run(project);
        return new(report.Passed,$"仿真 {report.Scenarios.Count(s=>s.Passed)}/{report.Scenarios.Count} 通过。",new{report.HasUnsimulatedExtension,scenarios=report.Scenarios.Select(s=>new{s.Name,s.Passed,s.Assertions,s.Jobs,s.Detail})});
    }
    private static AiProjectResult PreviewMigration(JsonObject args,ProjectConfig project)
    {
        Keys(args,["target","packageId","sdkPath"]);
        string target=RequiredText(args,"target");
        if(target.Equals(Stm32Migration.Target,StringComparison.OrdinalIgnoreCase))
            return new(true,"STM32 迁移预览完成。",Stm32Migration.Plan(project));
        target=Target(target);var package=Package(target,RequiredText(args,"packageId"));
        var plan=EspMigration.Plan(project,target,package.Id,Text(args,"sdkPath")??project.SdkPath);
        return new(true,"ESP 迁移预览完成。",new{plan.Ready,plan.Mappings,plan.Diagnostics});
    }

    private static string? Text(JsonObject obj,string key)=>obj[key]?.GetValue<string>();
    private static string RequiredText(JsonObject obj,string key)=>Text(obj,key) is {Length:>0} value?value:throw new ArgumentException($"缺少 {key} 参数。");
    private static bool Flag(JsonObject obj,string key,bool fallback=false)=>obj[key]?.GetValue<bool>()??fallback;
    private static string Target(string value)=>ChipCatalog.All.FirstOrDefault(c=>c.Target.Equals(value.Replace("-","").Replace(" ",""),StringComparison.OrdinalIgnoreCase))?.Target??throw new ArgumentException($"未知芯片 {value}，请查询芯片目录。");

    private static DevicePackage Package(string target,string? value)
    {
        var packages=PackageCatalog.ForTarget(target);
        return string.IsNullOrWhiteSpace(value)?packages.First():packages.FirstOrDefault(p=>p.Id.Equals(value,StringComparison.OrdinalIgnoreCase)||p.Name.Equals(value,StringComparison.OrdinalIgnoreCase))??throw new ArgumentException($"{target} 没有该封装 {value}。");
    }

    private static void Keys(JsonObject input,IEnumerable<string> allowed)
    {
        foreach(string key in input.Select(pair=>pair.Key))if(!allowed.Contains(key,StringComparer.OrdinalIgnoreCase))throw new ArgumentException($"不支持参数 {key}。");
    }

    private static object PackageInfo(DevicePackage p)=>new{p.Id,p.Name,p.PackageType,p.HasVerifiedPinout,p.IntegratedFlashMb,p.IntegratedPsramMb,p.OctalMemoryRequired,p.Geometry.WidthMm,p.Geometry.HeightMm,Pads=p.Pins.Count};

    private static AiProjectResult Catalog(JsonObject args)
    {
        Keys(args,["target"]);
        string? requested=Text(args,"target");
        string? target=string.IsNullOrWhiteSpace(requested)?null:Target(requested);
        var chips=ChipCatalog.All.Where(c=>target is null||c.Target==target).Select(chip=>new{chip.Target,chip.Name,chip.Description,chip.CpuFrequenciesMHz,chip.CoreCount,chip.Wifi,chip.Bluetooth,PlatformIO=ProjectFrameworks.SupportsPlatformIO(chip.Target),Packages=target is null?null:PackageCatalog.ForTarget(chip.Target).Select(PackageInfo).ToArray()}).ToArray();
        var sdks=SdkRunner.DiscoverAll().Select(s=>new{s.Path,s.Version,SupportedTargets=IdfVersionSupport.SupportedTargets(s.Version)}).ToArray();
        return new(true,"芯片目录及本机 SDK。",new{chips,sdks,frameworks=new[]{ProjectFrameworks.EspIdf,ProjectFrameworks.PlatformIO}});
    }

    private static ProjectConfig NewConfig(string target,DevicePackage package,string framework,string? sdk,string? name)
    {
        var chip=ChipCatalog.Get(target);
        if(!ProjectFrameworks.IsKnown(framework))throw new ArgumentException("开发框架应为 ESP-IDF 或 PlatformIO。");
        if(framework==ProjectFrameworks.PlatformIO&&!ProjectFrameworks.SupportsPlatformIO(target))throw new ArgumentException("当前芯片没有 PlatformIO 开发板适配，请选择 ESP-IDF。");
        if(framework==ProjectFrameworks.EspIdf)
        {
            sdk??=SdkRunner.DiscoverAll().FirstOrDefault(s=>IdfVersionSupport.SupportsTarget(s.Version,target))?.Path;
            if(target is not ("esp32h4" or "esp32h21")&&(sdk is null||!IdfVersionSupport.SupportsTarget(SdkRunner.ReadVersion(sdk),target)))throw new ArgumentException("没有选择支持该芯片的 ESP-IDF SDK，请查询 SDK 目录或打开安装 SDK 页面。");
        }
        else sdk="";
        return new ProjectConfig{Name=name??"MyESP32Project",Target=target,PackageId=package.Id,Framework=framework,SdkPath=sdk??"",CpuFrequencyMHz=chip.CpuFrequenciesMHz.Max(),FlashSizeMb=package.IntegratedFlashMb>0?package.IntegratedFlashMb:4,EnablePsram=package.IntegratedPsramMb>0,OctalMemory=package.OctalMemoryRequired,Power=new(){MinimumMHz=chip.CpuFrequenciesMHz.Min()}};
    }

    private static AiProjectResult Create(JsonObject args)
    {
        Keys(args,["target","packageId","framework","sdkPath","name"]);
        string target=Target(RequiredText(args,"target"));var package=Package(target,RequiredText(args,"packageId"));
        var project=NewConfig(target,package,Text(args,"framework")??ProjectFrameworks.EspIdf,Text(args,"sdkPath"),Text(args,"name"));
        var errors=ConfigValidator.Validate(project).Where(d=>d.Severity=="错误").ToArray();
        if(errors.Length>0&&package.HasVerifiedPinout)return new(false,"工程基本配置不合法。",errors);
        if(!System.Text.RegularExpressions.Regex.IsMatch(project.Name,@"^[A-Za-z][A-Za-z0-9_\-]{0,63}$"))return new(false,"工程名应以英文字母开头，只含字母、数字、_ 或 -。");
        return new(true,$"已创建 {package.Name} 工程。",Describe(project),project);
    }

    private static AiProjectResult Inspect(JsonObject args,ProjectConfig? current)
    {
        Keys(args,["target","packageId","kind","pin","signal","kconfigQuery"]);
        string target=Target(Text(args,"target")??current?.Target??throw new ArgumentException("请先提供目标芯片。"));
        var package=Package(target,Text(args,"packageId")??(current?.Target==target?current.PackageId:null));
        var chip=ChipCatalog.Get(target);
        var context=current?.Target==target&&PackageCatalog.ForProject(current).Id==package.Id?current:new ProjectConfig{Target=target,PackageId=package.Id,CpuFrequencyMHz=chip.CpuFrequenciesMHz.Max(),SdkPath=SdkRunner.DiscoverAll().FirstOrDefault(s=>IdfVersionSupport.SupportsTarget(s.Version,target))?.Path??"",EnablePsram=package.IntegratedPsramMb>0,OctalMemory=package.OctalMemoryRequired};
        IdfVersionSupport.TryResolve(context,out var profile,out _);
        string? kind=Text(args,"kind");
        int? gpio=args["pin"]?.GetValue<int>();
        string? signal=Text(args,"signal");
        string? query=Text(args,"kconfigQuery");
        if(gpio is int pin)
        {
            var definition=chip.Pins.FirstOrDefault(p=>p.Number==pin)??throw new ArgumentException("当前芯片不存在该 GPIO。");
            return new(true,$"GPIO{pin} 能力。",new{definition,exposed=PackageCatalog.IsExposed(context,pin),memoryReserved=ConfigValidator.IsMemoryReserved(context,pin),assignment=context.Pins.FirstOrDefault(p=>p.Pin==pin)});
        }
        if(signal is not null)
        {
            var candidates=PinAllocator.Candidates(context,signal).Select(n=>new{gpio=n,note=chip.Pins.First(p=>p.Number==n).Note,route=PinRouting.Describe(context,n,signal).Label,usedBy=context.Pins.FirstOrDefault(p=>p.Pin==n)?.Function,locked=context.Pins.FirstOrDefault(p=>p.Pin==n)?.Locked??false});
            return new(true,$"{signal} 的引脚候选。",candidates);
        }
        if(query is not null)
        {
            if(string.IsNullOrWhiteSpace(context.SdkPath))return new(false,"请先选择本机 ESP-IDF SDK。");
            return new(true,"SDK Kconfig 搜索结果。",KconfigCatalog.Read(context.SdkPath,target).Where(option=>JsonSerializer.Serialize(option).Contains(query,StringComparison.OrdinalIgnoreCase)).Take(40).ToArray());
        }
        if(kind is not null&&kind!="GPIO")
        {
            if(!PeripheralCatalog.Definitions.TryGetValue(kind,out var schema))return new(false,"未知外设类型，请查询芯片外设列表。");
            var instances=PeripheralCatalog.Names(target,kind);
            return new(true,$"{kind} 配置定义。",new{schema,instances,canGenerate=profile is not null&&PeripheralCatalog.CanGenerate(target,kind,profile),clockSources=ClockCatalog.Options(context,kind),uartDmaSupported=kind=="UART"&&PeripheralCatalog.SupportsUartDma(context),uhciControllers=kind=="UART"?PeripheralCatalog.UartDmaControllers(target):0,configured=ConfigValidator.EffectivePeripherals(context).Where(p=>p.Kind==kind)});
        }
        return new(true,"芯片硬件资源。",new{chip.Target,chip.Name,package=PackageInfo(package),chip.CpuFrequenciesMHz,chip.CoreCount,chip.Wifi,chip.Bluetooth,pins=package.Pins.Select(p=>new{p.Number,p.Name,p.Gpio,p.Category,note=p.Gpio is int n?chip.Pins.FirstOrDefault(c=>c.Number==n)?.Note:null}),peripherals=PeripheralCatalog.Instances(target).Select(p=>new{kind=p.Key,instances=PeripheralCatalog.Names(target,p.Key),mode=PeripheralCatalog.Definitions[p.Key].Mode,canGenerate=profile is not null&&PeripheralCatalog.CanGenerate(target,p.Key,profile)})});
    }

    public static object Describe(ProjectConfig project)
    {
        var config=JsonSerializer.SerializeToNode(project,AiToolCatalog.Json)!.AsObject();
        var wireless=config["wireless"]!.AsObject();
        foreach(string key in new[]{"staPassword","apPassword"})if(wireless[key]?.GetValue<string>().Length>0)wireless[key]="[已配置，隐藏]";
        var kconfig=config["kconfig"]!.AsObject();
        foreach(string key in kconfig.Select(pair=>pair.Key).Where(k=>k.Contains("PASSWORD",StringComparison.OrdinalIgnoreCase)||k.Contains("SECRET",StringComparison.OrdinalIgnoreCase)||k.Contains("TOKEN",StringComparison.OrdinalIgnoreCase)||k.Contains("KEY",StringComparison.OrdinalIgnoreCase)).ToArray())kconfig[key]="[已配置，隐藏]";
        return new{hasProject=true,config,package=PackageInfo(PackageCatalog.ForProject(project)),effectivePeripherals=ConfigValidator.EffectivePeripherals(project),partitionLayout=ConfigValidator.EffectivePartitions(project),resources=ResourceAllocation.Describe(project),diagnostics=ConfigValidator.Validate(project)};
    }

    private static T Merge<T>(T existing,JsonObject patch,IEnumerable<string>? allowed=null)
    {
        var node=JsonSerializer.SerializeToNode(existing,AiToolCatalog.Json)!.AsObject();
        Keys(patch,allowed??node.Select(p=>p.Key));
        foreach(var pair in patch)
        {
            if(pair.Value is null)throw new ArgumentException($"参数 {pair.Key} 不能为 null。");
            string key=node.Select(p=>p.Key).First(k=>k.Equals(pair.Key,StringComparison.OrdinalIgnoreCase));
            node[key]=pair.Value.DeepClone();
        }
        return node.Deserialize<T>(AiToolCatalog.Json)??throw new InvalidOperationException("配置内容为空。");
    }

    private static List<T> ReadList<T>(JsonNode value)=>value.Deserialize<List<T>>(AiToolCatalog.Json)??throw new ArgumentException("列表内容为空。");
    private static JsonObject Patch(JsonNode value)=>value as JsonObject??throw new ArgumentException("配置项必须是对象。");

    private static AiProjectResult Apply(JsonObject args,ProjectConfig current)
    {
        Keys(args,["options","pins","peripherals","power","wireless","watchdog","partitions","tasks","rtosObjects","components","boardDevices","applicationActions","kconfig","removeKconfig","autoReassign"]);
        var next=JsonSerializer.Deserialize<ProjectConfig>(JsonSerializer.Serialize(current,ProjectStore.Json),ProjectStore.Json)!;
        if(args["options"] is JsonNode options)next=Merge(next,Patch(options),AiToolCatalog.OptionNames);
        if(args["power"] is JsonNode power)next.Power=Merge(next.Power,Patch(power));
        if(args["wireless"] is JsonNode wifi)
        {
            foreach(string key in new[]{"staPassword","apPassword"})if(Patch(wifi)[key]?.GetValue<string>()=="[已配置，隐藏]")throw new ArgumentException("密码占位文字不能写入工程，请保留原值。");
            next.Wireless=Merge(next.Wireless,Patch(wifi));
        }
        if(args["watchdog"] is JsonNode watchdog)next.Watchdog=Merge(next.Watchdog,Patch(watchdog));
        if(args["partitions"] is JsonNode partitions)next.Partitions=ReadList<PartitionConfig>(partitions);
        if(args["tasks"] is JsonNode tasks)next.Tasks=ReadList<TaskConfig>(tasks);
        if(args["rtosObjects"] is JsonNode rtos)next.RtosObjects=ReadList<RtosObjectConfig>(rtos);
        if(args["components"] is JsonNode components)next.Components=ReadList<ComponentDependency>(components);
        if(args["boardDevices"] is JsonNode boardDevices)next.BoardDevices=ReadList<BoardDeviceConfig>(boardDevices);
        if(args["applicationActions"] is JsonNode applicationActions)next.ApplicationActions=ReadList<ApplicationAction>(applicationActions);
        if(args["kconfig"] is JsonNode kconfig)foreach(var pair in Patch(kconfig))
        {
            string value=pair.Value?.GetValue<string>()??throw new ArgumentException("Kconfig 值不能为空。");
            if(value=="[已配置，隐藏]")throw new ArgumentException("敏感 Kconfig 占位文字不能写入工程。");
            next.Kconfig[pair.Key]=value;
        }
        if(args["removeKconfig"] is JsonNode removeKconfig)foreach(string key in ReadList<string>(removeKconfig))next.Kconfig.Remove(key);
        var auto=new List<PeripheralConfig>();
        if(args["peripherals"] is JsonArray peripherals)foreach(var item in peripherals)UpdatePeripheral(next,Patch(item!),auto);
        if(args["pins"] is JsonArray pins)
        {
            var seen=new HashSet<int>();
            foreach(var item in pins)
            {
                var patch=Patch(item!);int pin=patch["pin"]?.GetValue<int>()??throw new ArgumentException("引脚操作缺少 pin。");
                if(!seen.Add(pin))throw new ArgumentException($"GPIO{pin} 在本次操作中重复。");
                var existing=next.Pins.FirstOrDefault(p=>p.Pin==pin);
                if(existing?.Locked==true&&patch["locked"]?.GetValue<bool>()!=false)throw new ArgumentException($"GPIO{pin} 已锁定，请先明确解锁。");
                var copy=(JsonObject)patch.DeepClone();copy.Remove("remove");
                if(Flag(patch,"remove")){if(existing is not null)next.Pins.Remove(existing);continue;}
                var changed=Merge(existing??new PinAssignment{Pin=pin},copy);
                if(existing is not null)next.Pins.Remove(existing);
                next.Pins.Add(changed);
            }
        }
        if(!PinAllocator.TryAssign(next,auto.SelectMany(peripheral=>MissingSignals(next,peripheral)),out string assignError))return new(false,assignError);
        if(Flag(args,"autoReassign")&&!PinAllocator.TryReassign(next,out string reason))return new(false,reason);
        var before=ConfigValidator.Validate(current).Where(d=>d.Severity=="错误").Select(d=>d.Message).ToHashSet();
        var errors=ConfigValidator.Validate(next).Where(d=>d.Severity=="错误"&&!before.Contains(d.Message)).ToArray();
        if(errors.Length>0)return new(false,"配置存在新增错误，未提交。请修正后重新提交完整操作。",errors);
        return new(true,ConfigValidator.Validate(next).Any(d=>d.Severity=="错误")?"已应用配置，仍存在原有校验错误。":"配置变更已通过校验。",Describe(next),next);
    }

    private static void UpdatePeripheral(ProjectConfig project,JsonObject patch,List<PeripheralConfig> auto)
    {
        Keys(patch,["kind","instance","clockSource","parameters","devices","enabled","autoAssign"]);
        string instance=RequiredText(patch,"instance");
        string kind=Text(patch,"kind")??PeripheralCatalog.Instances(project.Target).Keys.FirstOrDefault(k=>PeripheralCatalog.Names(project.Target,k).Contains(instance))??throw new ArgumentException($"无法识别外设实例 {instance}。");
        if(!PeripheralCatalog.IsAvailable(project.Target,kind,instance))throw new ArgumentException($"当前芯片不支持 {instance}。");
        var existing=project.Peripherals.FirstOrDefault(p=>p.Instance==instance);
        if(!Flag(patch,"enabled",true))
        {
            if(project.Pins.Any(p=>p.Locked&&p.Function.StartsWith(instance+"_")))throw new ArgumentException($"{instance} 有锁定引脚，不能直接关闭。");
            if(existing is not null)project.Peripherals.Remove(existing);
            project.Pins.RemoveAll(p=>p.Function.StartsWith(instance+"_"));return;
        }
        var config=existing??new PeripheralConfig{Kind=kind,Instance=instance};
        if(patch["clockSource"] is not null)config.ClockSource=Text(patch,"clockSource")??"";
        if(patch["parameters"] is JsonObject values)
        {
            var allowed=PeripheralCatalog.Definitions[kind].Parameters.Select(p=>p.Key).ToArray();
            foreach(var pair in values)
            {
                string key=allowed.FirstOrDefault(k=>k.Equals(pair.Key,StringComparison.OrdinalIgnoreCase))??throw new ArgumentException($"{instance} 不支持参数 {pair.Key}。");
                if(pair.Value is null)throw new ArgumentException($"{instance}.{key} 不可为空。");
                config.Parameters[key]=pair.Value is JsonValue v&&v.TryGetValue<string>(out var text)?text:pair.Value.ToJsonString();
            }
        }
        if(patch["devices"] is JsonNode devices)config.Devices=ReadList<BusDeviceConfig>(devices);
        if(existing is null)project.Peripherals.Add(config);
        if(Flag(patch,"autoAssign",true))auto.Add(config);
    }

    private static IReadOnlyList<string> MissingSignals(ProjectConfig project,PeripheralConfig config)
    {
        var signals=PeripheralCatalog.RequiredSignals(config).ToList();
        if(config.Kind=="SPI")signals.AddRange(config.Devices.Select(device=>$"{config.Instance}_CS{device.ChipSelect}"));
        if(config.Kind is "ADC" or "Touch"&&!project.Pins.Any(p=>p.Function.StartsWith(config.Instance+"_")))
        {
            var candidate=ChipCatalog.Get(project.Target).Pins.SelectMany(p=>p.Functions).Distinct().FirstOrDefault(f=>f.StartsWith(config.Instance+"_",StringComparison.Ordinal)&&ConfigValidator.SuggestPin(project,f).HasValue);
            if(candidate is null)throw new ArgumentException($"{config.Instance} 无可用通道。");
            signals.Add(candidate);
        }
        return signals;
    }
}
