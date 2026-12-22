using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ESP32CubeMX.Core;
using System.Text.Json;

namespace ESP32CubeMX.Desktop;

public sealed partial class MainWindow
{
    private FirmwareDesignResult? lastFirmwareDesign;
    private FirmwareSimulationReport? lastSimulation;
    private NativeSimulationReport? lastNativeSimulation;
    private string? simulationProjectSnapshot,designProjectSnapshot;
    private string firmwareRequirement="";

    private static FirmwareProgram TemplateProgram(ProjectConfig project)
    {
        var program=new FirmwareProgram{Description="周期计数与输出示例",Variables=new(){["count"]=0}};
        var job=new FirmwareJob{Name="control",PeriodMs=100,DeadlineMs=100,Steps=[new(){Op="Calc",Variable="count",A="count",B="1",Operator="Add"}]};
        var led=project.BoardDevices.FirstOrDefault(d=>d.Kind=="LED");
        if(led is not null)
        {
            program.Variables["level"]=0;
            job.Steps.Add(new(){Op="Calc",Variable="level",A="count",B="2",Operator="Mod"});
            job.Steps.Add(new(){Op="Write",Device=led.Name,A="level"});
        }
        program.Jobs.Add(job);
        program.Scenarios.Add(new(){Name="normal",DurationMs=200,Assertions=[new(){AtMs=200,Name="count",Expected=3}]});
        return program;
    }

    private async Task<FirmwareDesignResult> RunFirmwareDesignAsync(string requirement,bool compile,bool analyze,CancellationToken external=default)
    {
        var settings=AiSettingsStore.Load();settings.Validate();
        string before=SerializeProject();
        var copy=JsonSerializer.Deserialize<ProjectConfig>(before)!;
        string staging=Path.Combine(Path.GetTempPath(),"ESP32CubeMX","ai-builds");
        string executable=staticExecutable.Length>0?staticExecutable:FirmwareVerification.FindTool(staticTool)??"";
        if(analyze&&executable.Length==0)throw new InvalidOperationException("请在编译与静态检查页面选择已安装的 Cppcheck 或 clang-tidy。");
        var options=new FirmwareDesignOptions(compile||analyze,analyze?staticTool:"",analyze?executable:"");
        var result=await EngineeringOperation(t=>FirmwareAssistant.DesignAsync(copy,requirement,settings,options,staging,LogEngineering,t),external);
        lastFirmwareDesign=result;designProjectSnapshot=before;
        if(result.Succeeded&&result.Project is not null)
        {
            if(SerializeProject()!=before)throw new InvalidOperationException("AI 分析期间工程发生修改，请重新生成。候选结果已保留于本次报告。");
            project=result.Project;lastSimulation=result.Simulation;lastNativeSimulation=null;
            simulationProjectSnapshot=designProjectSnapshot=SerializeProject();EngineeringChanged();SetStatus("AI 业务固件设计已应用。");
        }
        else SetStatus("业务候选未通过验证，原工程已保留。");
        return result;
    }

    private void DrawFirmwareAssistant()
    {
        Section("AI 业务固件生成","输入产品需要实现的功能、控制逻辑、异常恢复条件和时序。AI 结合当前原理图、外设、BSP 和导入手册生成可移植 C 业务程序、仿真场景并根据诊断修复。");
        var requirement=new TextBox{Text=firmwareRequirement,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=105,MaxHeight=240,Watermark="例如：每 20ms 读取传感器，超过阈值点亮指示灯；连续三次读取失败进入安全状态，通信恢复后自动退出故障状态。"};
        requirement.TextChanged+=(_,_)=>firmwareRequirement=requirement.Text??"";
        var compile=new CheckBox{IsChecked=true,Content="实际 ESP-IDF 编译并修复"};
        bool available=staticExecutable.Length>0&&File.Exists(staticExecutable)||FirmwareVerification.FindTool(staticTool) is not null;
        var analyze=new CheckBox{Content="运行静态检查并修复",IsChecked=available};
        Add(requirement);Add(Fields(compile,analyze,Button("AI 生成并验证",async()=>
        {
            var result=await RunFirmwareDesignAsync(requirement.Text??"",compile.IsChecked==true,analyze.IsChecked==true);
            if(!result.Succeeded)DrawEngineeringPage();
        }),QuietButton("AI 配置",RequestAiSettingsAsync)));
        if(!available)Add(Sub("静态检查工具可在“编译与静态检查”中指定。"));
        if(lastFirmwareDesign is { } design&&designProjectSnapshot==SerializeProject())
        {
            Add(Card(new StackPanel{Spacing=5,Children={Heading(design.Succeeded?"候选程序已通过选定验证":"候选程序未通过验证"),Sub($"AI 请求 {design.Usage.Requests} 次 · 缓存命中率 {design.Usage.CacheRate?.ToString("0.0")??"未知"}%"),Sub(design.Directory)}}));
            foreach(var attempt in design.Attempts)
                Add(Card(Sub($"第 {attempt.Number} 轮 · {attempt.Stage} · {(attempt.Passed?"通过":"失败")}\n"+string.Join("\n",attempt.Diagnostics.Take(12)))));
        }
        Section("业务程序","周期任务、状态变量、寄存器及仿真测试随工程保存。可移植 C 代码将自动加入工程入口。");
        var firmware=project.Firmware;
        if(firmware is not null)
        {
            Add(Sub(firmware.Description));
            foreach(var job in firmware.Jobs)
                Add(Card(Sub($"{job.Name} · {job.PeriodMs} ms · 截止 {job.DeadlineMs} ms · 优先级 {job.Priority} · {FirmwareProgramRules.Walk(job.Steps).Count()} 个业务操作")));
            foreach(var register in firmware.Registers)
                Add(Card(Sub($"{register.Device}.{register.Name} · 0x{register.Address:X2} · {register.Width} B · {register.Access}\n{register.Evidence}")));
        }
        var editor=new TextBox{Text=JsonSerializer.Serialize(firmware??TemplateProgram(project),EngineeringJson),AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,FontFamily=new FontFamily("Consolas"),MinHeight=260,MaxHeight=500};
        var preview=new TextBox{IsReadOnly=true,AcceptsReturn=true,FontFamily=new FontFamily("Consolas"),TextWrapping=TextWrapping.NoWrap,MinHeight=220,MaxHeight=470};
        Add(Fields(Button("应用业务程序 JSON",()=>
        {
            var proposed=FirmwareAssistant.ParseProgram(editor.Text??"");
            var candidate=JsonSerializer.Deserialize<ProjectConfig>(SerializeProject())!;candidate.Firmware=proposed;
            var errors=ConfigValidator.Validate(candidate).Where(d=>d.Severity=="错误").ToArray();
            if(errors.Length>0)throw new InvalidOperationException(string.Join("\n",errors.Select(d=>d.Message)));
            project=candidate;EngineeringChanged();return Task.CompletedTask;
        }),QuietButton("载入示例",()=>{editor.Text=JsonSerializer.Serialize(TemplateProgram(project),EngineeringJson);return Task.CompletedTask;}),
            Button("查看可移植 C",()=>
            {
                if(project.Firmware is null)throw new InvalidOperationException("请先应用业务程序。");
                preview.Text=PortableFirmwareGenerator.RenderPortable(project)["mx_logic.c"];return Task.CompletedTask;
            }),QuietButton("清除业务程序",async()=>{if(await ConfirmAsync("清除 AI 业务程序","是否清除本工程的 AI 生成业务程序与仿真场景？")){project.Firmware=null;EngineeringChanged();}})));
        Add(editor);Add(preview);AddLog();
    }

    private void DrawSoftwareSimulation()
    {
        Section("软件仿真与故障注入","使用虚拟寄存器、数字输入与总线响应运行可移植业务流程，注入 NACK、超时、忙状态、数据损坏及延迟，检查变量、设备输出、截止时间和恢复条件。");
        if(project.Verification.EnableTargetAgent)Add(Button("关闭旧版板卡测试代理",()=>{project.Verification.EnableTargetAgent=false;EngineeringChanged();return Task.CompletedTask;}));
        if(project.Firmware is not { } program)
        {
            Add(Sub("尚无可执行的业务程序。可在 AI 业务固件页自动设计，或载入示例。"));
            Add(Button("打开 AI 业务固件",()=>{engineeringTabs.SelectedIndex=6;return Task.CompletedTask;}));return;
        }
        if(simulationProjectSnapshot!=SerializeProject()){lastSimulation=null;lastNativeSimulation=null;}
        var scenarios=new TextBox{Text=JsonSerializer.Serialize(program.Scenarios,EngineeringJson),AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,FontFamily=new FontFamily("Consolas"),MinHeight=220,MaxHeight=420};
        Add(Fields(Button("应用场景",()=>
        {
            var copy=JsonSerializer.Deserialize<ProjectConfig>(SerializeProject())!;
            copy.Firmware!.Scenarios=JsonSerializer.Deserialize<List<FirmwareScenario>>(scenarios.Text??"[]",EngineeringJson)??[];
            var errors=FirmwareProgramRules.Validate(copy).Where(d=>d.Severity=="错误").ToArray();
            if(errors.Length>0)throw new InvalidOperationException(string.Join("\n",errors.Select(d=>d.Message)));
            project=copy;lastSimulation=null;EngineeringChanged();return Task.CompletedTask;
        }),Button("运行全部场景",async()=>
        {
            var copy=JsonSerializer.Deserialize<ProjectConfig>(SerializeProject())!;
            string before=SerializeProject();
            lastSimulation=await EngineeringOperation(t=>Task.Run(()=>FirmwareSimulation.Run(copy,t),t));
            simulationProjectSnapshot=before;
            DrawEngineeringPage();
        }),Button("导出仿真报告",async()=>{if(lastSimulation is not null)await SaveEngineeringJson(lastSimulation,"firmware-simulation.json");}),
            QuietButton("添加场景",()=>
            {
                var name=program.Variables.Keys.FirstOrDefault();
                if(name is null)throw new InvalidOperationException("请先声明可断言的变量。");
                program.Scenarios.Add(new(){Name="case"+program.Scenarios.Count,DurationMs=200,Assertions=[new(){AtMs=200,Name=name,Expected=program.Variables[name]}]});EngineeringChanged();return Task.CompletedTask;
            })));
        foreach(var scenario in program.Scenarios)
            Add(Card(Sub($"{scenario.Name} · {scenario.DurationMs} ms · {scenario.Stimuli.Count} 个输入 / 故障事件 · {scenario.Assertions.Count} 项断言")));
        if(lastSimulation is { } report)
        {
            Add(Heading($"测试报告 · {report.Scenarios.Count(s=>s.Passed)}/{report.Scenarios.Count} 通过"));
            if(report.HasUnsimulatedExtension)Add(Sub("附加 C 扩展通过独立编译与静态检查验证，虚拟器件测试覆盖结构化程序。"));
            foreach(var scenario in report.Scenarios)
            {
                Add(Card(new StackPanel{Spacing=4,Children={Heading((scenario.Passed?"通过 · ":"失败 · ")+scenario.Name),Sub(scenario.Detail),
                    Sub(string.Join("\n",scenario.Assertions.Select(a=>$"{(a.Passed?"✓":"✗")} {a.AtMs} ms · {a.Kind} {a.Name} · 期望 {a.Operator} {a.Expected} · 得到 {a.Actual}"))),
                    Sub(string.Join("\n",scenario.Jobs.Select(j=>$"{j.Name} · {j.Runs} 次 · 最大响应 {j.MaxResponseUs} μs · 超期 {j.DeadlineMisses} 次")))}}));
            }
        }
        Section("场景 JSON","每条 Stimuli 按 AtMs 指定 Device、Register、Value、Fault、LatencyUs；Assertions 可检查 Variable、Device、DeadlineMisses、ResponseUs 或 Runs。");
        Add(scenarios);
        Section("本机 C 逻辑验证","使用 gcc、clang 或 tcc 编译生成的可移植 C 与虚拟器件测试入口，验证业务变量和输出断言。");
        var compiler=EngineeringField(NativeFirmwareSimulation.FindCompiler()??"",300);
        Add(Fields(Labeled("本机 C 编译器",compiler),Button("选择编译器",async()=>{if(await PickEngineeringFile("选择 C 编译器","*.exe") is string path)compiler.Text=path;}),
            Button("编译并运行 C 测试",async()=>
            {
                var copy=JsonSerializer.Deserialize<ProjectConfig>(SerializeProject())!;string before=SerializeProject();
                lastNativeSimulation=await EngineeringOperation(t=>NativeFirmwareSimulation.RunAsync(copy,compiler.Text??"",Path.Combine(Path.GetTempPath(),"ESP32CubeMX","simulation"),LogEngineering,t));
                simulationProjectSnapshot=before;DrawEngineeringPage();
            }),Button("导出 C 仿真工程",async()=>{if(await PickEngineeringFolder("选择空的 C 仿真工程目录") is string path)NativeFirmwareSimulation.Export(project,path);}),
            Button("导出 C 测试结果",async()=>{if(lastNativeSimulation is not null)await SaveEngineeringJson(lastNativeSimulation,"native-simulation.json");})));
        if(lastNativeSimulation is { } native)
        {
            Add(Card(Sub($"{(native.Passed?"通过":"失败")} · C 编译 {(native.Compiled?"成功":"失败")} · {native.Assertions} 项变量/设备断言 · {native.TimingAssertionsSkipped} 项时序断言由模型仿真负责\n{native.Directory}")));
            Add(new TextBox{IsReadOnly=true,AcceptsReturn=true,Text=native.Output,TextWrapping=TextWrapping.Wrap,MinHeight=100,MaxHeight=300});
        }
        AddLog();
    }

    private void DrawPeripheralReplacement()
    {
        Section("外设器件换型","保持业务引用的设备与寄存器语义名称，预览新型号、地址、时钟和寄存器的变化，并重新检查资源与业务程序。");
        var device=Choice(project.BoardDevices.Where(d=>d.Kind is "I2CRegister" or "SPI").Select(d=>d.Name));
        var model=EngineeringField("",220);var address=EngineeringField("",90);var rate=EngineeringField("",110);
        var registers=new TextBox{AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,FontFamily=new FontFamily("Consolas"),MinHeight=120,MaxHeight=280};
        void Select()
        {
            var selected=project.BoardDevices.FirstOrDefault(d=>d.Name==Value(device));
            model.Text=selected?.Model??"";address.Text="";rate.Text="";
            registers.Text=JsonSerializer.Serialize(project.Firmware?.Registers.Where(r=>r.Device==Value(device)).ToArray()??[],EngineeringJson);
        }
        device.SelectionChanged+=(_,_)=>Select();Select();
        PeripheralReplacementResult? proposal=null;string? snapshot=null;
        var result=new StackPanel{Spacing=6};
        Add(Fields(Labeled("板级器件",device),Labeled("新型号",model),Labeled("I²C 地址（可留空）",address),Labeled("总线速率 Hz（可留空）",rate),
            Button("从新手册匹配寄存器",()=>
            {
                var matched=PeripheralReplacement.MatchManualRegisters(project,Value(device),model.Text??"");
                registers.Text=JsonSerializer.Serialize(matched,EngineeringJson);
                SetStatus($"按寄存器语义名称匹配 {matched.Count} 项，请核对宽度、访问方式和位域。");return Task.CompletedTask;
            }),
            Button("预览换型影响",()=>
            {
                var replacement=JsonSerializer.Deserialize<List<FirmwareRegister>>(registers.Text??"[]",EngineeringJson)??[];
                int? a=string.IsNullOrWhiteSpace(address.Text)?null:FirmwareProgramRules.Literal(address.Text,out int n)?n:throw new ArgumentException("地址格式无效。");
                int? hz=string.IsNullOrWhiteSpace(rate.Text)?null:Number(rate);
                proposal=PeripheralReplacement.Plan(project,Value(device),model.Text??"",a,hz,replacement);snapshot=SerializeProject();result.Children.Clear();
                foreach(var m in proposal.Impacts)result.Children.Add(Card(Sub($"{m.State} · {m.Item} · {m.Source} → {m.Destination}\n{m.Detail}")));
                return Task.CompletedTask;
            }),Button("应用换型",async()=>
            {
                if(proposal is null||snapshot!=SerializeProject())throw new InvalidOperationException("请先预览当前换型。");
                if(proposal.Diagnostics.Any(d=>d.Severity=="错误"))throw new InvalidOperationException("换型存在配置错误，请先补全等价寄存器或外设配置。");
                if(proposal.Impacts.Any(d=>d.State=="待处理")&&!await ConfirmAsync("换型待确认","存在需核对的寄存器或数据宽度，是否应用当前配置？"))return;
                project=proposal.Project;EngineeringChanged();
            })));
        Add(Sub("新器件寄存器清单（语义名称保持一致，提供数据手册 SHA-256、页码与证据）。"));
        Add(registers);Add(result);
    }
}
