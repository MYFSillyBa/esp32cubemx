using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ESP32CubeMX.Core;
using System.IO.Ports;
using System.Text.Json;

namespace ESP32CubeMX.Desktop;

public sealed partial class MainWindow
{
    private static readonly JsonSerializerOptions EngineeringJson=new(){WriteIndented=true,PropertyNameCaseInsensitive=true};
    private readonly TabControl engineeringTabs=new();
    private StackPanel engineeringContent=new(){Spacing=12};
    private readonly TextBox engineeringLog=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=230,MaxHeight=450};
    private CancellationTokenSource? engineeringCancellation;
    private TaskCompletionSource? engineeringCompletion;
    private HardwareTestReport? hardwareReport;
    private string? stm32Directory;
    private string staticTool="cppcheck",staticExecutable="";
    private static readonly string[] EngineeringPages=["器件手册","BSP 与业务","编译与静态检查","硬件在环","工程迁移","时序与可靠性"];

    private Control BuildEngineeringWorkspace()
    {
        foreach(string name in EngineeringPages)
        {
            var tab=Tab(name,new ContentControl());
            AutomationProperties.SetName(tab,name);
            engineeringTabs.Items.Add(tab);
        }
        engineeringTabs.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.Source,engineeringTabs)&&hasProject)DrawEngineeringPage();};
        engineeringTabs.SelectedIndex=0;
        Closed+=(_,_)=>engineeringCancellation?.Cancel();
        return engineeringTabs;
    }

    private void DrawEngineeringPage()
    {
        int index=engineeringTabs.SelectedIndex;
        if(!hasProject||index<0)return;
        foreach(var item in engineeringTabs.Items.OfType<TabItem>())
            if(item.Content is Border)item.Content=new ContentControl();
        engineeringContent.Children.Clear(); engineeringContent=new StackPanel{Spacing=12};
        switch(index)
        {
            case 0:DrawDatasheets();break;
            case 1:DrawBoardSupport();break;
            case 2:DrawBuildTools();break;
            case 3:DrawHardwareTools();break;
            case 4:DrawMigration();break;
            case 5:DrawTiming();break;
        }
        ((TabItem)engineeringTabs.Items[index]!).Content=PageCard(engineeringContent);
    }

    private void Section(string title,string text)
    {
        engineeringContent.Children.Add(Heading(title));engineeringContent.Children.Add(Sub(text));
    }
    private static TextBox EngineeringField(string? value="",double width=170)=>new(){Text=value,MinWidth=width};
    private static ComboBox Choice(IEnumerable<string> values,string? value=null)
    {
        string[] items=values.ToArray();return new(){ItemsSource=items,SelectedItem=items.Contains(value)?value:items.FirstOrDefault(),MinWidth=150};
    }
    private static string Value(ComboBox field)=>field.SelectedItem as string??"";
    private static int Number(TextBox field)=>int.Parse(field.Text??"0",System.Globalization.CultureInfo.InvariantCulture);
    private static double DecimalNumber(TextBox field)=>double.Parse(field.Text??"0",System.Globalization.CultureInfo.InvariantCulture);
    private static WrapPanel Fields(params Control[] controls)
    {
        var row=new WrapPanel();foreach(var c in controls){c.Margin=new Thickness(0,0,10,8);row.Children.Add(c);}return row;
    }
    private void Add(Control child)=>engineeringContent.Children.Add(child);
    private void EngineeringChanged(){MarkChanged();RefreshAll();DrawEngineeringPage();}
    private async Task<string?> PickEngineeringFile(string title,params string[] patterns)
    {
        var files=await StorageProvider.OpenFilePickerAsync(new(){Title=title,AllowMultiple=false,FileTypeFilter=[new(title){Patterns=patterns}]});
        return files.FirstOrDefault()?.TryGetLocalPath();
    }
    private async Task<string?> PickEngineeringFolder(string title)
    {
        var folders=await StorageProvider.OpenFolderPickerAsync(new(){Title=title,AllowMultiple=false});
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }
    private async Task SaveEngineeringJson(object result,string name,string extension="json")
    {
        var file=await StorageProvider.SaveFilePickerAsync(new(){Title="导出工程报告",SuggestedFileName=name,DefaultExtension=extension,FileTypeChoices=[new(extension.ToUpperInvariant()){Patterns=["*."+extension]}]});
        if(file?.TryGetLocalPath() is string path)File.WriteAllText(path,JsonSerializer.Serialize(result,EngineeringJson));
    }
    private void LogEngineering(string line)=>Dispatcher.UIThread.Post(()=>
    {
        string old=engineeringLog.Text??"";
        if(old.Length>100000)old=old[^80000..];
        engineeringLog.Text=old+line+Environment.NewLine;engineeringLog.CaretIndex=engineeringLog.Text.Length;
    });
    private async Task<T> EngineeringOperation<T>(Func<CancellationToken,Task<T>> operation,CancellationToken external=default)
    {
        if(engineeringCancellation is not null)throw new InvalidOperationException("已有工程验证任务正在运行。");
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(external);
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engineeringCancellation=cancellation;engineeringCompletion=completion;engineeringLog.Text="";
        try{return await operation(cancellation.Token);}
        catch(Exception error){LogEngineering(error.Message);throw;}
        finally{engineeringCancellation=null;engineeringCompletion=null;completion.TrySetResult();}
    }
    private async Task StopEngineeringAsync()
    {
        var completion=engineeringCompletion;engineeringCancellation?.Cancel();
        if(completion is not null)await completion.Task;
    }
    private void AddLog()
    {
        Add(QuietButton("停止当前任务",()=>{engineeringCancellation?.Cancel();return Task.CompletedTask;}));
        Add(engineeringLog);
    }

    private void DrawDatasheets()
    {
        Section("器件手册知识库","导入可搜索 PDF 或文本，检索数据手册的页码、原文、寄存器和时序参数。AI 分析使用已配置的模型及相关手册片段。");
        var part=EngineeringField();var query=EngineeringField("pin register timing",280);
        Add(Fields(Labeled("器件完整型号",part),Button("导入器件手册",async()=>
        {
            if(await PickEngineeringFile("选择器件手册","*.pdf","*.txt","*.md","*.csv") is not string path)return;
            var current=project;string model=part.Text??"";
            var reference=await Task.Run(()=>DatasheetLibrary.Import(path,model));
            if(!ReferenceEquals(current,project))return;
            current.Datasheets.RemoveAll(d=>d.Sha256==reference.Sha256);
            current.Datasheets.Add(reference);EngineeringChanged();
        })));
        var documents=project.Datasheets.ToArray();
        var list=new ComboBox{ItemsSource=documents.Select(d=>$"{d.Part} · {d.DocumentName} · {d.PageCount} 页").ToArray(),SelectedIndex=documents.Length>0?0:-1,MinWidth=300};
        var output=new StackPanel{Spacing=8};
        DatasheetReference Selected()=>list.SelectedIndex>=0?documents[list.SelectedIndex]:throw new InvalidOperationException("请先导入并选择手册。");
        void Results()
        {
            output.Children.Clear();
            if(list.SelectedIndex<0)return;
            var document=Selected();
            foreach(var fact in document.Facts)
            {
                var verify=new CheckBox{Content=$"{fact.Kind} · {fact.Name} · {fact.Value} · 第 {fact.Page} 页",IsChecked=fact.Verified};
                verify.Click+=(_,_)=>{int i=document.Facts.IndexOf(fact);if(i>=0){document.Facts[i]=fact with{Verified=verify.IsChecked==true};MarkChanged();}};
                output.Children.Add(Card(new StackPanel{Spacing=4,Children={verify,Sub(fact.Evidence)}}));
            }
        }
        Add(Fields(Labeled("已导入资料",list),Labeled("关键词 / 分析目标",query),Button("检索原文",()=>
        {
            output.Children.Clear();foreach(var item in DatasheetLibrary.Search(Selected(),query.Text??""))output.Children.Add(Card(Sub($"第 {item.Page} 页\n{item.Text}")));return Task.CompletedTask;
        }),Button("AI 提取参数",async()=>
        {
            var document=Selected();var current=project;var settings=AiSettingsStore.Load();settings.Validate();
            var analysis=await EngineeringOperation(t=>DatasheetLibrary.AnalyzeAsync(document,query.Text??"",settings,t));
            if(!ReferenceEquals(current,project))return;
            document.Facts=document.Facts.Concat(analysis.Facts).DistinctBy(f=>(f.Name,f.Value,f.Page)).ToList();MarkChanged();Results();
            SetStatus($"提取 {analysis.Facts.Count} 条有原文证据的候选参数，拒绝 {analysis.Rejected.Count} 条。");
        }),QuietButton("移除资料",()=>{project.Datasheets.Remove(Selected());EngineeringChanged();return Task.CompletedTask;})));
        list.SelectionChanged+=(_,_)=>Results();Add(output);Results();
    }

    private void DrawBoardSupport()
    {
        Section("板级驱动与业务逻辑","根据原理图识别和外设设置生成板级 API。设备名使用 C 标识符，修改引脚时填写实际 GPIO 编号。");
        Add(Fields(Button("识别板级设备",()=>
        {
            var inferred=BoardSupport.Infer(project);project.BoardDevices.RemoveAll(d=>d.AutoDiscovered);
            project.BoardDevices.AddRange(inferred.Where(d=>project.BoardDevices.All(x=>x.Name!=d.Name)));EngineeringChanged();return Task.CompletedTask;
        }),Button("添加板级设备",()=>{project.BoardDevices.Add(new(){Name="device"+project.BoardDevices.Count});EngineeringChanged();return Task.CompletedTask;})));
        foreach(var device in project.BoardDevices.ToArray())
        {
            var name=EngineeringField(device.Name);var kind=Choice(BoardSupport.DeviceKinds,device.Kind);var model=EngineeringField(device.Model);var reference=EngineeringField(device.Reference,80);
            var bus=EngineeringField(device.BusInstance,100);var busDevice=EngineeringField(device.BusDevice);var pins=EngineeringField(string.Join(",",device.Pins.Select(p=>$"{p.Key}={p.Value}")),220);
            var low=new CheckBox{Content="低电平有效",IsChecked=device.ActiveLow};
            Add(Card(new StackPanel{Spacing=6,Children={Heading(device.Name+" · "+device.Kind),Sub(device.Evidence),
                Fields(Labeled("名称",name),Labeled("设备类型",kind),Labeled("型号",model),Labeled("位号",reference),Labeled("总线实例",bus),Labeled("总线设备名",busDevice),Labeled("引脚（如 Signal=4）",pins),low),
                Fields(Button("应用设备",()=>
                {
                    var mapping=(pins.Text??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Select(p=>p.Split('=',2)).ToDictionary(p=>p[0].Trim(),p=>int.Parse(p[1]));
                    device.Name=name.Text??"";device.Kind=Value(kind);device.Model=model.Text??"";device.Reference=reference.Text??"";device.BusInstance=bus.Text??"";device.BusDevice=busDevice.Text??"";device.Pins=mapping;device.ActiveLow=low.IsChecked==true;device.AutoDiscovered=false;
                    EngineeringChanged();return Task.CompletedTask;
                }),QuietButton("删除",()=>{project.BoardDevices.Remove(device);EngineeringChanged();return Task.CompletedTask;}))}}));
        }
        Section("业务动作","生成定期执行的业务入口，包括 LED 闪烁、按键控制、ADC、模拟开关扫描、I²C 寄存器读取和串口回显。");
        Add(Button("添加业务动作",()=>{project.ApplicationActions.Add(new(){Name="action"+project.ApplicationActions.Count});EngineeringChanged();return Task.CompletedTask;}));
        foreach(var action in project.ApplicationActions.ToArray())
        {
            var name=EngineeringField(action.Name);var kind=Choice(BoardSupport.ActionKinds,action.Kind);var devices=project.BoardDevices.Select(d=>d.Name).Prepend("").ToArray();
            var input=Choice(devices,action.Device);var output=Choice(devices,action.OutputDevice);
            var period=EngineeringField(action.PeriodMs.ToString(),85);var register=EngineeringField(action.Register.ToString(),80);var value=EngineeringField(action.Value.ToString(),80);
            Add(Card(Fields(Labeled("动作名称",name),Labeled("类型",kind),Labeled("设备",input),Labeled("输出设备",output),Labeled("周期 ms",period),Labeled("寄存器",register),Labeled("值 / 通道",value),
                Button("应用动作",()=>
                {
                    int p=Number(period),r=Number(register),v=Number(value);action.Name=name.Text??"";action.Kind=Value(kind);action.Device=Value(input);action.OutputDevice=Value(output);action.PeriodMs=p;action.Register=r;action.Value=v;EngineeringChanged();return Task.CompletedTask;
                }),QuietButton("删除",()=>{project.ApplicationActions.Remove(action);EngineeringChanged();return Task.CompletedTask;}))));
        }
        foreach(var d in BoardSupport.Validate(project))Add(Sub(d.Severity+" · "+d.Message));
    }

    private async Task<FirmwareBuildReport?> BuildEngineeringAsync(CancellationToken external=default)
    {
        if(ConfigValidator.Validate(project).Any(d=>d.Severity=="错误"))throw new InvalidOperationException("请先解决工程配置错误。");
        await Generate();
        if(generatedDirectory is not string directory||!File.Exists(Path.Combine(directory,"project.espmx")))return null;
        var report=await EngineeringOperation(t=>FirmwareVerification.BuildAsync(directory,LogEngineering,t),external);
        LogEngineering(report.Succeeded?$"编译成功 · {report.Seconds:0.0} 秒 · {report.Artifact}":"编译失败 · "+report.ExitCode);
        foreach(var d in report.Diagnostics)LogEngineering($"{d.Severity} {d.File}:{d.Line} {d.Message}");
        SetStatus(report.Succeeded?"固件编译成功。":"固件编译失败，查看日志。");return report;
    }
    private async Task<StaticAnalysisReport> StaticEngineeringAsync(CancellationToken external=default)
    {
        string directory=generatedDirectory??throw new InvalidOperationException("请先生成并编译工程。");
        var report=await EngineeringOperation(t=>FirmwareVerification.AnalyzeAsync(directory,staticTool,staticExecutable,LogEngineering,t),external);
        LogEngineering(report.Message);foreach(var d in report.Diagnostics)LogEngineering($"{d.Severity} {d.File}:{d.Line} {d.Message}");
        return report;
    }
    private void DrawBuildTools()
    {
        Section("固件构建与静态分析","通过已选 ESP-IDF 执行实际构建，保存构建日志及诊断。Cppcheck / clang-tidy 基于编译数据库检查生成的源码和用户代码。");
        var tool=Choice(["cppcheck","clang-tidy"],staticTool);var executable=EngineeringField(staticExecutable,300);
        tool.SelectionChanged+=(_,_)=>{staticTool=Value(tool);staticExecutable="";executable.Text="";};
        executable.TextChanged+=(_,_)=>staticExecutable=executable.Text??"";
        Add(Fields(Button("生成并编译固件",async()=>{await BuildEngineeringAsync();}),Labeled("静态分析工具",tool),Labeled("可执行文件（留空自动检测）",executable),Button("选择工具",async()=>{if(await PickEngineeringFile("选择静态检查工具","*.exe") is string path)executable.Text=path;}),Button("开始静态检查",async()=>{await StaticEngineeringAsync();})));
        AddLog();
    }

    private void DrawHardwareTools()
    {
        Section("硬件在环测试","测试固件通过专用 UART 响应测试指令。启用代理后生成并编译，确认连接的测试板再烧录。GPIO 回环需要正确连接输入与输出，复位测试需显式启用。");
        var config=project.Verification;
        var enabled=new CheckBox{Content="在生成固件中启用测试代理",IsChecked=config.EnableTargetAgent};
        var reset=new CheckBox{Content="允许软件复位测试",IsChecked=config.AllowResetTest};
        var uart=Choice(ConfigValidator.EffectivePeripherals(project).Where(p=>p.Kind=="UART").Select(p=>p.Instance),config.TestUart);
        var writable=EngineeringField(string.Join(",",config.WritableTestPins),210);
        Add(Fields(enabled,reset,Labeled("测试 UART",uart),Labeled("允许写入 GPIO（逗号分隔）",writable),
            Button("应用测试配置",()=>
            {
                var pinList=(writable.Text??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).Distinct().ToList();
                config.EnableTargetAgent=enabled.IsChecked==true;config.AllowResetTest=reset.IsChecked==true;config.TestUart=Value(uart);config.WritableTestPins=pinList;EngineeringChanged();return Task.CompletedTask;
            })));
        Add(Sub("I2cRecovery：GPIO 栏填写总线号，期望栏填写实际从机地址，回环输出栏填写确认空闲的 7 位地址（十进制）；测试正常访问、NACK 和恢复。"));
        Add(Button("添加测试用例",()=>{config.HardwareTests.Add(new(){Name="test"+config.HardwareTests.Count});EngineeringChanged();return Task.CompletedTask;}));
        foreach(var test in config.HardwareTests.ToArray())
        {
            var name=EngineeringField(test.Name);var kind=Choice(HardwareVerification.TestKinds,test.Kind);var pin=EngineeringField(test.Pin.ToString(),70);var output=EngineeringField(test.OutputPin.ToString(),70);
            var value=EngineeringField(test.Value.ToString(),70);var min=EngineeringField(test.Minimum.ToString(),70);var max=EngineeringField(test.Maximum.ToString(),70);
            var iterations=EngineeringField(test.Iterations.ToString(),70);var timeout=EngineeringField(test.TimeoutMs.ToString(),85);
            Add(Card(Fields(Labeled("名称",name),Labeled("测试类型",kind),Labeled("GPIO",pin),Labeled("回环输出",output),Labeled("期望 / 任务序号",value),Labeled("最小值",min),Labeled("最大值",max),Labeled("次数",iterations),Labeled("超时 ms",timeout),
                Button("应用测试",()=>
                {
                    int p=Number(pin),o=Number(output),v=Number(value),a=Number(min),b=Number(max),i=Number(iterations),t=Number(timeout);
                    test.Name=name.Text??"";test.Kind=Value(kind);test.Pin=p;test.OutputPin=o;test.Value=v;test.Minimum=a;test.Maximum=b;test.Iterations=i;test.TimeoutMs=t;EngineeringChanged();return Task.CompletedTask;
                }),QuietButton("删除",()=>{config.HardwareTests.Remove(test);EngineeringChanged();return Task.CompletedTask;}))));
        }
        var port=Choice(SerialPort.GetPortNames().Order());
        Add(Fields(Labeled("测试板串口",port),QuietButton("刷新串口",()=>{port.ItemsSource=SerialPort.GetPortNames().Order().ToArray();port.SelectedIndex=0;return Task.CompletedTask;}),
            Button("烧录已编译固件",async()=>
            {
                string directory=generatedDirectory??throw new InvalidOperationException("请先编译固件。");
                string selected=Value(port);if(selected.Length==0)throw new InvalidOperationException("请选择测试板串口。");
                var saved=ProjectStore.Load(Path.Combine(directory,"project.espmx"));
                if(HardwareVerification.Fingerprint(saved)!=HardwareVerification.Fingerprint(project))throw new InvalidOperationException("工程配置已修改，请重新编译。");
                if(!await ConfirmAsync("烧录测试板",$"确认 {selected} 连接的是允许覆盖固件的目标测试板？"))return;
                int exit=await EngineeringOperation(t=>FirmwareVerification.FlashAsync(directory,selected,LogEngineering,t));LogEngineering(exit==0?"烧录完成。":"烧录失败："+exit);
            }),Button("运行在环测试",async()=>
            {
                string selected=Value(port);if(selected.Length==0)throw new InvalidOperationException("请选择测试板串口。");
                if(!await ConfirmAsync("运行硬件测试",$"确认 {selected} 测试板的接线正确，允许执行所配置的测试动作？"))return;
                var copy=JsonSerializer.Deserialize<ProjectConfig>(JsonSerializer.Serialize(project,EngineeringJson),EngineeringJson)!;
                hardwareReport=await EngineeringOperation(async t=>
                {
                    using var transport=new SerialHardwareTransport(selected,HardwareVerification.BaudRate(copy));
                    return await HardwareVerification.RunAsync(copy,transport,LogEngineering,t);
                });LogEngineering($"在环测试结果 · {hardwareReport.Tests.Count(x=>x.Passed)}/{hardwareReport.Tests.Count} 通过");
            }),Button("导出测试报告",async()=>{if(hardwareReport is not null)await SaveEngineeringJson(hardwareReport,"hardware-test.json");})));
        foreach(var d in HardwareVerification.Validate(project))Add(Sub(d.Severity+" · "+d.Message));
        AddLog();
    }

    private void DrawMigration()
    {
        Section("跨芯片工程迁移","预览 GPIO、外设、DMA、中断、时钟、RTOS 和板级设备的迁移结果。目标工程单独保存，原工程保持可恢复。");
        var target=Choice(ChipCatalog.All.Select(c=>c.Target),project.Target);var package=Choice(PackageCatalog.ForTarget(Value(target)).Select(p=>p.Id),project.PackageId);
        var sdk=Choice(SdkRunner.DiscoverAll().Select(s=>s.Path),project.SdkPath);var results=new StackPanel{Spacing=5};
        target.SelectionChanged+=(_,_)=>{package.ItemsSource=PackageCatalog.ForTarget(Value(target)).Select(p=>p.Id).ToArray();package.SelectedIndex=0;};
        EspMigrationResult? esp=null;Stm32MigrationResult? stm=null;string? snapshotAtPlan=null;
        void Show(IEnumerable<MigrationMapping> mappings,IEnumerable<Diagnostic>? diagnostics=null)
        {
            results.Children.Clear();foreach(var m in mappings)results.Children.Add(Card(Sub($"{m.State} · {m.Item} · {m.Source} → {m.Destination}\n{m.Detail}")));
            if(diagnostics is not null)foreach(var d in diagnostics)results.Children.Add(Sub(d.Severity+" · "+d.Message));
        }
        Add(Fields(Labeled("目标 ESP 系列",target),Labeled("具体封装",package),Labeled("目标 SDK",sdk),
            Button("预览 ESP 迁移",()=>{esp=EspMigration.Plan(project,Value(target),Value(package),Value(sdk));snapshotAtPlan=SerializeProject();Show(esp.Mappings,esp.Diagnostics);return Task.CompletedTask;}),
            Button("保存迁移工程",async()=>
            {
                if(esp is null||snapshotAtPlan!=SerializeProject())throw new InvalidOperationException("请先预览当前工程的迁移结果。");
                var file=await StorageProvider.SaveFilePickerAsync(new(){Title="保存迁移后的新工程",SuggestedFileName=esp.Project.Name+".espmx",DefaultExtension="espmx"});
                if(file?.TryGetLocalPath() is string path)ProjectStore.Save(esp.Project,path);
            })));
        Section("STM32F407VG（LQFP100）","生成 STM32CubeF4 HAL / CMSIS 工程、CMake 工具链及迁移清单。未能适配的功能在报告内逐项列出。");
        var hal=EngineeringField("",300);
        Add(Fields(Button("预览 STM32 迁移",()=>{stm=Stm32Migration.Plan(project);snapshotAtPlan=SerializeProject();Show(stm.Mappings);return Task.CompletedTask;}),
            Button("导出 STM32 工程",async()=>
            {
                if(stm is null||snapshotAtPlan!=SerializeProject())throw new InvalidOperationException("请先预览当前工程的 STM32 迁移结果。");
                if(await PickEngineeringFolder("选择空的 STM32 工程目录") is string path){Stm32Migration.Export(project,stm,path);stm32Directory=path;SetStatus("STM32 工程导出完成。");}
            }),Labeled("STM32CubeF4 SDK 路径",hal),Button("选择 SDK",async()=>{if(await PickEngineeringFolder("选择 STM32CubeF4 SDK") is string path)hal.Text=path;}),
            Button("编译 STM32 工程",async()=>
            {
                string dir=stm32Directory??throw new InvalidOperationException("请先导出 STM32 工程。");string sdkPath=hal.Text??"";
                if(!Directory.Exists(sdkPath))throw new InvalidOperationException("请选择 STM32CubeF4 SDK。");
                await EngineeringOperation(async t=>
                {
                    var configure=await FirmwareVerification.RunProcessAsync("cmake",["-S",dir,"-B",Path.Combine(dir,"build"),"-G","Ninja","-DCMAKE_TOOLCHAIN_FILE="+Path.Combine(dir,"arm-gcc.cmake"),"-DSTM32_CUBE_F4_PATH="+sdkPath],dir,LogEngineering,t);
                    if(configure.ExitCode!=0)return configure.ExitCode;
                    var build=await FirmwareVerification.RunProcessAsync("cmake",["--build",Path.Combine(dir,"build")],dir,LogEngineering,t);LogEngineering("STM32 构建退出码 "+build.ExitCode);return build.ExitCode;
                });
            })));
        Add(results);AddLog();
    }

    private void DrawTiming()
    {
        Section("FreeRTOS 实时性分析","配置周期、截止时间、最坏执行时间、阻塞和释放抖动。对固定优先级、绑定核心的周期任务计算响应时间；未测量的参数需实机确认。");
        var irq=EngineeringField(project.Verification.InterruptBudgetUs.ToString(),110);
        Add(Fields(Labeled("中断干扰预算 μs",irq),Button("应用预算",()=>{project.Verification.InterruptBudgetUs=Number(irq);EngineeringChanged();return Task.CompletedTask;})));
        foreach(var task in project.Tasks.ToArray())
        {
            var period=EngineeringField(task.PeriodMs.ToString(),100);var deadline=EngineeringField(task.DeadlineMs.ToString(),100);var wcet=EngineeringField(task.WorstExecutionUs.ToString(),100);var blocking=EngineeringField(task.BlockingUs.ToString(),100);var jitter=EngineeringField(task.ReleaseJitterUs.ToString(),100);
            Add(Card(new StackPanel{Spacing=5,Children={Heading($"{task.Name} · 核心 {task.Core} · 优先级 {task.Priority}"),Fields(Labeled("周期 ms",period),Labeled("截止 ms",deadline),Labeled("WCET μs",wcet),Labeled("阻塞 μs",blocking),Labeled("释放抖动 μs",jitter),
                Button("应用时序",()=>{int p=Number(period),d=Number(deadline),w=Number(wcet),b=Number(blocking),j=Number(jitter);task.PeriodMs=p;task.DeadlineMs=d;task.WorstExecutionUs=w;task.BlockingUs=b;task.ReleaseJitterUs=j;EngineeringChanged();return Task.CompletedTask;}))}}));
        }
        var analysis=RtosTiming.Analyze(project);
        foreach(var item in analysis)Add(Card(Sub($"{item.State} · {item.Name} · 响应 {item.ResponseUs?.ToString()??"待测"} μs / 截止 {item.DeadlineUs} μs · 利用率 {item.Utilization:P1}\n{item.Detail}")));
        Add(Button("导出时序分析",()=>SaveEngineeringJson(analysis,"rtos-timing.json")));
        Section("实测时序与故障恢复","支持导入 RTOS 测量 CSV、示波器/逻辑分析仪边沿 CSV 和故障恢复 CSV，按给定阈值检查频率、抖动和恢复时间。");
        Add(Sub("边沿 CSV：TimestampUs,Level；故障 CSV：Fault,InjectedUs,RecoveredUs,Success；任务 CSV：Task,Count,MaxExecutionUs,MaxResponseUs,MaxJitterUs,DeadlineMisses,StackWatermark。"));
        var hz=EngineeringField("1000",90);var tolerance=EngineeringField("5",90);var maxJitter=EngineeringField("10",90);var maxRecovery=EngineeringField("1000",90);
        var report=new TextBox{IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=140,MaxHeight=400};object? result=null;
        void Display(object value){result=value;report.Text=JsonSerializer.Serialize(value,EngineeringJson);}
        Add(Fields(Button("导入 RTOS 采样",async()=>{if(await PickEngineeringFile("选择任务时序 CSV","*.csv") is string path)Display(RtosTiming.ReadTrace(path));}),
            Labeled("期望 Hz",hz),Labeled("频率容差 %",tolerance),Labeled("最大抖动 μs",maxJitter),Button("分析脉冲采样",async()=>{if(await PickEngineeringFile("选择边沿 CSV","*.csv") is string path)Display(ReliabilityAnalysis.AnalyzePulseCsv(path,DecimalNumber(hz),DecimalNumber(tolerance),DecimalNumber(maxJitter)));}),
            Labeled("恢复上限 ms",maxRecovery),Button("分析故障恢复",async()=>{if(await PickEngineeringFile("选择故障 CSV","*.csv") is string path)Display(ReliabilityAnalysis.AnalyzeFaultCsv(path,DecimalNumber(maxRecovery)));}),
            Button("导出实测分析",async()=>{if(result is not null)await SaveEngineeringJson(result,"reliability-report.json");})));
        Add(report);
    }
}
