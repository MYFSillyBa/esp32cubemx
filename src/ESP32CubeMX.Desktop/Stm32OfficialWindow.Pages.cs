using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    private static readonly string[] Toolchains = ["CMake", "MDK-ARM", "EWARM", "Makefile", "STM32CubeIDE"];
    private static readonly string[] Compilers = ["GCC", "ST Arm Clang"];
    private static readonly string[] CopyModes = ["copy only", "copy all", "copy as reference"];
    private static readonly string[] MiddlewareNames =
    [
        "FREERTOS", "USB_DEVICE", "USB_HOST", "LWIP", "FATFS", "MBEDTLS", "THREADX", "AZRTOS",
        "OPENAMP", "PDM2PCM", "LIBJPEG", "STEMWIN", "TOUCHGFX", "X_CUBE_AI", "X_CUBE_AI_"
    ];

    private string? clockViewportDevice;
    private Avalonia.Vector clockViewportOffset;
    private Control BuildClockConfiguration()
    {
        if (device is null || project is null) return Card(Text("请先选择芯片。"));
        if(!string.Equals(clockViewportDevice, device.Entry.Id, StringComparison.Ordinal))
        { clockViewportDevice=device.Entry.Id; clockViewportOffset=default; _clockRestoreFocusId=null; }
        if(BuildScopedClockPreview() is {} scopedClock)return scopedClock;
        var graph=database.LoadClock(device,CurrentClockContext());
        var rcc=device.Peripherals.FirstOrDefault(p=>p.Name.Equals("RCC", StringComparison.OrdinalIgnoreCase));
        var profile=rcc is null?null:database.LoadProfile(rcc);
        var parameters=profile?.Parameters.ToArray()??Array.Empty<Stm32OfficialParameter>();
        // Never overlay queued requests onto official results: all values are from the same
        // real IOC snapshot. Legacy pending edits will be verified with the next transaction.
        var raw=string.IsNullOrEmpty(project.VerifiedIoc)?project.InitialIoc:project.VerifiedIoc;
        var fields=Stm32ClockReadback.Fields(raw);
        var focus=_clockRestoreFocusId;_clockRestoreFocusId=null;
        IReadOnlyDictionary<string,decimal?>? nativeReadbacks=null;
        if(project.ValidationSource=="Native"){
            try{nativeReadbacks=Stm32NativeClock.InspectNodes(database,device,raw);}
            catch(Exception ex) when(ex is InvalidOperationException or IOException or UnauthorizedAccessException){
                nativeReadbacks=new Dictionary<string,decimal?>(); // fail closed; keep the graph view and its recorded data.
            }
        }
        var view=new Stm32OfficialClockView(graph,parameters,fields,
            (action,focusId)=>_ = ApplyClockChangeAsync(action,focusId),
            (node,name,hz,focusId)=>_ = ResolveClockTargetAsync(graph,parameters,node,name,hz,focusId),
            ClockStatus,clockViewportOffset,offset=>clockViewportOffset=offset,profile?.SelectableModes??[],
            device.Entry.ReferenceName,restoreFocusId:focus,confirmedSnapshot:IsVerified,nativeReadbacks:nativeReadbacks);
        _clockView=view;
        var main=new DockPanel();
        var bar=new DockPanel {Margin=new Avalonia.Thickness(8,4),LastChildFill=true};
        var tools=new StackPanel {Orientation=Orientation.Horizontal,Spacing=6};
        _clockValidateButton=MakeButton("校验",async()=>{if(!busy)await ValidateAsync();},true);
        _clockResolveButton=MakeButton("解析时钟",()=>ApplyClockChangeAsync(new(Stm32OfficialActionKind.ClockResolve)));
        tools.Children.Add(_clockValidateButton);tools.Children.Add(_clockResolveButton);
        DockPanel.SetDock(tools,Dock.Right); bar.Children.Add(tools);
        var note=Text(ClockNoteText());
        Avalonia.Automation.AutomationProperties.SetAutomationId(note,"stm32-clock-transaction-note");
        _clockNote=note;
        note.VerticalAlignment=VerticalAlignment.Center;bar.Children.Add(note);
        DockPanel.SetDock(bar,Dock.Top); main.Children.Add(bar); main.Children.Add(view); return main;
    }

    private IReadOnlyDictionary<string,bool> CurrentClockContext()
    {
        var context=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase){{"S_LPBAM_CONF",false}};
        if(project is null||device is null)return context;
        if(project.TrustZoneMode is {} trust)
            context["S_SECURE"]=trust==Stm32TrustZoneProjectMode.WithTrustZone;
        else
        {
            string? selected=project.ContextProjectName??Stm32OfficialTrustZone.ReadSavedContext(project,device);
            if(!string.IsNullOrEmpty(selected))
            {
                var metadata=device.Properties.Where(p=>p.Key=="ContextProject"||p.Key.StartsWith("ContextProject[",StringComparison.Ordinal))
                    .Select(p=>p.Value).FirstOrDefault(p=>System.Text.RegularExpressions.Regex.IsMatch(p,@"(?:^|\|\s*|;\s*)Name="+
                        System.Text.RegularExpressions.Regex.Escape(selected)+@"(?:;|$)",System.Text.RegularExpressions.RegexOptions.CultureInvariant));
                if(metadata is not null)context["S_SECURE"]=System.Text.RegularExpressions.Regex.IsMatch(metadata,@"\bAttributes=[^;]*\bTZ\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                if(selected=="MonoOnDualCore")context["S_SINGLE_CORE"]=true;
                else if(selected=="DualCore")context["S_SINGLE_CORE"]=false;
            }
        }
        return context;
    }

    private Control BuildProjectManagement()
    {
        if (project is null || device is null) return Card(Text("请先选择芯片。"));
        var panel = Stack();
        panel.Children.Add(Text("工程管理", true));
        panel.Children.Add(Text($"系列：{device.Entry.Family} · 型号：{device.Entry.Line} · 封装：{device.Entry.Package}"));

        var nameBox = new TextBox { Text = project.Name };
        panel.Children.Add(Field("工程名", nameBox));

        var toolchain = new ComboBox { ItemsSource = Toolchains, SelectedItem = project.Toolchain };
        panel.Children.Add(Field("工具链", toolchain));

        var compiler = new ComboBox { ItemsSource = Compilers, SelectedItem = project.Compiler };
        panel.Children.Add(Field("编译器", compiler));

        var firmwareBox = new TextBox { Text = project.FirmwarePath };
        var browse = MakeButton("浏览固件包", async () =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择固件包目录" });
            if (folders.Count > 0) firmwareBox.Text = folders[0].TryGetLocalPath() ?? firmwareBox.Text;
        });
        panel.Children.Add(Field("固件包路径", Stack(firmwareBox, browse)));

        var split = new CheckBox { Content = "拆分外设文件", IsChecked = project.SplitPeripheralFiles };
        panel.Children.Add(split);

        var copy = new ComboBox { ItemsSource = CopyModes, SelectedItem = project.LibraryCopyMode };
        panel.Children.Add(Field("库复制模式", copy));

        panel.Children.Add(MakeButton("应用", () =>
        {
            EditProject(p =>
            {
                p.Name = nameBox.Text ?? p.Name;
                p.Toolchain = toolchain.SelectedItem as string ?? p.Toolchain;
                p.Compiler = compiler.SelectedItem as string ?? p.Compiler;
                p.FirmwarePath = firmwareBox.Text ?? p.FirmwarePath;
                p.SplitPeripheralFiles = split.IsChecked == true;
                p.LibraryCopyMode = copy.SelectedItem as string ?? p.LibraryCopyMode;
            });
            return Task.CompletedTask;
        }, true));

        panel.Children.Add(MakeButton("生成工程", async () => { await GenerateAsync(); RefreshWorkspace(); }));
        return Scroll(panel);
    }

    private Control BuildTools()
    {
        if (device is null) return Card(Text("请先选择芯片。"));
        var panel = Stack();
        panel.Children.Add(Text("工具", true));
        panel.Children.Add(Text($"数据库：{database.InstallationPath}"));
        panel.Children.Add(Text($"芯片：{device.Entry.Id} · {device.Entry.ReferenceName} · {device.Entry.Package}"));

        var pinList = new StackPanel { Spacing = 2 };
        foreach (var pin in device.Pins)
        {
            var assigned = PinAssignments.TryGetValue(pin.Name, out var sig) ? sig : "";
            pinList.Children.Add(Text($"{pin.Name} ({pin.Position}) {pin.Type} → {assigned}"));
        }
        panel.Children.Add(Text("引脚映射", true));
        panel.Children.Add(Scroll(pinList));

        panel.Children.Add(Text("动作列表", true));
        if (project is not null)
        {
            var actionList = new StackPanel { Spacing = 2 };
            foreach (var action in project.Actions)
            {
                var remove = MakeButton("移除", () =>
                {
                    EditProject(p => p.Actions.Remove(action));
                    RefreshWorkspace();
                    return Task.CompletedTask;
                });
                actionList.Children.Add(Stack(Text($"{action.Kind} {action.Target} {action.Name} {action.Value} {action.Extra}"), remove));
            }
            panel.Children.Add(Scroll(actionList));
        }

        panel.Children.Add(Text("IOC 预览", true));
        panel.Children.Add(Scroll(new TextBox { Text = project?.VerifiedIoc ?? project?.InitialIoc ?? "", IsReadOnly = true, AcceptsReturn = true, MinHeight = 160 }));

        panel.Children.Add(Text($"日志：{lastLog}"));
        panel.Children.Add(Text($"错误：{string.Join("; ", lastErrors)}"));

        panel.Children.Add(Text("高级动作", true));
        var kindCombo = new ComboBox { ItemsSource = Enum.GetValues<Stm32OfficialActionKind>().ToList(), SelectedItem = Stm32OfficialActionKind.IpParameter };
        var targetBox = new TextBox();
        var nameBox = new TextBox();
        var valueBox = new TextBox();
        var extraBox = new TextBox();
        panel.Children.Add(Field("动作类型", kindCombo));
        panel.Children.Add(Field("Target", targetBox));
        panel.Children.Add(Field("Name", nameBox));
        panel.Children.Add(Field("Value", valueBox));
        panel.Children.Add(Field("Extra", extraBox));
        panel.Children.Add(MakeButton("添加动作", () =>
        {
            if (kindCombo.SelectedItem is Stm32OfficialActionKind kind)
                AddActions([new Stm32OfficialAction(kind, targetBox.Text ?? "", nameBox.Text ?? "", valueBox.Text ?? "", extraBox.Text ?? "")]);
            return Task.CompletedTask;
        }, true));

        panel.Children.Add(MakeButton("导出引脚 CSV", async () =>
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "导出引脚 CSV", SuggestedFileName = "pins.csv" });
            if (file is null) return;
            var path = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) return;
            var lines = new List<string> { "Pin,Position,Type,Signal" };
            foreach (var pin in device.Pins)
                lines.Add($"{pin.Name},{pin.Position},{pin.Type},{(PinAssignments.TryGetValue(pin.Name, out var s) ? s : "")}");
            await File.WriteAllLinesAsync(path, lines);
        }));

        return Scroll(panel);
    }

    private Control BuildComponents()
    {
        if (device is null) return Card(Text("请先选择芯片。"));
        var panel = Stack();
        panel.Children.Add(Text("组件", true));

        foreach (var ip in device.Peripherals)
        {
            bool middleware = MiddlewareNames.Any(m => ip.Name.StartsWith(m, StringComparison.OrdinalIgnoreCase));
            var select = MakeButton("选择", () =>
            {
                selectedIp = ip.Instance;
                RefreshWorkspace();
                return Task.CompletedTask;
            });
            panel.Children.Add(Stack(Text($"{ip.Name} · {ip.Instance} · {ip.Version} · {(middleware ? "中间件" : "外设")}"), select));
        }

        panel.Children.Add(Text("固件包", true));
        var vendorBox = new TextBox();
        var packBox = new TextBox();
        var versionBox = new TextBox();
        var extraBox = new TextBox();
        panel.Children.Add(Field("Vendor", vendorBox));
        panel.Children.Add(Field("Pack", packBox));
        panel.Children.Add(Field("Version", versionBox));
        panel.Children.Add(Field("Class|Group|Variant", extraBox));
        panel.Children.Add(MakeButton("启用固件包", () =>
        {
            AddActions([new Stm32OfficialAction(Stm32OfficialActionKind.PackEnable, vendorBox.Text ?? "", packBox.Text ?? "", versionBox.Text ?? "", extraBox.Text ?? "")]);
            return Task.CompletedTask;
        }));
        panel.Children.Add(MakeButton("校验固件包", () =>
        {
            AddActions([new Stm32OfficialAction(Stm32OfficialActionKind.PackValidate)]);
            return Task.CompletedTask;
        }));

        return Scroll(panel);
    }

    private Control BuildDevelopment()
    {
        var panel = Stack();
        panel.Children.Add(Text("开发", true));
        var cmakeBox = new TextBox { Text = FirmwareVerification.FindTool("cmake") ?? "" };
        var uv4Box = new TextBox();
        panel.Children.Add(Field("CMake 可执行文件", cmakeBox));
        panel.Children.Add(Field("UV4.exe", uv4Box));

        var logBox = new TextBox { IsReadOnly = true, AcceptsReturn = true, MinHeight = 160 };

        async Task RunAsync(string exe, IEnumerable<string> args)
        {
            if (string.IsNullOrWhiteSpace(generatedDirectory) || !Directory.Exists(generatedDirectory))
            {
                await MessageAsync("开发", "请先生成工程。");
                return;
            }
            operation?.Cancel();
            operation = new CancellationTokenSource();
            SetBusy(true);
            try
            {
                var result = await FirmwareVerification.RunProcessAsync(exe, args, generatedDirectory,
                    line => Avalonia.Threading.Dispatcher.UIThread.Post(() => logBox.Text += line + "\n"), operation.Token);
                logBox.Text += $"退出码：{result.ExitCode}\n";
            }
            catch (Exception ex)
            {
                logBox.Text += $"错误：{ex.Message}\n";
            }
            finally
            {
                SetBusy(false);
            }
        }

        panel.Children.Add(MakeButton("CMake 构建", async () =>
        {
            var exe = cmakeBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) { await MessageAsync("开发", "未找到 CMake 可执行文件。"); return; }
            if (!Directory.Exists(Path.Combine(generatedDirectory, "build")))
                await RunAsync(exe, ["-S", ".", "-B", "build", "-G", "Ninja"]);
            await RunAsync(exe, ["--build", "build"]);
        }, true));

        panel.Children.Add(MakeButton("Keil 构建", async () =>
        {
            var exe = uv4Box.Text?.Trim();
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) { await MessageAsync("开发", "请提供 UV4.exe 路径。"); return; }
            var proj = Directory.EnumerateFiles(generatedDirectory, "*.uvprojx").FirstOrDefault();
            if (proj is null) { await MessageAsync("开发", "未找到生成的 .uvprojx。"); return; }
            await RunAsync(exe, ["-b", proj]);
        }));

        panel.Children.Add(logBox);
        return Scroll(panel);
    }
}
