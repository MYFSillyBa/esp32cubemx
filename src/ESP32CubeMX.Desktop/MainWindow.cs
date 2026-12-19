using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

public sealed class MainWindow : Window
{
    private static readonly IBrush Ink = Brush.Parse("#dfe8f1"), Muted = Brush.Parse("#8fa4b6"),
        Accent = Brush.Parse("#48c9b0"), Panel = Brush.Parse("#16232e"), Edge = Brush.Parse("#2b4050");
    private ProjectConfig project = new() { SdkPath = SdkRunner.Discover() ?? "" };
    private string? projectFile;
    private string? generatedDirectory;
    private bool refreshing, busy, dirty;
    private int selectedPin = -1;
    private readonly ComboBox chips = new() { Width = 170 };
    private readonly TextBlock status = new() { Text = "就绪", Foreground = Muted };
    private readonly TextBlock counts = new() { Foreground = Accent };
    private readonly TextBlock targetTitle = new() { FontSize = 24, FontWeight = FontWeight.Bold };
    private readonly TextBlock targetInfo = new() { Foreground = Muted, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox log = new() { AcceptsReturn = true, IsReadOnly = true, FontFamily = new("Cascadia Mono, Consolas"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox search = new() { Watermark = "搜索引脚 / 功能 / 标签" };
    private readonly StackPanel pinLeft = new() { Spacing = 4 }, pinRight = new() { Spacing = 4 }, pinEditor = new() { Spacing = 12 };
    private readonly StackPanel peripherals = new() { Spacing = 10 }, clocks = new() { Spacing = 12 }, partitions = new() { Spacing = 10 }, system = new() { Spacing = 10 }, diagnostics = new() { Spacing = 6 };
    private readonly StackPanel tasks = new() { Spacing = 10 };
    private readonly TextBox port = new() { Width = 88, Watermark = "COM3" };
    private readonly Button generateButton = new() { Content = "生成代码" };
    private readonly Button buildButton = new() { Content = "编译" }, flashButton = new() { Content = "烧录" }, monitorButton = new() { Content = "串口监视" }, cancelButton = new() { Content = "停止", IsEnabled = false };
    public ProjectConfig CurrentProject => project;
    public string? GeneratedDirectory => generatedDirectory;
    public string SelectedPort => port.Text?.Trim() ?? "";
    public bool IsBusy => busy;
    public bool IsDirty => dirty;
    public event Action? CancelRequested;
    public event Func<MainWindow, Task>? BuildRequested, FlashRequested, MonitorRequested, UpdateRequested;

    public MainWindow()
    {
        Title = "ESP32CubeMX — 配置工作台";
        Width = 1340; Height = 870; MinWidth = 1024; MinHeight = 680;
        Background = Brush.Parse("#0d1720"); Foreground = Ink;
        FontFamily = new("Segoe UI, Microsoft YaHei UI");
        chips.ItemsSource = ChipCatalog.All.Select(c => c.Name).ToArray();
        chips.SelectionChanged += (_, _) => SwitchChip();
        search.TextChanged += (_, _) => DrawPins();
        generateButton.Click += async (_, _) => await RunGuarded(Generate);
        buildButton.Click += async (_, _) => await RunGuarded(() => InvokeAction(BuildRequested));
        flashButton.Click += async (_, _) => await RunGuarded(() => InvokeAction(FlashRequested));
        monitorButton.Click += async (_, _) => await RunGuarded(() => InvokeAction(MonitorRequested));
        cancelButton.Click += (_, _) => CancelRequested?.Invoke();
        Content = BuildLayout();
        Closing += async (_, e) =>
        {
            if (busy) { e.Cancel = true; SetStatus("请先停止当前任务。"); return; }
            if (dirty) { e.Cancel = true; if (await ConfirmAsync("退出工程", "有未保存的配置，是否直接退出？")) { dirty = false; Close(); } }
        };
        RefreshAll();
    }

    private Control BuildLayout()
    {
        var root = new Grid { RowDefinitions = new("Auto,*,184,32") };
        var header = new StackPanel { Spacing = 10 };
        var brand = new Grid { ColumnDefinitions = new("*,Auto") };
        brand.Children.Add(new StackPanel { Children = { new TextBlock { Text = "ESP32CubeMX", FontSize = 24, FontWeight = FontWeight.Bold, Foreground = Accent }, Sub("ESP-IDF CONFIGURATION WORKBENCH") } });
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        links.Children.Add(Button("芯片文档", () => { OpenUrl(ChipCatalog.Get(project.Target).Documentation); return Task.CompletedTask; }));
        links.Children.Add(Button("检查更新", () => InvokeAction(UpdateRequested)));
        Grid.SetColumn(links,1); brand.Children.Add(links);
        header.Children.Add(brand);
        var bar = new WrapPanel { Orientation = Orientation.Horizontal };
        void Tool(Control c) { c.Margin = new Thickness(0,0,8,5); bar.Children.Add(c); }
        Tool(Button("新建", NewProject)); Tool(Button("打开", Open)); Tool(Button("保存", SaveProjectAsync)); Tool(new TextBlock { Text = "目标", VerticalAlignment = VerticalAlignment.Center, Foreground = Muted }); Tool(chips);
        Tool(generateButton); Tool(buildButton); Tool(port); Tool(flashButton); Tool(monitorButton); Tool(cancelButton);
        header.Children.Add(bar);
        root.Children.Add(new Border { Background = Panel, Padding = new Thickness(20,14,20,8), Child = header });

        var tabs = new TabControl { Margin = new Thickness(16,10,16,6) };
        tabs.Items.Add(Tab("引脚配置", BuildPinPage()));
        tabs.Items.Add(Tab("外设参数", Scroll(peripherals)));
        tabs.Items.Add(Tab("时钟与电源", Scroll(clocks)));
        tabs.Items.Add(Tab("Flash 分区", Scroll(partitions)));
        tabs.Items.Add(Tab("FreeRTOS", Scroll(tasks)));
        tabs.Items.Add(Tab("工程与 SDK", Scroll(system)));
        tabs.Items.Add(Tab("配置检查", Scroll(diagnostics)));
        Grid.SetRow(tabs, 1); root.Children.Add(tabs);
        var console = new Grid { RowDefinitions = new("Auto,*") };
        var heading = new Grid { ColumnDefinitions = new("*,Auto") };
        heading.Children.Add(Heading("输出与诊断日志"));
        var clear = Button("清空", () => { log.Text = ""; return Task.CompletedTask; });
        Grid.SetColumn(clear, 1); heading.Children.Add(clear);
        console.Children.Add(heading);
        Grid.SetRow(log, 1); console.Children.Add(log);
        var consoleBorder = Card(console); consoleBorder.Margin = new Thickness(16,6); Grid.SetRow(consoleBorder,2); root.Children.Add(consoleBorder);
        var footer = new Grid { ColumnDefinitions = new("*,Auto") };
        footer.Children.Add(status);
        Grid.SetColumn(counts,1); footer.Children.Add(counts);
        var footerBorder = new Border { Background = Panel, Padding = new Thickness(16,6), Child = footer }; Grid.SetRow(footerBorder,3); root.Children.Add(footerBorder);
        return root;
    }

    private Control BuildPinPage()
    {
        var grid = new Grid { ColumnDefinitions = new("260,*,305"), ColumnSpacing = 12, Margin = new Thickness(0,10,0,0) };
        var overview = new StackPanel { Spacing = 12, Children = { Heading("芯片与资源"), targetTitle, targetInfo, Sub("GPIO 视图按 SoC 逻辑编号绘制。模组和开发板实际引出情况请核对资料。"), search, Sub("引脚颜色"), Legend("● 已配置", Accent), Legend("● 保留资源", Brush.Parse("#ce9169")), Legend("● 可用引脚", Muted) } };
        grid.Children.Add(Card(overview));
        var chip = new Border { Background = Brush.Parse("#1e303e"), BorderBrush = Accent, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), Padding = new Thickness(17,28), VerticalAlignment = VerticalAlignment.Center, Child = new StackPanel { Spacing = 12, Children = { new TextBlock { Text = "ESP", FontSize = 35, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Accent }, new TextBlock { Text = "GPIO MATRIX", FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center }, Sub("点击两侧引脚分配信号") } } };
        var package = new Grid { ColumnDefinitions = new("*,122,*"), ColumnSpacing = 8 };
        package.Children.Add(pinLeft); Grid.SetColumn(chip,1); package.Children.Add(chip); Grid.SetColumn(pinRight,2); package.Children.Add(pinRight);
        var center = new StackPanel { Spacing = 12, Children = { Heading("GPIO 信号路由"), package } };
        var centerCard = Card(Scroll(center)); Grid.SetColumn(centerCard,1); grid.Children.Add(centerCard);
        var right = Card(Scroll(pinEditor)); Grid.SetColumn(right,2); grid.Children.Add(right);
        return grid;
    }

    private async void SwitchChip()
    {
        if (refreshing || chips.SelectedIndex < 0) return;
        var chip = ChipCatalog.All[chips.SelectedIndex];
        if (chip.Target == project.Target) return;
        if (project.Pins.Count > 0 && !await ConfirmAsync("更换芯片", "更换芯片将清除当前硬件引脚及外设分配。继续？"))
        {
            RefreshAll(); return;
        }
        project.Target = chip.Target;
        project.CpuFrequencyMHz = chip.CpuFrequenciesMHz.Max();
        project.EnableWifi = project.EnableWifi && chip.Wifi; project.EnableBluetooth = project.EnableBluetooth && chip.Bluetooth;
        project.Pins.Clear(); project.Peripherals.Clear(); project.Tasks.Clear(); project.OctalMemory = false; selectedPin = -1;
        MarkChanged(); RefreshAll();
    }

    private void RefreshAll()
    {
        refreshing = true;
        var chip = ChipCatalog.Get(project.Target);
        chips.SelectedIndex = ChipCatalog.All.ToList().FindIndex(c => c.Target == project.Target);
        targetTitle.Text = chip.Name; targetInfo.Text = $"{chip.Description}\n{chip.Pins.Count} 个逻辑 GPIO · {chip.CoreCount} 核心";
        refreshing = false;
        DrawPins(); EditPin(); DrawPeripherals(); DrawClocks(); DrawPartitions(); DrawSystem(); DrawTasks(); Validate();
    }

    private void DrawPins()
    {
        pinLeft.Children.Clear(); pinRight.Children.Clear();
        var chip = ChipCatalog.Get(project.Target);
        int split = (chip.Pins.Count + 1) / 2;
        string filter = search.Text?.Trim() ?? "";
        for (int i = 0; i < chip.Pins.Count; i++)
        {
            var pin = chip.Pins[i]; var configured = project.Pins.FirstOrDefault(p => p.Pin == pin.Number);
            bool reserved = pin.Reserved || ConfigValidator.IsMemoryReserved(project,pin.Number);
            string text = pin.Name + (configured is null ? (reserved ? " · 保留" : "") : " · " + configured.Function + (configured.Locked ? " 🔒" : ""));
            if (filter.Length > 0 && !text.Contains(filter,StringComparison.OrdinalIgnoreCase) && !(configured?.Label.Contains(filter,StringComparison.OrdinalIgnoreCase) ?? false)) continue;
            var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                FontSize = 12, Padding = new Thickness(8,6), Foreground = reserved ? Brush.Parse("#ce9169") : configured is null ? Ink : Accent,
                Background = pin.Number == selectedPin ? Brush.Parse("#34515c") : Brush.Parse("#1e2e3b"), MinHeight = 30 };
            ToolTip.SetTip(b, pin.Note.Length > 0 ? pin.Note : "GPIO Matrix");
            b.Click += (_,_) => { selectedPin = pin.Number; DrawPins(); EditPin(); };
            (i < split ? pinLeft : pinRight).Children.Add(b);
        }
    }

    private void EditPin()
    {
        pinEditor.Children.Clear(); pinEditor.Children.Add(Heading("引脚属性"));
        var pin = ChipCatalog.Get(project.Target).Pins.FirstOrDefault(p => p.Number == selectedPin);
        if (pin is null) { pinEditor.Children.Add(Sub("选择一个引脚开始配置。")); return; }
        pinEditor.Children.Add(new TextBlock { Text = pin.Name, FontSize = 26, Foreground = Accent, FontWeight = FontWeight.Bold });
        pinEditor.Children.Add(Sub(pin.Note.Length == 0 ? "通用 GPIO" : pin.Note));
        if (pin.Reserved || ConfigValidator.IsMemoryReserved(project,pin.Number)) { pinEditor.Children.Add(Sub("当前配置已将此引脚保留。")); return; }
        var existing = project.Pins.FirstOrDefault(p => p.Pin == pin.Number);
        var choice = new ComboBox { ItemsSource = new[] { "未分配" }.Concat(pin.Functions).ToArray(), SelectedItem = existing?.Function ?? "未分配", HorizontalAlignment = HorizontalAlignment.Stretch };
        var label = new TextBox { Text = existing?.Label ?? "", Watermark = "自定义信号名称" };
        var up = new CheckBox { Content = "内部上拉", IsChecked = existing?.PullUp ?? false, IsEnabled = pin.HasPull };
        var down = new CheckBox { Content = "内部下拉", IsChecked = existing?.PullDown ?? false, IsEnabled = pin.HasPull };
        var locked = new CheckBox { Content = "锁定引脚", IsChecked = existing?.Locked ?? false };
        pinEditor.Children.Add(Labeled("功能",choice)); pinEditor.Children.Add(Labeled("信号标签",label)); pinEditor.Children.Add(up); pinEditor.Children.Add(down); pinEditor.Children.Add(locked);
        pinEditor.Children.Add(Button("应用引脚配置", () =>
        {
            if (busy) return Task.CompletedTask;
            if (existing?.Locked == true && locked.IsChecked == true && choice.SelectedItem?.ToString() != existing.Function) { SetStatus("请先取消当前引脚的锁定。"); return Task.CompletedTask; }
            project.Pins.RemoveAll(p => p.Pin == pin.Number);
            if (choice.SelectedItem?.ToString() is string function && function != "未分配")
                project.Pins.Add(new() { Pin = pin.Number, Function = function, Label = label.Text ?? "", PullUp = up.IsChecked == true, PullDown = down.IsChecked == true, Locked = locked.IsChecked == true });
            MarkChanged(); DrawPins(); EditPin(); DrawPeripherals(); Validate(); return Task.CompletedTask;
        }));
    }

    private void DrawPeripherals()
    {
        peripherals.Children.Clear(); peripherals.Children.Add(Heading("外设与信号"));
        var chip = ChipCatalog.Get(project.Target);
        var categories = new WrapPanel();
        foreach (var resource in chip.Peripherals) categories.Children.Add(new TextBlock { Text = resource, Margin = new Thickness(0,0,18,8), Foreground = Accent });
        peripherals.Children.Add(categories);
        string[] assignable = chip.Pins.SelectMany(p => p.Functions).Where(f => !f.StartsWith("GPIO_")).Distinct().Order().ToArray();
        var choice = new ComboBox { ItemsSource = assignable, Width = 220, SelectedIndex = assignable.Length > 0 ? 0 : -1 };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { choice } };
        line.Children.Add(Button("自动分配信号", () =>
        {
            if (busy || choice.SelectedItem is not string signal) return Task.CompletedTask;
            if (project.Pins.Any(p => p.Function == signal)) { SetStatus("该信号已分配。"); return Task.CompletedTask; }
            int? pin = ConfigValidator.SuggestPin(project,signal);
            if (pin is null) { SetStatus("找不到可用引脚。"); return Task.CompletedTask; }
            project.Pins.Add(new() { Pin = pin.Value, Function = signal }); selectedPin = pin.Value; MarkChanged(); RefreshAll(); return Task.CompletedTask;
        }));
        line.Children.Add(Button("添加 GPTimer", () =>
        {
            if (busy) return Task.CompletedTask;
            var instance = new[] { "GPTimer0","GPTimer1" }.FirstOrDefault(n => project.Peripherals.All(p => p.Instance != n));
            if (instance is not null) { project.Peripherals.Add(new() { Kind = "GPTimer", Instance = instance }); MarkChanged(); DrawPeripherals(); Validate(); }
            return Task.CompletedTask;
        }));
        peripherals.Children.Add(line);
        foreach (var item in ConfigValidator.EffectivePeripherals(project))
        {
            var parameters = item.Kind switch
            {
                "UART" => new[] { ("BaudRate","115200") }, "I2C" => new[] { ("SpeedHz","100000") },
                "SPI" => new[] { ("ClockHz","1000000"),("Mode","0") },
                "LEDC" => new[] { ("FrequencyHz","1000"),("ResolutionBits","10"),("DutyPercent","50") },
                "GPTimer" => new[] { ("ResolutionHz","1000000"),("PeriodUs","1000000") },
                _ => []
            };
            var card = new StackPanel { Spacing = 8, Children = { Heading(item.Instance), Sub(string.Join("    ",project.Pins.Where(p => p.Function.StartsWith(item.Instance+"_")).Select(p => $"{p.Function} = GPIO{p.Pin}"))) } };
            var editors = new List<(string Key,TextBox Box)>();
            var row = new WrapPanel();
            foreach (var (key,defaultValue) in parameters)
            {
                var box = new TextBox { Text = item.Parameters.GetValueOrDefault(key,defaultValue), Width = 145 };
                editors.Add((key,box)); var field = Labeled(key,box); field.Margin = new Thickness(0,0,12,6); row.Children.Add(field);
            }
            card.Children.Add(row);
            if (editors.Count > 0) card.Children.Add(Button("应用参数", () =>
            {
                if (busy) return Task.CompletedTask;
                var config = project.Peripherals.FirstOrDefault(p => p.Instance == item.Instance);
                if (config is null) { config = new() { Kind = item.Kind, Instance = item.Instance }; project.Peripherals.Add(config); }
                foreach (var editor in editors) config.Parameters[editor.Key] = editor.Box.Text ?? "";
                MarkChanged(); Validate(); return Task.CompletedTask;
            }));
            card.Children.Add(Button("移除此外设", async () =>
            {
                if (busy || !await ConfirmAsync("移除外设", $"删除 {item.Instance} 的引脚及参数？")) return;
                if (project.Pins.Any(p => p.Function.StartsWith(item.Instance+"_") && p.Locked)) { SetStatus("请先解锁相关引脚。"); return; }
                project.Pins.RemoveAll(p => p.Function.StartsWith(item.Instance+"_")); project.Peripherals.RemoveAll(p => p.Instance == item.Instance);
                MarkChanged(); RefreshAll();
            }));
            peripherals.Children.Add(Card(card));
        }
    }

    private void DrawClocks()
    {
        clocks.Children.Clear(); var chip = ChipCatalog.Get(project.Target);
        clocks.Children.Add(Heading("系统时钟配置"));
        var freq = new ComboBox { ItemsSource = chip.CpuFrequenciesMHz, SelectedItem = project.CpuFrequencyMHz, Width = 130 };
        freq.SelectionChanged += (_,_) => { if (!busy && freq.SelectedItem is int mhz) { project.CpuFrequencyMHz=mhz; MarkChanged(); Validate(); } };
        var tree = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { Card(Heading("XTAL / PLL")), Heading("→"), Card(Heading("CPU 时钟")), Heading("→"), Card(Heading("外设时钟")), Heading("→"), Card(Heading("驱动分频")) } };
        clocks.Children.Add(tree); clocks.Children.Add(Labeled("CPU 频率 / MHz",freq));
        clocks.Children.Add(Sub("PLL、APB 和外设时钟由 ESP-IDF 按当前目标与驱动管理。此版本提供 CPU 频率及基本 PWM 参数校验。"));
        clocks.Children.Add(new TextBlock { Text = "功耗估算", FontSize=21, FontWeight=FontWeight.SemiBold });
        var active = new TextBox { Text="100", Width=120 }; var sleep = new TextBox { Text="0.01", Width=120 }; var duty = new TextBox { Text="10", Width=120 }; var capacity = new TextBox { Text="1000", Width=120 };
        var output = Sub("输入实际测得的电流，估算平均电流与理想续航。");
        clocks.Children.Add(Labeled("运行电流（mA）",active)); clocks.Children.Add(Labeled("睡眠电流（mA）",sleep)); clocks.Children.Add(Labeled("运行时间占比（%）",duty)); clocks.Children.Add(Labeled("电池容量（mAh）",capacity));
        clocks.Children.Add(Button("计算", () =>
        {
            if (double.TryParse(active.Text,out var a) && double.TryParse(sleep.Text,out var s) && double.TryParse(duty.Text,out var d) && double.TryParse(capacity.Text,out var c) && a>=0 && s>=0 && d is >=0 and <=100 && c>0)
            { double avg = (a*d+s*(100-d))/100; output.Text = avg > 0 ? $"平均电流 {avg:F3} mA · 理想续航 {c/avg:F1} h" : "平均电流为零。"; }
            else output.Text = "请输入有效参数。";
            return Task.CompletedTask;
        }));
        clocks.Children.Add(output);
    }

    private void DrawPartitions()
    {
        partitions.Children.Clear(); partitions.Children.Add(Heading($"Flash 分区 · {project.FlashSizeMb} MB"));
        partitions.Children.Add(Sub("空表使用 SDK 默认布局。自定义表会检查偏移、对齐和空间占用。"));
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        bar.Children.Add(Button("默认模板", () => { if (!busy) { project.Partitions = [new() {Name="nvs",Subtype="nvs",Offset="0x9000",Size="24K"},new() {Name="phy_init",Subtype="phy",Size="4K"},new() {Name="factory",Type="app",Subtype="factory",Size="1M"}]; MarkChanged(); DrawPartitions(); Validate(); } return Task.CompletedTask; }));
        bar.Children.Add(Button("添加分区", () => { if (!busy) { project.Partitions.Add(new() { Name=$"data{project.Partitions.Count}",Subtype="nvs",Size="24K" }); MarkChanged(); DrawPartitions(); Validate(); } return Task.CompletedTask; }));
        bar.Children.Add(Button("使用 SDK 默认", () => { if (!busy) { project.Partitions.Clear(); MarkChanged(); DrawPartitions(); Validate(); } return Task.CompletedTask; }));
        partitions.Children.Add(bar);
        foreach (var partition in project.Partitions.ToArray())
        {
            var fields = new[] { ("名称",partition.Name),("类型",partition.Type),("子类型",partition.Subtype),("偏移",partition.Offset),("大小",partition.Size),("标记",partition.Flags) };
            var boxes = fields.Select(f => new TextBox { Text=f.Item2, Width=110 }).ToArray();
            var row = new WrapPanel(); for(int i=0;i<fields.Length;i++){var control=Labeled(fields[i].Item1,boxes[i]);control.Margin=new Thickness(0,0,8,6);row.Children.Add(control);}
            row.Children.Add(Button("应用", () => { if (!busy) { partition.Name=boxes[0].Text??"";partition.Type=boxes[1].Text??"";partition.Subtype=boxes[2].Text??"";partition.Offset=boxes[3].Text??"";partition.Size=boxes[4].Text??"";partition.Flags=boxes[5].Text??""; MarkChanged(); Validate(); } return Task.CompletedTask; }));
            row.Children.Add(Button("删除", () => { if (!busy) { project.Partitions.Remove(partition); MarkChanged(); DrawPartitions(); Validate(); } return Task.CompletedTask; }));
            partitions.Children.Add(Card(row));
        }
    }

    private void DrawTasks()
    {
        tasks.Children.Clear(); tasks.Children.Add(Heading("FreeRTOS 任务"));
        tasks.Children.Add(Button("新增任务", () => { if (!busy) { project.Tasks.Add(new() { Name=$"worker{project.Tasks.Count}" }); MarkChanged(); DrawTasks(); Validate(); } return Task.CompletedTask; }));
        foreach (var task in project.Tasks.ToArray())
        {
            var name=new TextBox { Text=task.Name,Width=140 };var prio=new TextBox {Text=task.Priority.ToString(),Width=75};var stack=new TextBox {Text=task.StackSize.ToString(),Width=100};
            var core=new ComboBox { ItemsSource=Enumerable.Range(-1,ChipCatalog.Get(project.Target).CoreCount+1).ToArray(),SelectedItem=task.Core,Width=80 };
            var row=new WrapPanel {Children={Labeled("名称",name),Labeled("优先级",prio),Labeled("栈字节",stack),Labeled("核 (-1 自动)",core)}};
            row.Children.Add(Button("应用",()=>{if(!busy&&int.TryParse(prio.Text,out int p)&&int.TryParse(stack.Text,out int s)&&core.SelectedItem is int c){task.Name=name.Text??"";task.Priority=p;task.StackSize=s;task.Core=c;MarkChanged();Validate();}return Task.CompletedTask;}));
            row.Children.Add(Button("删除",()=>{if(!busy){project.Tasks.Remove(task);MarkChanged();DrawTasks();Validate();}return Task.CompletedTask;}));
            tasks.Children.Add(Card(row));
        }
    }

    private void DrawSystem()
    {
        system.Children.Clear(); system.Children.Add(Heading("工程及开发环境"));
        var name = new TextBox { Text=project.Name,Width=300 }; var sdk=new TextBox { Text=project.SdkPath,Width=500 };
        var flash = new ComboBox { ItemsSource=new[]{2,4,8,16,32},SelectedItem=project.FlashSizeMb,Width=120 };
        var chip = ChipCatalog.Get(project.Target);
        var wifi=new CheckBox { Content="启用原生 Wi-Fi STA", IsChecked=project.EnableWifi, IsEnabled=chip.Wifi };
        var ble=new CheckBox { Content="启用 BLE NimBLE", IsChecked=project.EnableBluetooth, IsEnabled=chip.Bluetooth };
        var memory=new CheckBox { Content="ESP32-S3 Octal Flash / PSRAM 引脚保护", IsChecked=project.OctalMemory, IsEnabled=chip.Target=="esp32s3" };
        system.Children.Add(Labeled("工程名称",name)); system.Children.Add(Labeled("ESP-IDF SDK 路径",sdk)); system.Children.Add(Button("自动发现 SDK",()=>{ sdk.Text=SdkRunner.Discover()??"";return Task.CompletedTask;}));
        system.Children.Add(Labeled("Flash 容量 (MB)",flash));system.Children.Add(wifi);system.Children.Add(ble);system.Children.Add(memory);
        var kconfig=new TextBox { Text=string.Join('\n',project.Kconfig.Select(p=>$"{p.Key}={p.Value}")),AcceptsReturn=true,Height=125,Watermark="CONFIG_...=y",FontFamily=new("Consolas") };
        system.Children.Add(Labeled("附加 Kconfig 参数（一行一项）",kconfig));
        system.Children.Add(Button("应用工程配置",()=>
        {
            if(busy)return Task.CompletedTask;
            var items=new Dictionary<string,string>();
            foreach(var row in (kconfig.Text??"").Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
            {var pair=row.Split('=',2);if(pair.Length!=2||!items.TryAdd(pair[0].Trim(),pair[1].Trim())){SetStatus("Kconfig 格式无效或出现重复参数。");return Task.CompletedTask;}}
            project.Name=name.Text??"";project.SdkPath=sdk.Text??"";project.FlashSizeMb=flash.SelectedItem is int size?size:4;project.EnableWifi=wifi.IsChecked==true;project.EnableBluetooth=ble.IsChecked==true;project.OctalMemory=memory.IsChecked==true;project.Kconfig=items;
            MarkChanged();RefreshAll();return Task.CompletedTask;
        }));
        system.Children.Add(Sub("当前生成器以 ESP-IDF 5.5.4 为开发基准。"));
    }

    private void Validate()
    {
        var messages = ConfigValidator.Validate(project); diagnostics.Children.Clear(); diagnostics.Children.Add(Heading("实时配置检查"));
        foreach (var diagnostic in messages) diagnostics.Children.Add(new TextBlock { Text=$"{diagnostic.Severity} · {diagnostic.Message}", Foreground=diagnostic.Severity=="错误"?Brush.Parse("#ff8787"):Brush.Parse("#f1c47b"),TextWrapping=TextWrapping.Wrap });
        if(messages.Count==0)diagnostics.Children.Add(Sub("当前配置通过已实现的校验规则。"));
        counts.Text=$"{project.Pins.Count} 引脚  ·  {messages.Count(d=>d.Severity=="错误")} 错误  ·  {messages.Count(d=>d.Severity=="警告")} 警告";
    }

    public async Task SaveProjectAsync()
    {
        if (busy) return;
        if (projectFile is null)
        {
            var file=await StorageProvider.SaveFilePickerAsync(new() { Title="保存工程配置", SuggestedFileName=project.Name+".espmx", DefaultExtension="espmx",FileTypeChoices=[new("ESP32CubeMX 工程"){Patterns=["*.espmx"]}] });
            if(file?.TryGetLocalPath() is not string path)return;projectFile=path;
        }
        ProjectStore.Save(project,projectFile);dirty=false;Title=$"ESP32CubeMX — {project.Name}";SetStatus("工程已保存");
    }

    public void OpenProject(string path)
    {
        project=ProjectStore.Load(path);projectFile=path;generatedDirectory=Path.GetFileName(path)=="project.espmx"&&File.Exists(Path.Combine(Path.GetDirectoryName(path)!,"CMakeLists.txt"))?Path.GetDirectoryName(path):null;
        dirty=false;selectedPin=-1;Title=$"ESP32CubeMX — {project.Name}";RefreshAll();SetStatus("工程已打开");
    }

    private async Task Open()
    {
        if(busy||dirty&&!await ConfirmAsync("打开工程","当前工程修改尚未保存，继续打开其他工程？"))return;
        var files=await StorageProvider.OpenFilePickerAsync(new(){Title="打开工程配置",FileTypeFilter=[new("ESP32CubeMX 工程"){Patterns=["*.espmx"]}]});
        if(files.FirstOrDefault()?.TryGetLocalPath() is string path)OpenProject(path);
    }

    private async Task NewProject()
    {
        if(busy||dirty&&!await ConfirmAsync("新建工程","当前工程修改尚未保存，继续新建？"))return;
        project=new(){SdkPath=project.SdkPath};projectFile=null;generatedDirectory=null;selectedPin=-1;dirty=false;RefreshAll();SetStatus("已新建工程");
    }

    public async Task Generate()
    {
        if(busy)return;
        var errors=ConfigValidator.Validate(project).Where(d=>d.Severity=="错误").ToArray();
        if(errors.Length!=0){SetStatus("请先解决配置检查中的错误。");foreach(var e in errors) AppendLog(e.Message);return;}
        if(generatedDirectory is null)
        {
            var dirs=await StorageProvider.OpenFolderPickerAsync(new(){Title="选择生成工程的目录"});
            if(dirs.FirstOrDefault()?.TryGetLocalPath() is not string path)return;
            generatedDirectory=path;
        }
        ProjectGenerator.Generate(project,generatedDirectory);projectFile=Path.Combine(generatedDirectory,"project.espmx");dirty=false;
        SetStatus("工程生成完成");AppendLog("生成工程 "+generatedDirectory);
    }

    public async Task<bool> ConfirmAsync(string title,string message)
    {
        var dialog=new Window{Title=title,Width=440,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,CanResize=false,Background=Panel,Foreground=Ink};
        var body=new StackPanel{Spacing=20,Margin=new Thickness(22),Children={new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap}}};
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=10};
        var no=new Button{Content="取消"};no.Click+=(_,_)=>dialog.Close(false);var yes=new Button{Content="确认"};yes.Click+=(_,_)=>dialog.Close(true);actions.Children.Add(no);actions.Children.Add(yes);body.Children.Add(actions);dialog.Content=body;
        return await dialog.ShowDialog<bool>(this);
    }

    public void SetBusy(bool value){busy=value;cancelButton.IsEnabled=value;generateButton.IsEnabled=!value;buildButton.IsEnabled=!value;flashButton.IsEnabled=!value;monitorButton.IsEnabled=!value;chips.IsEnabled=!value;}
    public void AppendLog(string text) => Dispatcher.UIThread.Post(()=>{log.Text=(log.Text??"")+text+Environment.NewLine;if(log.Text.Length>120000)log.Text=log.Text[^90000..];log.CaretIndex=log.Text.Length;});
    public void SetStatus(string text)=>Dispatcher.UIThread.Post(()=>status.Text=text);
    private void MarkChanged(){dirty=true;Title=$"ESP32CubeMX — {project.Name} *";}
    private async Task RunGuarded(Func<Task> action){try{await action();}catch(Exception ex){SetStatus(ex.Message);AppendLog(ex.Message);}}
    private Task InvokeAction(Func<MainWindow,Task>? action)=>action?.Invoke(this)??Task.CompletedTask;
    private Button Button(string label,Func<Task> action){var button=new Button{Content=label,Padding=new Thickness(12,7)};button.Click+=async(_,_)=>await RunGuarded(action);return button;}
    private static TextBlock Heading(string text)=>new(){Text=text,FontSize=17,FontWeight=FontWeight.SemiBold};
    private static TextBlock Sub(string text)=>new(){Text=text,Foreground=Muted,TextWrapping=TextWrapping.Wrap,FontSize=12};
    private static TextBlock Legend(string text,IBrush brush)=>new(){Text=text,Foreground=brush};
    private static StackPanel Labeled(string label,Control field)=>new(){Spacing=5,Children={Sub(label),field}};
    private static Border Card(Control child)=>new(){Background=Panel,BorderBrush=Edge,BorderThickness=new Thickness(1),Padding=new Thickness(14),CornerRadius=new CornerRadius(8),Child=child};
    private static ScrollViewer Scroll(Control control)=>new(){Content=control,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto};
    private static TabItem Tab(string header,Control content)=>new(){Header=header,Content=content};
    private static void OpenUrl(string url)=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url){UseShellExecute=true});
}
