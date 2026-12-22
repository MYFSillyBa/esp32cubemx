using System.Text.Json;

namespace ESP32CubeMX.Core;

public static class MigrationImpact
{
    public static IReadOnlyList<MigrationMapping> Compare(ProjectConfig source,ProjectConfig target,IReadOnlyDictionary<string,string>? instances=null)
    {
        List<MigrationMapping> result=[];
        string Destination(string name)=>instances?.GetValueOrDefault(name)??name;
        void Add(string item,string before,string after,string detail)
        {
            if(before!=after)result.Add(new(item,before,after,"重新校验",detail));
        }
        var oldClock=ClockTreeCatalog.Describe(source);var newClock=ClockTreeCatalog.Describe(target);
        Add("时钟 CPU",oldClock.Cpu.Rate,newClock.Cpu.Rate,"CPU 时钟变化影响执行预算和任务响应时间。");
        Add("时钟 RTC",oldClock.Rtc.Rate,newClock.Rtc.Rate,"重新核对 RTC 及低功耗配置。");
        foreach(var old in oldClock.Branches.Where(b=>b.Enabled))
        {
            var next=newClock.Branches.FirstOrDefault(b=>b.Enabled&&b.Peripheral.Instance==Destination(old.Peripheral.Instance));
            Add("外设时钟 "+old.Peripheral.Instance,$"{old.Source} · {old.Rate} · {old.Divider}",next is null?"未配置":$"{next.Source} · {next.Rate} · {next.Divider}","比较实际 SDK 时钟源、输出速率和分频。");
        }
        var oldDma=ResourceAllocation.GdmaDemand(source);var newDma=ResourceAllocation.GdmaDemand(target);
        Add("GDMA 资源",oldDma.ToString(),newDma.ToString(),"重新计算 TX/RX 需求及芯片预算。");
        foreach(var old in ResourceAllocation.Describe(source))
        {
            var next=ResourceAllocation.Describe(target).FirstOrDefault(r=>r.Instance==Destination(old.Instance));
            Add("DMA / IRQ "+old.Instance,$"{old.Dma} · {old.Interrupt}",next is null?"未配置":$"{next.Dma} · {next.Interrupt}","联合检查驱动资源与中断策略。");
        }
        foreach(var old in RtosTiming.Analyze(source))
        {
            var next=RtosTiming.Analyze(target).FirstOrDefault(t=>t.Name==old.Name);
            Add("RTOS "+old.Name,Timing(old),next is null?"未配置":Timing(next),"执行预算与核亲和性变化后的响应时间估算。");
        }
        foreach(var issue in ConfigValidator.Validate(target).Where(d=>d.Severity is "错误" or "警告"))
            result.Add(new(issue.Category,"配置迁移",issue.Message,issue.Severity=="错误"?"待处理":"重新校验",issue.Suggestion));
        if(target.Firmware is not null&&BoardSupport.Validate(target).Concat(FirmwareProgramRules.Validate(target)).All(d=>d.Severity!="错误"))
        {
            var simulation=FirmwareSimulation.Run(target);
            foreach(var scenario in simulation.Scenarios)
                result.Add(new("业务仿真 "+scenario.Name,"原工程场景",$"{scenario.Assertions.Count(a=>a.Passed)}/{scenario.Assertions.Count} 项通过",scenario.Passed?"已验证":"待处理",scenario.Detail));
        }
        return result;
    }
    private static string Timing(TaskTimingResult result)=>$"Core {result.Core} · WCET {result.ExecutionUs} μs · R={result.ResponseUs?.ToString()??"待测"} μs · {result.State}";

    public static void AdaptTasks(ProjectConfig source,ProjectConfig target,List<MigrationMapping> mappings)
    {
        int cores=ChipCatalog.Get(target.Target).CoreCount;
        double[] load=new double[cores];
        foreach(var task in target.Tasks.OrderByDescending(t=>t.Priority))
        {
            var previous=source.Tasks.Single(t=>t.Name==task.Name);
            int oldCore=task.Core,oldExecution=task.WorstExecutionUs;
            if(task.Core<0||task.Core>=cores)task.Core=Array.IndexOf(load,load.Min());
            if(task.WorstExecutionUs>0&&source.CpuFrequencyMHz!=target.CpuFrequencyMHz)
                task.WorstExecutionUs=(int)Math.Min(int.MaxValue,Math.Ceiling((double)task.WorstExecutionUs*source.CpuFrequencyMHz/target.CpuFrequencyMHz));
            if(task.PeriodMs>0)load[task.Core]+=(double)task.WorstExecutionUs/(task.PeriodMs*1000L);
            if(oldCore!=task.Core||oldExecution!=task.WorstExecutionUs)
                mappings.Add(new("RTOS "+task.Name,$"Core {oldCore} / {oldExecution} μs",$"Core {task.Core} / {task.WorstExecutionUs} μs","重新配置","按核负载和 CPU 频率重算执行预算；跨芯片 WCET 仍为估算。"));
        }
        if(target.Firmware is { } firmware&&source.CpuFrequencyMHz!=target.CpuFrequencyMHz)
            foreach(var job in firmware.Jobs)
            {
                int old=job.ExecutionUs;
                job.ExecutionUs=(int)Math.Min(10000000,Math.Ceiling((double)old*source.CpuFrequencyMHz/target.CpuFrequencyMHz));
                if(old!=job.ExecutionUs)mappings.Add(new("业务任务 "+job.Name,old+" μs",job.ExecutionUs+" μs","重新配置","按新 CPU 预算重新进行软件仿真。"));
            }
    }
}

public sealed record PeripheralReplacementResult(ProjectConfig Project,IReadOnlyList<MigrationMapping> Impacts,IReadOnlyList<Diagnostic> Diagnostics);
public static class PeripheralReplacement
{
    public static IReadOnlyList<FirmwareRegister> MatchManualRegisters(ProjectConfig project,string deviceName,string newModel)
    {
        var document=project.Datasheets.FirstOrDefault(d=>d.Part.Equals(newModel.Trim(),StringComparison.OrdinalIgnoreCase))
            ??throw new InvalidOperationException("请先导入新型号的器件手册。");
        List<FirmwareRegister> matched=[];
        foreach(var old in project.Firmware?.Registers.Where(r=>r.Device==deviceName)??[])
        {
            string hardware=old.HardwareName.Length>0?old.HardwareName:old.Name;
            var fact=document.Facts.FirstOrDefault(f=>f.Kind.Equals("Register",StringComparison.OrdinalIgnoreCase)&&f.Name.Equals(hardware,StringComparison.OrdinalIgnoreCase)&&
                (!document.OcrPages.Contains(f.Page)||f.Verified));
            if(fact is null)continue;
            var address=System.Text.RegularExpressions.Regex.Match(fact.Value,@"\b0x[0-9A-Fa-f]+\b");
            if(!address.Success||!FirmwareProgramRules.Literal(address.Value,out int n)||n is <0 or >255)continue;
            var replacement=JsonSerializer.Deserialize<FirmwareRegister>(JsonSerializer.Serialize(old))!;
            replacement.Address=n;replacement.HardwareName=fact.Name;replacement.DocumentSha256=document.Sha256;replacement.Page=fact.Page;replacement.Evidence=fact.Evidence;
            if(System.Text.RegularExpressions.Regex.IsMatch(fact.Value,@"\bRO\b|\bREAD[- ]ONLY\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase))replacement.Access="RO";
            else if(System.Text.RegularExpressions.Regex.IsMatch(fact.Value,@"\bWO\b|\bWRITE[- ]ONLY\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase))replacement.Access="WO";
            else if(System.Text.RegularExpressions.Regex.IsMatch(fact.Value,@"\bRW\b|\bR/W\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase))replacement.Access="RW";
            var width=System.Text.RegularExpressions.Regex.Match(fact.Evidence,@"\b(8|16|24|32)[- ]?bit\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if(width.Success)replacement.Width=int.Parse(width.Groups[1].Value)/8;
            matched.Add(replacement);
        }
        return matched;
    }

    public static PeripheralReplacementResult Plan(ProjectConfig source,string deviceName,string newModel,int? address,int? clockHz,
        IReadOnlyList<FirmwareRegister> replacementRegisters)
    {
        var next=JsonSerializer.Deserialize<ProjectConfig>(JsonSerializer.Serialize(source,ProjectStore.Json),ProjectStore.Json)!;
        var device=next.BoardDevices.Single(d=>d.Name==deviceName);
        if(device.Kind is not ("I2CRegister" or "SPI"))throw new ArgumentException("换型适配支持 I²C/SPI 寄存器器件。");
        if(string.IsNullOrWhiteSpace(newModel))throw new ArgumentException("请输入新器件型号。");
        List<MigrationMapping> mappings=[new("器件 "+device.Name,device.Model,newModel,"重新配置","保留业务中的设备名称，重新校验总线和寄存器。")];
        device.Model=newModel;device.AutoDiscovered=false;
        var bus=next.Peripherals.FirstOrDefault(p=>p.Instance==device.BusInstance);
        if(bus is null)
        {
            bus=ConfigValidator.EffectivePeripherals(next).Single(p=>p.Instance==device.BusInstance);
            next.Peripherals.Add(bus);
        }
        var busDevice=bus.Devices.FirstOrDefault(d=>d.Name==device.BusDevice);
        if(address is int a)
        {
            if(device.Kind!="I2CRegister"||a is <8 or >119)throw new ArgumentException("I²C 新器件地址须为 7 位有效地址。");
            string before=busDevice?.Address.ToString()??ConfigValidator.Number(bus,"DeviceAddress",80).ToString();
            if(busDevice is not null){busDevice.Address=a;busDevice.TenBitAddress=false;}else bus.Parameters["DeviceAddress"]=a.ToString();
            mappings.Add(new("I²C 地址",before,a.ToString(),"重新配置","更新实际驱动设备地址。"));
        }
        if(clockHz is int hz)
        {
            if(hz<=0)throw new ArgumentException("器件时钟须为正数。");
            string key=device.Kind=="I2CRegister"?"SpeedHz":"ClockHz";
            if(busDevice is not null)busDevice.SpeedHz=hz;else bus.Parameters[key]=hz.ToString();
            mappings.Add(new("总线时钟",ConfigValidator.Number(source.Peripherals.FirstOrDefault(p=>p.Instance==bus.Instance)??bus,key,100000).ToString(),hz.ToString(),"重新配置","重新核对时钟树与器件时序。"));
        }
        if(next.Firmware is { } firmware)
        {
            var referenced=firmware.Jobs.SelectMany(j=>FirmwareProgramRules.Walk(j.Steps)).Where(s=>s.Device==deviceName&&s.Register.Length>0).Select(s=>s.Register).Distinct().ToArray();
            var oldRegisters=firmware.Registers.Where(r=>r.Device==deviceName).ToArray();
            firmware.Registers.RemoveAll(r=>r.Device==deviceName);
            foreach(var register in replacementRegisters)
            {
                var copy=JsonSerializer.Deserialize<FirmwareRegister>(JsonSerializer.Serialize(register))!;
                copy.Device=deviceName;firmware.Registers.Add(copy);
                var old=oldRegisters.FirstOrDefault(r=>r.Name==copy.Name);
                mappings.Add(new("寄存器 "+copy.Name,old is null?"新增":$"0x{old.Address:X2}/{old.Width}B/{old.Access}",$"0x{copy.Address:X2}/{copy.Width}B/{copy.Access}","重新配置","按语义名称替换，业务代码引用保持一致。"));
                if(old is not null&&old.Width!=copy.Width)mappings.Add(new("寄存器宽度 "+copy.Name,old.Width.ToString(),copy.Width.ToString(),"待处理","数据比例、位域与业务阈值需重新核对。"));
            }
            foreach(string missing in referenced.Where(n=>firmware.Registers.All(r=>r.Name!=n)))
                mappings.Add(new("业务寄存器 "+missing,"原器件","新器件缺失","待处理","请补充新器件手册中的等价寄存器或调整业务。"));
        }
        mappings.AddRange(MigrationImpact.Compare(source,next));
        return new(next,mappings,ConfigValidator.Validate(next));
    }
}
