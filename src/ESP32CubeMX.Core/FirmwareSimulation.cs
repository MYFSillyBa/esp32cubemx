namespace ESP32CubeMX.Core;

public sealed record FirmwareAssertionResult(int AtMs,string Kind,string Name,string Operator,int Expected,int Actual,bool Passed);
public sealed record FirmwareSimulationEvent(int AtMs,string Job,string Operation,string Device,string Register,int Value,int Status,int LatencyUs);
public sealed record FirmwareJobMeasurement(string Name,int Runs,int DeadlineMisses,int MaxResponseUs,int MaxJitterUs);
public sealed record FirmwareScenarioResult(string Name,bool Passed,IReadOnlyList<FirmwareAssertionResult> Assertions,IReadOnlyList<FirmwareJobMeasurement> Jobs,IReadOnlyList<FirmwareSimulationEvent> Events,string Detail);
public sealed record FirmwareSimulationReport(IReadOnlyList<FirmwareScenarioResult> Scenarios,bool HasUnsimulatedExtension)
{
    public bool Passed=>Scenarios.Count>0&&Scenarios.All(s=>s.Passed);
}

/// <summary>Deterministic, virtual device simulation. It never loads or executes native user C code.</summary>
public static class FirmwareSimulation
{
    private sealed class VirtualDevice
    {
        public int Value;
        public string Fault="None";
        public int LatencyUs;
        public Dictionary<string,int> Registers=new(StringComparer.Ordinal);
        public Dictionary<string,(string Fault,int Latency)> RegisterFaults=new(StringComparer.Ordinal);
    }
    private sealed class JobStats
    {
        public int Runs,Misses,Response,Jitter;
    }
    private const int MaxOperations=240000;

    public static FirmwareSimulationReport Run(ProjectConfig project,CancellationToken token=default)
    {
        var program=project.Firmware??throw new InvalidOperationException("当前工程没有业务程序。");
        var errors=BoardSupport.Validate(project).Concat(FirmwareProgramRules.Validate(project)).Where(d=>d.Severity=="错误").ToArray();
        if(errors.Length>0)throw new InvalidOperationException(string.Join("\n",errors.Select(d=>d.Message)));
        return new(program.Scenarios.Select(s=>RunScenario(project,program,s,token)).ToArray(),!string.IsNullOrWhiteSpace(program.ExtensionCode));
    }

    private static FirmwareScenarioResult RunScenario(ProjectConfig project,FirmwareProgram program,FirmwareScenario scenario,CancellationToken token)
    {
        Dictionary<string,int> variables=new(program.Variables,StringComparer.Ordinal);
        var devices=project.BoardDevices.ToDictionary(d=>d.Name,d=>new VirtualDevice
        {
            Value=d.Kind=="LED"&&d.Pins.TryGetValue("Signal",out int gpio)&&project.Pins.First(p=>p.Pin==gpio).InitialHigh!=d.ActiveLow?1:0
        },StringComparer.Ordinal);
        var kinds=project.BoardDevices.ToDictionary(d=>d.Name,d=>d.Kind,StringComparer.Ordinal);
        var registers=program.Registers.ToDictionary(r=>r.Name,StringComparer.Ordinal);
        foreach(var register in program.Registers)devices[register.Device].Registers[register.Name]=register.ResetValue;
        var jobs=program.Jobs.OrderByDescending(j=>j.Priority).ThenBy(j=>j.Name,StringComparer.Ordinal).ToArray();
        var metrics=jobs.ToDictionary(j=>j.Name,j=>new JobStats(),StringComparer.Ordinal);
        var stimuli=scenario.Stimuli.GroupBy(s=>s.AtMs).ToDictionary(g=>g.Key,g=>g.ToArray());
        var assertions=scenario.Assertions.GroupBy(s=>s.AtMs).ToDictionary(g=>g.Key,g=>g.ToArray());
        List<FirmwareAssertionResult> results=[];List<FirmwareSimulationEvent> events=[];
        int operations=0;long availableUs=0;int at=0,latency=0;string jobName="";
        int Operand(string value)=>FirmwareProgramRules.Literal(value,out int literal)?literal:variables[value];
        static int Limit(long value)=>(int)Math.Min(int.MaxValue,value);
        void Execute(IEnumerable<FirmwareStep> steps)
        {
            foreach(var step in steps)
            {
                if(++operations>MaxOperations)throw new InvalidOperationException("仿真操作数超过限额，请缩短测试时间或业务周期。");
                switch(step.Op)
                {
                    case "Set":variables[step.Variable]=Operand(step.A);break;
                    case "Calc":variables[step.Variable]=FirmwareProgramRules.Calculate(step.Operator,Operand(step.A),Operand(step.B));break;
                    case "If":Execute(FirmwareProgramRules.Compare(step.Operator,Operand(step.A),Operand(step.B))?step.Then:step.Else);break;
                    case "Repeat":for(int i=0;i<step.Count;i++)Execute(step.Then);break;
                    case "Read":
                    case "Write":
                        var device=devices[step.Device];
                        bool read=step.Op=="Read";
                        var fault=step.Register.Length>0&&device.RegisterFaults.TryGetValue(step.Register,out var registered)
                            ?(Fault:device.Fault=="None"?registered.Fault:device.Fault,Latency:Limit((long)device.LatencyUs+registered.Latency))
                            :(Fault:device.Fault,Latency:device.LatencyUs);
                        int status=fault.Fault switch{"Nack"=>-1,"Timeout"=>-2,"Busy"=>-3,_=>0};
                        int value=read?(step.Register.Length>0?device.Registers[step.Register]:device.Value):Operand(step.A);
                        latency=Limit((long)latency+fault.Latency);
                        if(read&&status==0){if(fault.Fault=="Corrupt")value^=1;variables[step.Variable]=value;}
                        if(!read&&status==0)
                        {
                            if(fault.Fault=="Corrupt")value^=1;
                            string kind=kinds[step.Device];
                            if(step.Register.Length>0)
                            {
                                int width=registers[step.Register].Width;
                                value=width==4?value:value&((1<<(8*width))-1);
                                device.Registers[step.Register]=value;
                            }
                            else if(kind=="LED")device.Value=value==0?0:1;
                            else if(kind=="Mux4051"&&value is <0 or >7)status=-3;
                            else if(kind is "UART" or "SPI"&&value is <0 or >255)status=-3;
                            else device.Value=value;
                        }
                        if(step.Status.Length>0)variables[step.Status]=status;
                        if(events.Count<12000)events.Add(new(at,jobName,step.Op,step.Device,step.Register,value,status,fault.Latency));
                        break;
                }
            }
        }
        string detail="";
        try
        {
            for(at=0;at<=scenario.DurationMs;at++)
            {
                if(at%100==0)token.ThrowIfCancellationRequested();
                if(stimuli.TryGetValue(at,out var inputs))foreach(var stimulus in inputs)
                {
                    var device=devices[stimulus.Device];
                    if(stimulus.Register.Length>0)
                    {
                        device.Registers[stimulus.Register]=stimulus.Value;
                        device.RegisterFaults[stimulus.Register]=(stimulus.Fault,stimulus.LatencyUs);
                    }
                    else{device.Value=stimulus.Value;device.Fault=stimulus.Fault;device.LatencyUs=stimulus.LatencyUs;}
                }
                foreach(var job in jobs.Where(j=>at%j.PeriodMs==0))
                {
                    if(++operations>MaxOperations)throw new InvalidOperationException("仿真任务释放次数超过限额。");
                    jobName=job.Name;latency=0;Execute(job.Steps);
                    var stat=metrics[job.Name];
                    long release=(long)at*1000,start=Math.Max(availableUs,release),finish=start+job.ExecutionUs+latency;
                    stat.Runs++;stat.Jitter=Math.Max(stat.Jitter,Limit(start-release));
                    stat.Response=Math.Max(stat.Response,Limit(finish-release));
                    if(finish-release>(long)job.DeadlineMs*1000)stat.Misses++;
                    availableUs=finish;
                }
                if(assertions.TryGetValue(at,out var checks))foreach(var assertion in checks)
                {
                    int actual=assertion.Kind switch
                    {
                        "Variable"=>variables[assertion.Name],
                        "Device"=>assertion.Register.Length>0?devices[assertion.Name].Registers[assertion.Register]:devices[assertion.Name].Value,
                        "DeadlineMisses"=>metrics[assertion.Name].Misses,"ResponseUs"=>metrics[assertion.Name].Response,
                        "Runs"=>metrics[assertion.Name].Runs,_=>0
                    };
                    results.Add(new(at,assertion.Kind,assertion.Name,assertion.Operator,assertion.Expected,actual,FirmwareProgramRules.Compare(assertion.Operator,actual,assertion.Expected)));
                }
            }
        }
        catch(InvalidOperationException e){detail=e.Message;}
        var measurements=jobs.Select(j=>{var m=metrics[j.Name];return new FirmwareJobMeasurement(j.Name,m.Runs,m.Misses,m.Response,m.Jitter);}).ToArray();
        bool passed=detail.Length==0&&results.Count==scenario.Assertions.Count&&results.All(a=>a.Passed);
        if(detail.Length==0)detail=$"虚拟器件和业务逻辑执行 {operations} 次；调度响应时间使用配置的执行时间与注入延迟。";
        return new(scenario.Name,passed,results,measurements,events,detail);
    }
}
