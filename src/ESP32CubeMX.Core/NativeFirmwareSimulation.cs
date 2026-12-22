using System.Text;

namespace ESP32CubeMX.Core;

public sealed record NativeSimulationReport(bool Compiled,bool Passed,int Assertions,int TimingAssertionsSkipped,bool ExtensionSkipped,string Directory,string Output);

public static class NativeFirmwareSimulation
{
    public static string? FindCompiler()=>new[]{"gcc","clang","tcc"}.Select(FirmwareVerification.FindTool).FirstOrDefault(p=>p is not null);
    public static void Export(ProjectConfig project,string directory)
    {
        var program=project.Firmware??throw new InvalidOperationException("没有业务程序。");
        var errors=BoardSupport.Validate(project).Concat(FirmwareProgramRules.Validate(project)).Where(d=>d.Severity=="错误").ToArray();
        if(errors.Length>0)throw new InvalidOperationException(string.Join("\n",errors.Select(d=>d.Message)));
        var model=FirmwareSimulation.Run(project);
        if(model.Scenarios.Any(s=>s.Detail.Contains("超过限额")))throw new InvalidOperationException("仿真场景超过执行限额。");
        directory=Path.GetFullPath(directory);Directory.CreateDirectory(directory);
        if(Directory.EnumerateFileSystemEntries(directory).Any())throw new IOException("请为 C 仿真选择空目录。");
        var portable=PortableFirmwareGenerator.RenderPortable(project);
        // The native executable only contains deterministic generated logic, never the model-authored C extension.
        foreach(string file in new[]{"mx_logic_port.h","mx_logic.c"})
            ProjectStore.WriteAtomically(Path.Combine(directory,file),"/* ESP32CubeMX virtual-device test / 虚拟器件测试 */\n"+portable[file]);
        ProjectStore.WriteAtomically(Path.Combine(directory,"mx_virtual_test.c"),RenderHarness(project,program));
        ProjectStore.WriteAtomically(Path.Combine(directory,"README.md"),"# 软件侧 C 仿真\n\n使用本机 C 编译器构建 mx_logic.c 与 mx_virtual_test.c。示例：gcc -std=c11 -O2 mx_logic.c mx_virtual_test.c -o mx_virtual_test.exe。执行程序并检查退出码、PASS/FAIL 日志。C 扩展用空钩子代替；任务预算与截止时间由 C# 仿真报告独立检查。");
    }

    private static string RenderHarness(ProjectConfig project,FirmwareProgram program)
    {
        int count=project.BoardDevices.Count,registerCount=program.Registers.Count;
        int DeviceKind(string kind)=>kind switch{"LED"=>1,"Button"=>2,"Analog"=>3,"Mux4051"=>4,"I2CRegister"=>5,"SPI"=>6,"UART"=>7,_=>0};
        string Num(int n)=>n==int.MinValue?"INT32_MIN":n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        int Fault(string fault)=>fault switch{"Nack"=>-1,"Timeout"=>-2,"Busy"=>-3,"Corrupt"=>1,_=>0};
        var c=new StringBuilder("#include \"mx_logic_port.h\"\n#include <stdio.h>\n#include <string.h>\n#include <inttypes.h>\n#include <limits.h>\n");
        c.AppendLine($"static int32_t device_value[{Math.Max(1,count)}], reg_value[{Math.Max(1,registerCount)}];");
        c.AppendLine($"static int device_fault[{Math.Max(1,count)}], reg_fault[{Math.Max(1,registerCount)}];");
        c.AppendLine("static const int kinds[] = {"+(count==0?"0":string.Join(",",project.BoardDevices.Select(d=>DeviceKind(d.Kind))))+"};");
        c.AppendLine($$"""
            int mx_port_read(int device,int reg,int32_t *value)
            {
                if(device<0||device>={{count}}||!value)return -3;
                const mx_logic_register_t *r=mx_logic_register(reg,device,false);
                if(reg>=0&&!r)return -3;
                if(kinds[device]==1||kinds[device]==5&&reg<0)return -3;
                int fault=device_fault[device]?device_fault[device]:reg>=0?reg_fault[reg]:0;
                if(fault<0)return fault;
                *value=reg>=0?reg_value[reg]:device_value[device];
                if(fault==1)*value^=1;
                return 0;
            }
            int mx_port_write(int device,int reg,int32_t value)
            {
                if(device<0||device>={{count}})return -3;
                const mx_logic_register_t *r=mx_logic_register(reg,device,true);
                if(reg>=0&&!r)return -3;
                if(kinds[device]==2||kinds[device]==3||kinds[device]==5&&reg<0)return -3;
                int fault=device_fault[device]?device_fault[device]:reg>=0?reg_fault[reg]:0;
                if(fault<0)return fault;
                if(fault==1)value^=1;
                if(r){if(r->width!=4)value=(int32_t)((uint32_t)value&((UINT32_C(1)<<(8*r->width))-1u));reg_value[reg]=value;}
                else if(kinds[device]==1)device_value[device]=value!=0;
                else if(kinds[device]==4&&(value<0||value>7))return -3;
                else if((kinds[device]==6||kinds[device]==7)&&(value<0||value>255))return -3;
                else device_value[device]=value;
                return 0;
            }
            """);
        if(program.ExtensionCode.Length>0)c.AppendLine("void mx_logic_extension(uint32_t now_ms) { (void)now_ms; }");
        c.AppendLine("static int failures;\nstatic void check(int condition,const char *scenario,unsigned at,const char *name,int32_t value,int32_t expected)\n{ if(!condition)failures++; printf(\"%s %s @%u %s actual=%\" PRId32 \" expected=%\" PRId32 \"\\n\",condition?\"PASS\":\"FAIL\",scenario,at,name,value,expected); }");
        foreach(var scenario in program.Scenarios)
        {
            c.AppendLine($"static void test_{scenario.Name}(void)\n{{\n    memset(device_value,0,sizeof(device_value)); memset(reg_value,0,sizeof(reg_value)); memset(device_fault,0,sizeof(device_fault)); memset(reg_fault,0,sizeof(reg_fault)); mx_logic_reset();");
            foreach(var device in project.BoardDevices.Where(d=>d.Kind=="LED"&&d.Pins.TryGetValue("Signal",out int pin)&&project.Pins.First(p=>p.Pin==pin).InitialHigh!=d.ActiveLow))
                c.AppendLine($"    device_value[MX_DEVICE_{device.Name}]=1;");
            foreach(var reg in program.Registers)c.AppendLine($"    reg_value[MX_REG_{reg.Name}]={Num(reg.ResetValue)};");
            c.AppendLine($"    for(uint32_t t=0;t<={scenario.DurationMs}u;++t){{");
            foreach(var stimulus in scenario.Stimuli)
            {
                string target=stimulus.Register.Length>0?"reg":"device",index=stimulus.Register.Length>0?"MX_REG_"+stimulus.Register:"MX_DEVICE_"+stimulus.Device;
                c.AppendLine($"        if(t=={stimulus.AtMs}u){{ {target}_value[{index}]={Num(stimulus.Value)}; {target}_fault[{index}]={Fault(stimulus.Fault)}; }}");
            }
            c.AppendLine("        mx_logic_poll(t);");
            foreach(var assertion in scenario.Assertions.Where(a=>a.Kind is "Variable" or "Device"))
            {
                string op=assertion.Operator switch{"Eq"=>"==","Ne"=>"!=","Lt"=>"<","Le"=>"<=","Gt"=>">",_=>">="};
                string read=assertion.Kind=="Variable"?$"int32_t value=0; bool found=mx_logic_variable(\"{assertion.Name}\",&value);":
                    $"int32_t value={(assertion.Register.Length>0?"reg_value[MX_REG_"+assertion.Register+"]":"device_value[MX_DEVICE_"+assertion.Name+"]")}; bool found=true;";
                c.AppendLine($"        if(t=={assertion.AtMs}u){{ {read} check(found&&value {op} {Num(assertion.Expected)},\"{scenario.Name}\",t,\"{assertion.Name}\",value,{Num(assertion.Expected)}); }}");
            }
            c.AppendLine("    }\n}");
        }
        c.AppendLine("int main(void)\n{");
        foreach(var scenario in program.Scenarios)c.AppendLine($"    test_{scenario.Name}();");
        c.AppendLine("    return failures?1:0;\n}");
        return c.ToString();
    }

    public static async Task<NativeSimulationReport> RunAsync(ProjectConfig project,string compiler,string stagingRoot,Action<string>? progress=null,CancellationToken token=default)
    {
        if(string.IsNullOrWhiteSpace(compiler))compiler=FindCompiler()??throw new InvalidOperationException("请选择本机 gcc、clang 或 tcc 编译器。");
        compiler=Path.GetFullPath(compiler);
        if(!File.Exists(compiler))throw new IOException("本机 C 编译器不存在。");
        string dir=Path.Combine(Path.GetFullPath(stagingRoot),"native-"+Guid.NewGuid().ToString("N"));Export(project,dir);
        string executable=Path.Combine(dir,OperatingSystem.IsWindows()?"mx_virtual_test.exe":"mx_virtual_test");
        var args=new List<string>{"-std=c11","-O2","-Wall","-o",executable,"mx_logic.c","mx_virtual_test.c"};
        if(Path.GetFileNameWithoutExtension(compiler).Equals("tcc",StringComparison.OrdinalIgnoreCase))args.Remove("-O2");
        var build=await FirmwareVerification.RunProcessAsync(compiler,args,dir,progress,token);
        int assertions=project.Firmware!.Scenarios.Sum(s=>s.Assertions.Count(a=>a.Kind is "Variable" or "Device"));
        int skipped=project.Firmware.Scenarios.Sum(s=>s.Assertions.Count)-assertions;
        bool extension=project.Firmware.ExtensionCode.Length>0;
        if(build.ExitCode!=0||!File.Exists(executable))return new(false,false,assertions,skipped,extension,dir,build.Output+build.Error);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var result=await FirmwareVerification.RunProcessAsync(executable,[],dir,progress,timeout.Token);
        return new(true,assertions>0&&result.ExitCode==0,assertions,skipped,extension,dir,result.Output+result.Error);
    }
}
