using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

/// <summary>Platform-independent, serializable application logic and repeatable software tests.</summary>
public sealed class FirmwareProgram
{
    public string Description {get;set;}="";
    public Dictionary<string,int> Variables {get;set;}=new(StringComparer.Ordinal);
    public List<FirmwareRegister> Registers {get;set;}=[];
    public List<FirmwareJob> Jobs {get;set;}=[];
    public List<FirmwareScenario> Scenarios {get;set;}=[];
    public string ExtensionCode {get;set;}="";
}

public sealed class FirmwareRegister
{
    public string Name {get;set;}="";
    public string Device {get;set;}="";
    public string HardwareName {get;set;}="";
    public int Address {get;set;}
    public int Width {get;set;}=1;
    public string Access {get;set;}="RW";
    public int ResetValue {get;set;}
    public bool BigEndian {get;set;}=true;
    public int SpiReadMask {get;set;}=128;
    public int SpiWriteMask {get;set;}
    public string DocumentSha256 {get;set;}="";
    public int Page {get;set;}
    public string Evidence {get;set;}="";
}

public sealed class FirmwareJob
{
    public string Name {get;set;}="worker";
    public int PeriodMs {get;set;}=100;
    public int DeadlineMs {get;set;}=100;
    public int Priority {get;set;}=5;
    public int ExecutionUs {get;set;}=100;
    public List<FirmwareStep> Steps {get;set;}=[];
}

public sealed class FirmwareStep
{
    public string Op {get;set;}="Set";
    public string Variable {get;set;}="";
    public string A {get;set;}="0";
    public string B {get;set;}="0";
    public string Operator {get;set;}="Add";
    public string Device {get;set;}="";
    public string Register {get;set;}="";
    public string Status {get;set;}="";
    public int Count {get;set;}=1;
    public List<FirmwareStep> Then {get;set;}=[];
    public List<FirmwareStep> Else {get;set;}=[];
}

public sealed class FirmwareScenario
{
    public string Name {get;set;}="scenario";
    public int DurationMs {get;set;}=1000;
    public List<FirmwareStimulus> Stimuli {get;set;}=[];
    public List<FirmwareAssertion> Assertions {get;set;}=[];
}

public sealed class FirmwareStimulus
{
    public int AtMs {get;set;}
    public string Device {get;set;}="";
    public string Register {get;set;}="";
    public int Value {get;set;}
    public string Fault {get;set;}="None";
    public int LatencyUs {get;set;}
}

public sealed class FirmwareAssertion
{
    public int AtMs {get;set;}
    public string Kind {get;set;}="Variable";
    public string Name {get;set;}="";
    public string Register {get;set;}="";
    public string Operator {get;set;}="Eq";
    public int Expected {get;set;}
}

public static class FirmwareProgramRules
{
    public static readonly string[] Operators=["Add","Sub","Mul","Div","Mod","Min","Max","And","Or","Xor","Shl","Shr"];
    public static readonly string[] Comparisons=["Eq","Ne","Lt","Le","Gt","Ge"];
    public static readonly string[] Operations=["Set","Calc","Read","Write","If","Repeat"];
    public static readonly string[] Faults=["None","Nack","Timeout","Busy","Corrupt"];
    public static readonly string[] AssertKinds=["Variable","Device","DeadlineMisses","ResponseUs","Runs"];
    public static bool Identifier(string name)=>name is not null&&Regex.IsMatch(name,@"^[A-Za-z_][A-Za-z0-9_]{0,30}$");
    public static bool Literal(string value,out int number)
    {
        if(int.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out number))return true;
        if(value.StartsWith("0x",StringComparison.OrdinalIgnoreCase)&&uint.TryParse(value.AsSpan(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out uint hex))
        {number=unchecked((int)hex);return true;}
        number=0;return false;
    }
    public static IEnumerable<FirmwareStep> Walk(IEnumerable<FirmwareStep> steps)
    {
        foreach(var step in steps)
        {
            yield return step;
            foreach(var child in Walk(step.Then))yield return child;
            foreach(var child in Walk(step.Else))yield return child;
        }
    }
    public static IReadOnlyList<Diagnostic> Validate(ProjectConfig project)
    {
        if(project.Firmware is not { } program)return [];
        var result=new List<Diagnostic>();
        void Error(string message)=>result.Add(new("错误",message,"AI 业务固件"));
        void Warn(string message)=>result.Add(new("警告",message,"AI 业务固件"));
        bool Operand(string value)=>Literal(value,out _)||program.Variables.ContainsKey(value);
        var devices=project.BoardDevices.GroupBy(d=>d.Name).ToDictionary(g=>g.Key,g=>g.First());
        if(program.Description.Length>6000||program.Variables.Count>128||program.Registers.Count>128||program.Jobs.Count>24||program.Scenarios.Count>32)
        {Error("业务程序超过容量限制。");return result;}
        if(program.Variables.Keys.Any(n=>!Identifier(n)))Error("变量名须为 C 标识符。");
        if(program.Jobs.Count==0&&string.IsNullOrWhiteSpace(program.ExtensionCode))Error("业务程序至少需要一个周期任务或 C 扩展。");
        var registers=new Dictionary<string,FirmwareRegister>(StringComparer.Ordinal);
        foreach(var register in program.Registers)
        {
            if(!Identifier(register.Name)||!registers.TryAdd(register.Name,register)||register.Address is <0 or >255||
               register.Width is <1 or >4||register.Access is not ("RO" or "RW" or "WO")||
               register.Width is >=1 and <4&&(register.ResetValue<0||register.ResetValue>=(1<<(register.Width*8)))||
               register.SpiReadMask is <0 or >255||register.SpiWriteMask is <0 or >255||
               !devices.TryGetValue(register.Device,out var device)||device.Kind is not ("I2CRegister" or "SPI"))
                Error($"寄存器 {register.Name} 的名称、总线或地址/宽度/访问方式无效。");
            if(register.DocumentSha256.Length>0&&!DatasheetLibrary.VerifyRegister(project,register))
                Error($"寄存器 {register.Name} 的器件手册页码、地址或证据无法核对。");
            if(register.DocumentSha256.Length==0)Warn($"寄存器 {register.Name} 使用手工参数，请确认器件手册。");
        }
        var jobs=new HashSet<string>(StringComparer.Ordinal);
        long expanded=0;
        void Steps(List<FirmwareStep> steps,int depth,int multiplier,string job)
        {
            if(depth>6||expanded>12000){Error($"周期任务 {job} 的分支或循环规模过大。");return;}
            foreach(var step in steps)
            {
                expanded+=multiplier;
                if(expanded>12000){Error($"周期任务 {job} 的操作规模过大。");return;}
                if(!Operations.Contains(step.Op)){Error($"周期任务 {job} 使用未知操作 {step.Op}。");continue;}
                if(step.Op is "Set" or "Calc" or "Read"&&!program.Variables.ContainsKey(step.Variable))Error($"任务 {job} 引用未声明变量 {step.Variable}。");
                if(step.Status.Length>0&&(!program.Variables.ContainsKey(step.Status)||step.Op is not ("Read" or "Write")||step.Status==step.Variable&&step.Op=="Read"))
                    Error($"任务 {job} 状态变量 {step.Status} 无效。");
                if(step.Op is "Set" or "Calc" or "Write" or "If"&&!Operand(step.A))Error($"任务 {job} 操作数 {step.A} 无效。");
                if(step.Op is "Calc" or "If"&&!Operand(step.B))Error($"任务 {job} 操作数 {step.B} 无效。");
                if(step.Op=="Calc"&&!Operators.Contains(step.Operator)||step.Op=="If"&&!Comparisons.Contains(step.Operator))Error($"任务 {job} 运算或比较类型无效。");
                if(step.Op is "Read" or "Write")
                {
                    if(!devices.TryGetValue(step.Device,out var device))Error($"任务 {job} 引用不存在的板级设备 {step.Device}。");
                    else
                    {
                        bool read=step.Op=="Read";
                        bool allowed=device.Kind switch{"LED"=>!read,"Button" or "Analog"=>read,"Mux4051"=>!read||device.Pins.ContainsKey("Common"),"UART" or "SPI" or "I2CRegister"=>true,_=>false};
                        if(!allowed)Error($"设备 {step.Device} 不支持 {step.Op}。");
                        if(step.Register.Length>0)
                        {
                            if(!registers.TryGetValue(step.Register,out var reg)||reg.Device!=step.Device||read&&reg.Access=="WO"||!read&&reg.Access=="RO")
                                Error($"设备 {step.Device} 的寄存器 {step.Register} 与访问方式不匹配。");
                        }
                        else if(device.Kind=="I2CRegister")Error($"设备 {step.Device} 必须使用已声明寄存器。");
                    }
                }
                if(step.Op=="If"){Steps(step.Then,depth+1,multiplier,job);Steps(step.Else,depth+1,multiplier,job);}
                else if(step.Op=="Repeat")
                {
                    if(step.Count is <1 or >32)Error($"任务 {job} 重复次数须为 1–32。");
                    else Steps(step.Then,depth+1,Math.Min(12001,multiplier*step.Count),job);
                }
                else if(step.Then.Count>0||step.Else.Count>0)Error($"任务 {job} 只有 If/Repeat 能包含子步骤。");
            }
        }
        foreach(var job in program.Jobs)
        {
            if(!Identifier(job.Name)||!jobs.Add(job.Name)||job.PeriodMs is <1 or >3600000||job.DeadlineMs is <1 or >3600000||
               job.Priority is <1 or >24||job.ExecutionUs is <1 or >10000000){Error($"周期任务 {job.Name} 配置无效。");continue;}
            Steps(job.Steps,1,1,job.Name);
        }
        var scenarios=new HashSet<string>(StringComparer.Ordinal);
        foreach(var scenario in program.Scenarios)
        {
            if(!Identifier(scenario.Name)||!scenarios.Add(scenario.Name)||scenario.DurationMs is <1 or >60000||scenario.Stimuli.Count>4096||scenario.Assertions.Count is <1 or >4096)
                Error($"仿真场景 {scenario.Name} 名称、时长或测试项数量无效。");
            foreach(var stimulus in scenario.Stimuli)
                if(stimulus.AtMs<0||stimulus.AtMs>scenario.DurationMs||!devices.ContainsKey(stimulus.Device)||!Faults.Contains(stimulus.Fault)||
                   stimulus.LatencyUs is <0 or >10000000||stimulus.Register.Length>0&&(!registers.TryGetValue(stimulus.Register,out var reg)||reg.Device!=stimulus.Device))
                    Error($"场景 {scenario.Name} 的输入事件无效。");
            foreach(var assertion in scenario.Assertions)
            {
                bool exists=assertion.Kind switch
                {
                    "Variable"=>program.Variables.ContainsKey(assertion.Name),
                    "Device"=>devices.ContainsKey(assertion.Name)&& (assertion.Register.Length==0||registers.TryGetValue(assertion.Register,out var reg)&&reg.Device==assertion.Name),
                    "DeadlineMisses" or "ResponseUs" or "Runs"=>jobs.Contains(assertion.Name),_=>false
                };
                if(!exists||assertion.AtMs<0||assertion.AtMs>scenario.DurationMs||!Comparisons.Contains(assertion.Operator))Error($"场景 {scenario.Name} 的断言 {assertion.Name} 无效。");
            }
        }
        if(program.ExtensionCode.Length>0)
        {
            try{CheckExtension(program.ExtensionCode);}catch(ArgumentException e){Error(e.Message);}
            Warn("C 扩展参与固件编译与静态检查，虚拟器件仿真仅覆盖结构化业务任务。");
        }
        int hz=project.Kconfig.TryGetValue("CONFIG_FREERTOS_HZ",out string? value)&&int.TryParse(value,out int tick)&&tick>0?tick:100;
        if(program.Jobs.Any(j=>(long)j.PeriodMs*hz%1000!=0))Warn($"业务任务周期与当前 {hz} Hz tick 不整除，实际调度可能产生抖动，请调整 tick 或周期。");
        if(project.ApplicationActions.Count>0)Warn("原有业务动作与 AI 业务程序同时运行，请核对是否操作相同设备。");
        return result;
    }

    public static void CheckExtension(string code)
    {
        if(code.Length>64000||code.Contains('\0')||!Regex.IsMatch(code,@"\bvoid\s+mx_logic_extension\s*\(\s*uint32_t\s+\w+\s*\)"))
            throw new ArgumentException("C 扩展必须实现 void mx_logic_extension(uint32_t now_ms)，且不超过 64 KB。");
        // Only portable headers and ordinary conditional compilation are accepted.
        foreach(Match directive in Regex.Matches(code,@"(?m)^\s*#\s*([^\r\n]+)"))
        {
            string text=directive.Groups[1].Value.Trim();
            if(Regex.IsMatch(text,@"^include\s*[<""](?:mx_logic_port\.h|stdint\.h|stdbool\.h|stddef\.h|limits\.h|string\.h|math\.h)[>""]\s*$"))continue;
            if(Regex.IsMatch(text,@"^(?:define|undef|if|ifdef|ifndef|elif|else|endif)\b")&&!text.EndsWith('\\'))continue;
            throw new ArgumentException("C 扩展包含未开放的预处理指令或头文件。");
        }
        if(Regex.IsMatch(code,@"\b(?:asm|__asm|__asm__|_Pragma|__attribute__|__declspec|system|popen|fopen|remove|rename|execve|CreateProcess)\b|\?\?|%:|\\\r?\n"))
            throw new ArgumentException("C 扩展包含不属于可移植业务接口的语法或操作。");
    }
    public static int Calculate(string op,int a,int b)=>op switch
    {
        "Add"=>Clamp((long)a+b),"Sub"=>Clamp((long)a-b),"Mul"=>Clamp((long)a*b),
        "Div"=>b==0?0:Clamp((long)a/b),"Mod"=>b==0?0:(int)((long)a%b),
        "Min"=>Math.Min(a,b),"Max"=>Math.Max(a,b),"And"=>a&b,"Or"=>a|b,"Xor"=>a^b,
        "Shl"=>unchecked(a<<(b&31)),"Shr"=>(int)((uint)a>>(b&31)),_=>0
    };
    public static bool Compare(string op,int a,int b)=>op switch{"Eq"=>a==b,"Ne"=>a!=b,"Lt"=>a<b,"Le"=>a<=b,"Gt"=>a>b,"Ge"=>a>=b,_=>false};
    private static int Clamp(long n)=>(int)Math.Clamp(n,int.MinValue,int.MaxValue);
    public static FirmwareProgram Clone(FirmwareProgram program)=>JsonSerializer.Deserialize<FirmwareProgram>(JsonSerializer.Serialize(program,ProjectStore.Json),ProjectStore.Json)!;
}
