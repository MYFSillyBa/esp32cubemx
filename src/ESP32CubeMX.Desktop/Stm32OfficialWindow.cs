using System.Collections.ObjectModel;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow : Window
{
    private readonly Stm32OfficialDatabase database;
    private readonly Stm32NativeEngine engine;
    private Stm32OfficialProject? project;
    private Stm32OfficialDevice? device;
    private string? projectFile;
    private string? previewOriginalFile;
    private static bool InManagedGenerationDirectory(string path)
    {
        var folder=Path.GetDirectoryName(Path.GetFullPath(path));
        return folder is not null && File.Exists(Path.Combine(folder,".secubemx-native","manifest.json"));
    }
    private string? selectedPin;
    private string? selectedIp;
    private string? selectedClock;
    private string generatedDirectory = "";
    private string lastLog = "";
    private IReadOnlyList<string> lastErrors = [];
    private bool dirty;
    private CancellationTokenSource? operation;
    private readonly Stack<Stm32OfficialProject> undo = new(), redo = new();

    private readonly TextBlock statusText = new() { Foreground = Ui.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock titleText = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Ui.Ink };
    private readonly TextBlock subtitleText = new() { FontSize = 11.5, Foreground = Ui.Muted };
    private readonly ContentControl pageHost = new();
    private readonly List<Button> navButtons = [];
    private readonly List<Button> toolbarButtons = [];
    private Button? cancelButton;
    private string activePage = "pins";
    private bool busy;
    private bool closingApproved;

    public Stm32OfficialWindow(Stm32OfficialDatabase db, string? path = null)
    {
        database = db ?? throw new ArgumentNullException(nameof(db));
        engine = new Stm32NativeEngine(database);
        Title = "SECubemx Native Preview — STM32 原生配置";
        Icon = Ui.AppIcon;
        Width = 1500; Height = 900; MinWidth = 1100; MinHeight = 700;
        Background = Ui.Page; Foreground = Ui.Ink;
        FontFamily = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        Content = BuildShell();
        Closing += OnClosingAsync;
        Opened += async (_, _) => await InitializeAsync(path);
    }

    private bool IsVerified => project is not null && project.ValidationSource=="Native" && !string.IsNullOrEmpty(project.VerifiedIoc)
        && string.Equals(project.VerifiedFingerprint, Stm32OfficialProjectStore.Fingerprint(project), StringComparison.Ordinal);

    private IReadOnlyDictionary<string, string> IocValues =>
        project is null || string.IsNullOrEmpty(project.VerifiedIoc)
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : Stm32IocDocument.Parse(project.VerifiedIoc);

    private IReadOnlyDictionary<string, string> PinAssignments => project is null ? new Dictionary<string,string>() : Stm32OfficialPinEditing.Assignments(project);

    private Control BuildShell()
    {
        var root = new Grid { RowDefinitions = new("Auto,Auto,Auto,*,28") };
        root.Children.Add(BuildBrand());
        var toolbar = BuildToolbar(); Grid.SetRow(toolbar, 1); root.Children.Add(toolbar);
        var nav = BuildNav(); Grid.SetRow(nav, 2); root.Children.Add(nav);
        Grid.SetRow(pageHost, 3); root.Children.Add(pageHost);
        var footer = new Border
        {
            Background = Brush.Parse("#F1F6F8"), BorderBrush = Ui.Edge, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 4), Child = statusText
        };
        Grid.SetRow(footer, 4); root.Children.Add(footer);
        return root;
    }

    private Control BuildBrand()
    {
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new Thickness(16, 10) };
        var logo = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(9), Background = Brushes.Transparent,
            Child = new Image { Source = Ui.AppBitmap, Stretch = Stretch.Uniform }, ClipToBounds = true
        };
        var mark = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        mark.Children.Add(logo);
        mark.Children.Add(new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { titleText, subtitleText } });
        grid.Children.Add(mark);
        var back = MakeButton("返回", async () => { Close(); await Task.CompletedTask; });
        back.HorizontalAlignment = HorizontalAlignment.Right; back.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(back, 1); grid.Children.Add(back);
        return new Border { Background = Brush.Parse("#F7FBFC"), BorderBrush = Ui.Edge, BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
    }

    private Control BuildToolbar()
    {
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new Thickness(10, 7) };
        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        void Add(Button b) { b.Margin = new Thickness(0, 0, 6, 0); toolbarButtons.Add(b); actions.Children.Add(b); }
        Add(MakeButton("新建", NewProjectAsync));
        Add(MakeButton("打开", OpenProjectAsync));
        Add(MakeButton("保存", SaveProjectAsync));
        Add(MakeButton("撤销", UndoAsync));
        Add(MakeButton("重做", RedoAsync));
        Add(MakeButton("校验", ValidateAsync, true));
        Add(MakeButton("导出 IOC", ExportIocAsync));
        Add(MakeButton("生成", GenerateAsync, true));
        Add(MakeButton("AI自动配置",()=>GuardPendingModes("AI 自动配置")?Task.CompletedTask:ShowAiAsync()));
        Add(MakeButton("从嘉立创导入",()=>GuardPendingModes("导入原理图")?Task.CompletedTask:ImportSchematicAsync(false)));
        Add(MakeButton("嘉立创实时导入",()=>GuardPendingModes("实时导入原理图")?Task.CompletedTask:ImportSchematicAsync(true)));
        cancelButton = MakeButton("取消操作", CancelOperationAsync);
        cancelButton.IsVisible = false; cancelButton.Margin = new Thickness(0, 0, 6, 0);
        actions.Children.Add(cancelButton);
        grid.Children.Add(actions);
        var badge = new Border
        {
            Background = Brush.Parse("#EAF6FA"), BorderBrush = Ui.Accent, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 4), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "STM32 官方数据库", Foreground = Ui.Accent, FontSize = 12, FontWeight = FontWeight.SemiBold }
        };
        Grid.SetColumn(badge, 1); grid.Children.Add(badge);
        return new Border { Background = Ui.Panel, BorderBrush = Ui.Edge, BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
    }

    private Control BuildNav()
    {
        var grid = new Grid { ColumnDefinitions = new("*,*,*,*,*,*"), Margin = new Thickness(8, 6, 8, 0) };
        var entries = new (string Key, string Label, IBrush Color)[]
        {
            ("pins", "引脚与配置", Brush.Parse("#166B85")),
            ("clock", "时钟配置", Brush.Parse("#2E7D5B")),
            ("project", "工程管理", Brush.Parse("#8A6416")),
            ("tools", "工具", Brush.Parse("#6B4E9B")),
            ("components", "组件管理", Brush.Parse("#B0562A")),
            ("dev", "开发与验证", Brush.Parse("#3A5A8C"))
        };
        for (var i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            var button = new Button
            {
                Content = e.Label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(8, 8), CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(0),
                Background = e.Color, Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeight.SemiBold, Margin = new Thickness(3, 0)
            };
            button.Click += async (_, _) => await SwitchPageAsync(e.Key);
            navButtons.Add(button);
            Grid.SetColumn(button, i); grid.Children.Add(button);
        }
        return grid;
    }

    private async Task SwitchPageAsync(string key)
    {
        if (busy || (key!="pins"&&GuardPendingModes("切换工作区"))) return;
        activePage = key;
        RefreshWorkspace();
        await Task.CompletedTask;
    }

    private void RefreshWorkspace()
    {
        if (project is null || device is null)
        {
            pageHost.Content = BuildPicker();
            titleText.Text = "SECubemx · STM32 原生配置";
            subtitleText.Text = "请选择精确的 STM32 型号";
            return;
        }
        titleText.Text = $"SECubemx · {device.Entry.ReferenceName}";
        subtitleText.Text = $"{device.Entry.Family} · {device.Entry.Line} · {device.Entry.Package}";
        if (NeedsTrustZoneChoice())
        {
            pageHost.Content=BuildTrustZoneChoice();
            Title=$"SECubemx · {device.Entry.ReferenceName} · 选择工程配置";
            return;
        }
        pageHost.Content = activePage switch
        {
            "clock" => BuildClockConfiguration(),
            "project" => BuildProjectManagement(),
            "tools" => BuildTools(),
            "components" => BuildComponents(),
            "dev" => BuildDevelopment(),
            _ => BuildPinConfiguration()
        };
        Title = $"SECubemx — {project.Name}{(dirty ? " *" : "")}"+BatchTitleSuffix;
    }

    private async Task InitializeAsync(string? path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                if (Stm32OfficialProjectStore.IsOfficialProject(path))
                {
                    project = Stm32OfficialProjectStore.Load(path);
                    projectFile = project.ValidationSource=="Native"&&!InManagedGenerationDirectory(path)?path:null; previewOriginalFile=projectFile is null?path:null;
                }
                else if (path.EndsWith(".ioc", StringComparison.OrdinalIgnoreCase))
                {
                    project = Stm32OfficialProjectStore.ImportIoc(path, database);
                    projectFile = null; previewOriginalFile=path;
                }
                else throw new InvalidDataException("仅支持 .stmx（格式 2）或 .ioc 文件。");
                device = database.LoadDevice(project.DeviceId);
                dirty = false;
                RefreshWorkspace();
                SetStatus("已载入工程，正在本地原生校验以获取本地静态配置…");
                await ValidateAsync();
            }
            else
            {
                RefreshWorkspace();
                SetStatus("请选择精确的 STM32 型号。");
            }
        }
        catch (Exception ex)
        {
            project = null; device = null;
            RefreshWorkspace();
            await MessageAsync("初始化失败", ex.Message);
        }
    }

    private Control BuildPicker()
    {
        var families = new List<string> { "全部系列" };
        families.AddRange(database.Entries.Select(e => e.Family).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f));
        var familyBox = new ComboBox { ItemsSource = families, SelectedIndex = 0, Width = 220 };
        var search = new TextBox { Watermark = "搜索型号 / 封装 / 系列", Width = 320 };
        var list = new ListBox { Height = 520, ItemsSource = new ObservableCollection<Stm32DeviceEntry>() };
        list.ItemTemplate = new FuncDataTemplate<Stm32DeviceEntry>((entry, _) => new TextBlock
        {
            Text = entry is null ? "" : $"{entry.ReferenceName}  ·  {entry.Package}  ·  {entry.Family}",
            FontSize = 12.5, Foreground = Ui.Ink, TextTrimming = TextTrimming.CharacterEllipsis
        });
        var preview = new Border { Background = Ui.Panel, BorderBrush = Ui.Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10), MinWidth = 360 };
        var previewHost = new ContentControl { Content = new TextBlock { Text = "选择型号后显示封装预览", Foreground = Ui.Muted } };
        preview.Child = previewHost;
        var confirm = MakeButton("使用该型号", async () =>
        {
            if (list.SelectedItem is not Stm32DeviceEntry entry) return;
            await CreateProjectAsync(entry);
        }, true);
        confirm.IsEnabled = false;

        void ApplyFilter()
        {
            var family = familyBox.SelectedItem as string ?? "全部系列";
            var q = (search.Text ?? "").Trim();
            var items = database.Entries.Where(e =>
                (family == "全部系列" || string.Equals(e.Family, family, StringComparison.OrdinalIgnoreCase)) &&
                (q.Length == 0 || e.ReferenceName.Contains(q, StringComparison.OrdinalIgnoreCase) || e.DescriptorName.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Package.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Family.Contains(q, StringComparison.OrdinalIgnoreCase)));
            list.ItemsSource = new ObservableCollection<Stm32DeviceEntry>(items);
        }
        familyBox.SelectionChanged += (_, _) => ApplyFilter();
        search.TextChanged += (_, _) => ApplyFilter();
        list.SelectionChanged += async (_, _) =>
        {
            confirm.IsEnabled = list.SelectedItem is Stm32DeviceEntry;
            if (list.SelectedItem is not Stm32DeviceEntry entry) return;
            previewHost.Content = new TextBlock { Text = "正在加载封装预览…", Foreground = Ui.Muted };
            try
            {
                var dev = await Task.Run(() => database.LoadDevice(entry));
                previewHost.Content = new Stm32OfficialPackageView(dev, new Dictionary<string, string>(), null, _ => { });
            }
            catch (Exception ex) { previewHost.Content = new TextBlock { Text = ex.Message, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap }; }
        };
        ApplyFilter();

        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { familyBox, search } };
        var body = new Grid { ColumnDefinitions = new("*,12,380"), Margin = new Thickness(0, 8, 0, 0) };
        body.Children.Add(new Border { Background = Ui.Panel, BorderBrush = Ui.Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(6), Child = list });
        Grid.SetColumn(preview, 2); body.Children.Add(preview);
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(12), Children = { Text("选择精确的 STM32 型号", true), top, body, confirm } };
        return Scroll(panel);
    }

    private async Task CreateProjectAsync(Stm32DeviceEntry entry)
    {
        try
        {
            var dev = await Task.Run(() => database.LoadDevice(entry));
            device = dev;
            project = Stm32OfficialProjectStore.Create(entry);
            ResetBatchModeState();
            projectFile = null; previewOriginalFile=null; dirty = false; undo.Clear(); redo.Clear();
            selectedPin = null; selectedIp = null; selectedClock = null;
            RefreshWorkspace();
            SetStatus("已创建工程，正在本地原生校验以获取本地静态配置…");
            await ValidateAsync();
        }
        catch (Exception ex) { await MessageAsync("创建工程失败", ex.Message); }
    }

    private async Task NewProjectAsync()
    {
        if (!await ConfirmDiscardAsync()) return;
        project = null; device = null; projectFile = null; previewOriginalFile=null; dirty = false; undo.Clear(); redo.Clear();
        ResetBatchModeState();
        RefreshWorkspace();
        SetStatus("请选择精确的 STM32 型号。");
    }

    private async Task OpenProjectAsync()
    {
        if (!await ConfirmDiscardAsync()) return;
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "打开 STM32 工程",
            FileTypeFilter = [new("STM32 工程") { Patterns = ["*.stmx", "*.ioc"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not string path) return;
        try
        {
            Stm32OfficialProject loaded = Stm32OfficialProjectStore.IsOfficialProject(path)
                ? Stm32OfficialProjectStore.Load(path)
                : Stm32OfficialProjectStore.ImportIoc(path, database);
            var dev = await Task.Run(() => database.LoadDevice(loaded.DeviceId));
            project = loaded; device = dev; projectFile = loaded.ValidationSource=="Native"&&Stm32OfficialProjectStore.IsOfficialProject(path)&&!InManagedGenerationDirectory(path) ? path : null; previewOriginalFile=projectFile is null?path:null;
            ResetBatchModeState();
            dirty = false; undo.Clear(); redo.Clear(); selectedPin = null; selectedIp = null; selectedClock = null;
            RefreshWorkspace();
            SetStatus("已打开工程：" + path);
            await ValidateAsync();
        }
        catch (Exception ex) { await MessageAsync("打开工程失败", ex.Message); }
    }

    private async Task<bool> SaveProjectAsync()
    {
        if (busy||GuardPendingModes("保存工程")||project is null) return false;
        var path = projectFile;
        if (string.IsNullOrWhiteSpace(path))
        {
            var picker = await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "保存 STM32 工程", SuggestedFileName = project.Name + Stm32OfficialProjectStore.Extension,
                DefaultExtension = "stmx", FileTypeChoices = [new("STM32 工程") { Patterns = ["*.stmx"] }]
            });
            path = picker?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) return false;
        }
        try
        {
            if(previewOriginalFile is not null && string.Equals(Path.GetFullPath(path),Path.GetFullPath(previewOriginalFile),StringComparison.OrdinalIgnoreCase)){await MessageAsync("保护原工程","原生预览版不得覆盖打开的旧版工程。请选择不同文件名另存。");return false;}
            if(File.Exists(path)&&InManagedGenerationDirectory(path)){await MessageAsync("保护生成快照","请选择生成目录之外或一个新的文件名。普通保存不能覆盖生成器管理的快照。");return false;}
            Stm32OfficialProjectStore.Save(project, path);
            projectFile = path; dirty = false;
            RefreshWorkspace();
            SetStatus("工程已保存：" + path);
            return true;
        }
        catch (Exception ex) { await MessageAsync("保存失败", ex.Message); return false; }
    }

    private async Task UndoAsync()
    {
        if (busy||GuardPendingModes("撤销")||project is null || undo.Count == 0) return;
        redo.Push(Stm32OfficialProjectStore.Clone(project));
        project = undo.Pop();
        dirty = true;
        RefreshWorkspace();
        SetStatus("已撤销。");
        await Task.CompletedTask;
    }

    private async Task RedoAsync()
    {
        if (busy||GuardPendingModes("重做")||project is null || redo.Count == 0) return;
        undo.Push(Stm32OfficialProjectStore.Clone(project));
        project = redo.Pop();
        dirty = true;
        RefreshWorkspace();
        SetStatus("已重做。");
        await Task.CompletedTask;
    }

    private bool EditProject(Action<Stm32OfficialProject> edit)
    {
        if (project is null || busy) return false;
        var prior=project;var candidate=Stm32OfficialProjectStore.Clone(prior);
        edit(candidate);
        // Newly added lock preferences take effect after this pin transaction;
        // pre-existing locks remain enforceable until explicitly removed.
        var desiredLocks=(candidate.PinEditLocks??[]).ToList();
        candidate.PinEditLocks=desiredLocks.Where(p=>prior.PinEditLocks?.Contains(p,StringComparer.OrdinalIgnoreCase)==true).ToList();
        var confirmed=engine.Confirm(candidate);
        if(!confirmed.Succeeded)
        {
            lastErrors=confirmed.Errors;lastLog=confirmed.Log;
            SetStatus("未修改工程："+string.Join("；",confirmed.Errors));return false;
        }
        undo.Push(Stm32OfficialProjectStore.Clone(prior)); redo.Clear();
        project=confirmed.Project!;project.PinEditLocks=desiredLocks;dirty=true;
        RefreshWorkspace();return true;
    }

    private bool AddActions(IEnumerable<Stm32OfficialAction> actions)
    {
        var list=actions.ToList();
        if(project is null||list.Count==0)return false;
        return EditProject(p=>p.Actions.AddRange(list));
    }

    private async Task<bool> ValidateAsync()
    {
        if (busy||GuardPendingModes("单独校验")||project is null || device is null) return false;
        if (HoldForTrustZoneChoice()) return false;
        var snapshot = Stm32OfficialProjectStore.Clone(project);
        var fingerprint = Stm32OfficialProjectStore.Fingerprint(snapshot);
        var cts = new CancellationTokenSource();
        operation = cts;
        SetBusy(true);
        SetStatus("正在校验…");
        try
        {
            var run = await Task.Run(()=>engine.Confirm(snapshot,null,cts.Token),cts.Token);
            lastLog = run.Log; lastErrors = run.Errors;
            if (run.Succeeded && project is not null && Stm32OfficialProjectStore.Fingerprint(project) == fingerprint)
            {
                if(project.ValidationSource!="Native"||project.VerifiedIoc!=run.Project!.VerifiedIoc||
                    project.Actions.Count>0)dirty=true;
                project=run.Project!;
                RefreshWorkspace();
                SetStatus(project.ValidationSource=="NativeReadOnly"?"当前安全/多上下文工程保留只读，未声称配置已校验。":"本地已校验设备、引脚及已实现的规则；未知功能保持明确受限。");
                return true;
            }
            if (run.Succeeded)
            {
                SetStatus("校验完成，但工程在运行期间被修改，未应用结果。");
                return false;
            }
            await MessageAsync("原生校验受限", BuildErrorText(run.Errors, run.Log));
            SetStatus("校验失败。");
            return false;
        }
        catch (OperationCanceledException) { SetStatus("校验已取消。"); return false; }
        catch (Exception ex) { await MessageAsync("校验异常", ex.Message); return false; }
        finally { operation = null; SetBusy(false); }
    }

    private async Task GenerateAsync()
    {
        if (busy||GuardPendingModes("生成工程")||project is null || device is null) return;
        if (HoldForTrustZoneChoice()) return;
        var dirs = await StorageProvider.OpenFolderPickerAsync(new() { Title = "选择 STM32 工程输出目录" });
        if (dirs.FirstOrDefault()?.TryGetLocalPath() is not string output) return;
        await GenerateToDirectoryAsync(output,true);
    }

    // Both the actual toolbar action and the isolated UI regression use this exact execution
    // path. The generator owns every generated file and its manifest. The editor's ordinary
    // project-file identity must never be rebound to an arbitrary stmx in the output folder.
    private async Task<bool> GenerateToDirectoryAsync(string output,bool notify)
    {
        if(busy||project is null||device is null||HoldForTrustZoneChoice()||GuardPendingModes("生成工程"))return false;
        var source=project;
        var snapshot=Stm32OfficialProjectStore.Clone(source);
        var fingerprint=Stm32OfficialProjectStore.Fingerprint(snapshot);
        using var cts=new CancellationTokenSource();
        operation=cts;
        SetBusy(true);
        SetStatus("正在原生生成代码…");
        try
        {
            var confirmed=engine.Confirm(snapshot,null,cts.Token);
            var run=confirmed.Succeeded&&confirmed.Project is not null
                ?await engine.GenerateAsync(confirmed.Project,output,line=>SetStatus(Trim(line)),cts.Token)
                :new Stm32OfficialRun(false,"",confirmed.Log,confirmed.Errors);
            lastLog=run.Log;lastErrors=run.Errors;
            if(!run.Succeeded)
            {
                if(notify)await MessageAsync("生成失败",BuildErrorText(run.Errors,run.Log));
                SetStatus("生成失败："+string.Join("；",run.Errors));return false;
            }
            generatedDirectory=FindGeneratedProjectDirectory(run.GeneratedDirectory)??run.GeneratedDirectory;
            if(ReferenceEquals(project,source)&&Stm32OfficialProjectStore.Fingerprint(source)==fingerprint)
            {
                var accepted=confirmed.Project!;
                dirty=dirty||source.VerifiedIoc!=accepted.VerifiedIoc||
                    Stm32OfficialProjectStore.Fingerprint(source)!=Stm32OfficialProjectStore.Fingerprint(accepted);
                project=accepted;
                // No extra project save, no directory search for .stmx, and no change to
                // projectFile / previewOriginalFile. The generated snapshot is content in
                // the producer's own protected manifest, not the editable source document.
                RefreshWorkspace();
            }
            SetStatus("生成成功："+output+"；源工程的保存路径保持不变。");
            if(notify)await MessageAsync("生成成功","输出目录：\n"+output+"\n\n工程目录：\n"+generatedDirectory);
            return true;
        }
        catch(OperationCanceledException){SetStatus("生成已取消。");return false;}
        catch(Exception ex){SetStatus("生成失败："+ex.Message);if(notify)await MessageAsync("生成异常",ex.Message);return false;}
        finally{operation=null;SetBusy(false);}
    }

    private static string? FindGeneratedProjectDirectory(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return null;
        try
        {
            var names = new[] { "CMakeLists.txt", "*.uvprojx", "*.ewp", "Makefile", ".project" };
            var candidates = names.SelectMany(pattern => Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories))
                .Where(path => !Path.GetRelativePath(root, path).StartsWith("Drivers" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path.Length)
                .ToArray();
            return candidates.Length == 0 ? root : Path.GetDirectoryName(candidates[0]) ?? root;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return root;
        }
    }

    private async Task ExportIocAsync()
    {
        if(busy||GuardPendingModes("导出 IOC"))return;
        if (project is null || !IsVerified)
        {
            await MessageAsync("无法导出", "仅可导出当前已通过校验的 IOC。请先执行校验。");
            return;
        }
        var picker = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = "导出 IOC", SuggestedFileName = project.Name + ".ioc", DefaultExtension = "ioc",
            FileTypeChoices = [new("STM32 IOC") { Patterns = ["*.ioc"] }]
        });
        var path = picker?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;
        if(previewOriginalFile is not null&&string.Equals(Path.GetFullPath(path),Path.GetFullPath(previewOriginalFile),StringComparison.OrdinalIgnoreCase)){await MessageAsync("保护原工程","请选择与原始工程不同的导出文件名。");return;}
        if(File.Exists(path)&&InManagedGenerationDirectory(path)){await MessageAsync("保护生成快照","请导出至其它新文件；不能覆盖生成器管理的快照。");return;}
        try { await File.WriteAllTextAsync(path, project.VerifiedIoc, new UTF8Encoding(false)); SetStatus("已导出 IOC：" + path); }
        catch (Exception ex) { await MessageAsync("导出失败", ex.Message); }
    }

    private async Task QueryAsync(string kind, string target)
    {
        if (project is null || busy || GuardPendingModes("单独查询")) return;
        if (HoldForTrustZoneChoice()) return;
        var snapshot = Stm32OfficialProjectStore.Clone(project);
        var cts = new CancellationTokenSource();
        operation = cts;
        SetBusy(true);
        SetStatus($"正在查询 {kind}…");
        try
        {
            var run = await engine.QueryAsync(snapshot, kind, target, line => Dispatcher.UIThread.Post(() => SetStatus(Trim(line))), cts.Token);
            lastLog = run.Log; lastErrors = run.Errors;
            var text = run.Succeeded
                ? string.Join("\n", (run.QueryLines ?? []).Take(200))
                : BuildErrorText(run.Errors, run.Log);
            await MessageAsync("查询结果", string.IsNullOrWhiteSpace(text) ? "（无输出）" : text);
            SetStatus(run.Succeeded ? "查询完成。" : "查询失败。");
        }
        catch (OperationCanceledException) { SetStatus("查询已取消。"); }
        catch (Exception ex) { await MessageAsync("查询异常", ex.Message); }
        finally { operation = null; SetBusy(false); }
    }

    private async Task CancelOperationAsync()
    {
        operation?.Cancel();
        SetStatus("正在取消…");
        await Task.CompletedTask;
    }

    private readonly List<Control> _temporarilyDisabledEditors=[];
    private void SetBusy(bool value,bool inspectWhileBusy=false)
    {
        busy = value;
        if(value)
        {
            pageHost.IsEnabled=inspectWhileBusy;
            if(inspectWhileBusy)
            {
                // A serialized configuration transaction locks actual editing controls, not
                // the whole window. Scrollbars, clock readouts and the package camera remain
                // readable/usable; all mutating entry points also reject reentrancy.
                foreach(var control in pageHost.GetVisualDescendants().OfType<Control>().ToArray())
                {
                    if(!control.IsEnabled || control is Stm32OfficialPackageView or Stm32OfficialClockView ||
                        control.GetVisualAncestors().Any(x=>x is Stm32OfficialPackageView or Stm32OfficialClockView or ScrollBar))continue;
                    if(control is Button or ComboBox or ListBox or CheckBox or ToggleSwitch or NumericUpDown ||
                        control is TextBox {IsReadOnly:false})
                    {
                        control.IsEnabled=false;
                        _temporarilyDisabledEditors.Add(control);
                    }
                }
            }
        }
        else
        {
            pageHost.IsEnabled=true;
            foreach(var editor in _temporarilyDisabledEditors)editor.IsEnabled=true;
            _temporarilyDisabledEditors.Clear();
        }
        foreach (var b in toolbarButtons) b.IsEnabled = !value;
        foreach (var b in navButtons) b.IsEnabled = !value;
        if (cancelButton is not null) cancelButton.IsVisible = value;
    }

    private void SetStatus(string text) => Dispatcher.UIThread.Post(() => statusText.Text = text);

    private async Task<bool> ConfirmDiscardAsync()
    {
        if(busy||GuardPendingModes("切换工程"))return false;
        if (!dirty) return true;
        var choice = await AskCloseChoiceAsync();
        if (choice == "save") return await SaveProjectAsync();
        return choice == "discard";
    }

    private async void OnClosingAsync(object? sender, WindowClosingEventArgs e)
    {
        if(GuardPendingModes("关闭窗口")){e.Cancel=true;return;}
        if(busy){e.Cancel=true;SetStatus("原生事务正在运行，请先等待或取消操作。");return;}
        if (!dirty || closingApproved) return;
        e.Cancel = true;
        var choice = await AskCloseChoiceAsync();
        if (choice == "save") { if (await SaveProjectAsync()) { closingApproved = true; Close(); } }
        else if (choice == "discard") { closingApproved = true; Close(); }
    }

    private async Task<string?> AskCloseChoiceAsync()
    {
        var dialog = new Window
        {
            Title = "STM32 工程尚未保存", Icon = Ui.AppIcon, Width = 500, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false, Background = Ui.Panel, Foreground = Ui.Ink
        };
        string? result = null;
        var save = new Button { Content = "保存" }; save.Click += (_, _) => { result = "save"; dialog.Close(); };
        var discard = new Button { Content = "不保存" }; discard.Click += (_, _) => { result = "discard"; dialog.Close(); };
        var cancel = new Button { Content = "取消" }; cancel.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Spacing = 18, Margin = new Thickness(22),
            Children =
            {
                new TextBlock { Text = "是否保存 STM32 工程？", TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, discard, save } }
            }
        };
        await dialog.ShowDialog(this);
        return result;
    }

    private async Task MessageAsync(string title, string message)
    {
        var dialog = new Window
        {
            Title = title, Icon = Ui.AppIcon, Width = 560, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false, Background = Ui.Panel, Foreground = Ui.Ink
        };
        var ok = new Button { Content = "确定" }; ok.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Spacing = 18, Margin = new Thickness(22),
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok } }
            }
        };
        await dialog.ShowDialog(this);
    }

    private static string BuildErrorText(IReadOnlyList<string> errors, string log)
    {
        var sb = new StringBuilder();
        foreach (var e in errors.Take(20)) sb.AppendLine("• " + e);
        if (errors.Count > 20) sb.AppendLine($"…另有 {errors.Count - 20} 条错误");
        if (!string.IsNullOrWhiteSpace(log))
        {
            var tail = log.Length > 2000 ? log[^2000..] : log;
            sb.AppendLine().AppendLine("日志（末尾）：").AppendLine(tail);
        }
        return sb.ToString();
    }

    private static string Trim(string line) => line.Length > 160 ? line[..160] : line;

    private static Button MakeButton(string label, Func<Task> action, bool accent = false)
    {
        var button = new Button
        {
            Content = label, Padding = new Thickness(12, 6), CornerRadius = new CornerRadius(7),
            Background = accent ? Ui.Accent : Ui.Subtle, Foreground = accent ? Brushes.White : Ui.Ink,
            BorderThickness = new Thickness(0), FontSize = 13
        };
        button.Click += async (_, _) =>
        {
            var root=TopLevel.GetTopLevel(button) as Window;
            var shell=root as Stm32OfficialWindow ?? root?.Owner as Stm32OfficialWindow;
            if(shell?.busy==true && label!="取消操作")return;
            try { await action(); }
            catch (OperationCanceledException) { shell?.SetStatus(label+"已取消。"); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if(shell is not null)
                {
                    // Keep the error visible even if the command rebuilt or detached the clicked control.
                    shell.lastErrors=[ex.Message];shell.lastLog=ex.ToString();
                    shell.SetStatus(label+"失败："+ex.Message);
                }
            }
        };
        return button;
    }

    private static TextBlock Text(string text, bool heading = false) => new()
    {
        Text = text, FontSize = heading ? 16 : 12.5, FontWeight = heading ? FontWeight.SemiBold : FontWeight.Normal,
        Foreground = heading ? Ui.Ink : Ui.Muted, TextWrapping = TextWrapping.Wrap
    };

    private static Control Field(string label, Control control) => new StackPanel { Spacing = 4, Children = { Text(label), control } };

    private static ScrollViewer Scroll(Control content) => new()
    {
        Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private static Border Card(Control content) => new()
    {
        Background = Ui.Panel, BorderBrush = Ui.Edge, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6), Padding = new Thickness(12), Child = content
    };

    private static StackPanel Stack(params Control[] controls)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var c in controls) panel.Children.Add(c);
        return panel;
    }
}
