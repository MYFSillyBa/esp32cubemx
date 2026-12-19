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
    // Workspace hierarchy: physical device is primary, contextual properties secondary, diagnostics tertiary.
    // Palette adapted from Lucian UX/UI Prompt light theme, with an engineering-oriented blue accent.
    private static readonly IBrush Ink = Ui.Ink, Muted = Ui.Muted,
        Accent = Ui.Accent, Panel = Ui.Panel, Edge = Ui.Edge,
        Page = Ui.Page, Subtle = Ui.Subtle;
    private ProjectConfig project = new() { SdkPath = SdkRunner.Discover() ?? "" };
    private string? projectFile;
    private string? generatedDirectory;
    private bool refreshing, dirty, hasProject, refreshingPreview;
    private readonly ContentControl pageHost = new();
    private Control? workspacePage;
    private int selectedPin = -1;
    private PhysicalPin? selectedPhysical;
    private readonly ComboBox chips = new() { Width = 170 };
    private readonly ComboBox packages = new() { Width = 250 };
    private readonly TextBlock status = new() { Text = "就绪", Foreground = Muted };
    private readonly TextBlock counts = new() { Foreground = Accent };
    private readonly TextBlock targetTitle = new() { FontSize = 20, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock targetInfo = new() { Foreground = Muted, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox search = new() { Watermark = "搜索引脚 / 功能 / 标签" };
    private readonly StackPanel pinEditor = new() { Spacing = 14 }, resourceList = new() { Spacing = 4 }, pinTable = new() { Spacing = 0 };
    private readonly PackageDiagram diagram = new();
    private readonly TextBlock zoomLabel = new() { Text = "适应", Foreground = Muted, VerticalAlignment=VerticalAlignment.Center };
    private readonly TextBlock packageLabel = new(){FontSize=16,FontWeight=FontWeight.SemiBold,Foreground=Ink};
    private readonly TextBlock packageSpec = new(){FontSize=12,Foreground=Muted};
    private readonly TextBlock pinUsage = new(){Foreground=Muted,FontSize=12};
    private readonly TabControl workspaceTabs = new();
    private readonly TabControl inspectorTabs = new(), managerTabs = new(), toolTabs = new();
    private string activeResource="GPIO";
    private string activeInstance="";
    private readonly TextBox previewCode = new(){AcceptsReturn=true,IsReadOnly=true,FontFamily=new("Cascadia Mono, Consolas"),FontSize=12,TextWrapping=TextWrapping.NoWrap};
    private readonly ComboBox previewFiles = new(){HorizontalAlignment=HorizontalAlignment.Stretch};
    private readonly Dictionary<string,string> previewContents=[];
    private readonly StackPanel peripherals = new() { Spacing = 10 }, clocks = new() { Spacing = 12 }, partitions = new() { Spacing = 10 }, system = new() { Spacing = 10 }, diagnostics = new() { Spacing = 6 };
    private readonly StackPanel tasks = new() { Spacing = 10 };
    private readonly Button generateButton = new() { Content = "生成代码" };
    public bool IsDirty => dirty;
    public bool HasProject => hasProject;
    internal string CurrentChipName => ChipCatalog.Get(project.Target).Name;
    internal void OpenCurrentChipDocumentation() => Ui.OpenUrl(ChipCatalog.Get(project.Target).Documentation);
    public event Func<MainWindow, Task>? SettingsRequested;

    public MainWindow()
    {
        Title = "ESP32CubeMX";
        Icon = Ui.AppIcon;
        Width = 1500; Height = 900; MinWidth = 1080; MinHeight = 700;
        Background = Page; Foreground = Ink;
        FontFamily = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        chips.ItemsSource = ChipCatalog.All.Select(c => c.Name).ToArray();
        chips.SelectionChanged += (_, _) => SwitchChip();
        packages.SelectionChanged += (_, _) => SwitchPackage();
        search.TextChanged += (_, _) => DrawPins();
        diagram.PinSelected+=SelectPhysicalPin;
        diagram.PinMenuRequested+=ShowPinMenu;
        diagram.ZoomChanged+=ratio=>zoomLabel.Text=$"{ratio*100:F0}%";
        generateButton.Click += async (_, _) => await RunGuarded(Generate);
        Content = BuildLayout();
        Closing += async (_, e) =>
        {
            if (hasProject && dirty) { e.Cancel = true; if (await ConfirmAsync("退出工程", "有未保存的配置，是否直接退出？")) { dirty = false; Close(); } }
        };
        ShowWelcome();
    }

    private Control BuildLayout()
    {
        var root = new Grid { RowDefinitions = new("Auto,*,28") };
        root.Children.Add(BuildBrandBar());
        Grid.SetRow(pageHost, 1);
        root.Children.Add(pageHost);
        workspacePage = BuildWorkspace();
        var footer = new Grid { ColumnDefinitions = new("*,Auto") };
        footer.Children.Add(status);
        Grid.SetColumn(counts,1); footer.Children.Add(counts);
        var footerBorder = new Border { Background = Brush.Parse("#F1F6F8"), BorderBrush=Edge,BorderThickness=new Thickness(0,1,0,0),Padding = new Thickness(10,4), Child = footer }; Grid.SetRow(footerBorder,2); root.Children.Add(footerBorder);
        return root;
    }

    private Control BuildBrandBar()
    {
        var brand = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 16, Margin = new Thickness(16, 10, 16, 10) };
        var logo = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(9), Background = Ui.BrandYellow,
            Child = new TextBlock { Text = "MX", FontSize = 16, FontWeight = FontWeight.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        var mark = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 11, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                logo,
                new StackPanel
                {
                    Spacing = 1, VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = "ESP32CubeMX", FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = Ink },
                        new TextBlock { Text = "硬件配置工作台", FontSize = 11.5, Foreground = Muted }
                    }
                }
            }
        };
        brand.Children.Add(mark);
        var settings = Button("设置", () => InvokeAction(SettingsRequested));
        settings.Background = Brush.Parse("#EEF5F7"); settings.BorderThickness = new Thickness(0); settings.Foreground = Ink;
        settings.FontSize = 12.5; settings.Padding = new Thickness(14, 6); settings.MinHeight = 30; settings.CornerRadius = new CornerRadius(9);
        settings.VerticalAlignment = VerticalAlignment.Center;
        ToolTip.SetTip(settings, "软件更新、芯片资料与项目链接");
        Grid.SetColumn(settings,1); brand.Children.Add(settings);
        return new Border { Background = Brush.Parse("#F7FBFC"), BorderBrush = Brush.Parse("#E4EDF0"), BorderThickness = new Thickness(0, 0, 0, 1), Child = brand };
    }

    private Control BuildWorkspace()
    {
        var view = new Grid { RowDefinitions = new("Auto,*") };
        var toolbar=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=16};
        var bar = new WrapPanel { Orientation = Orientation.Horizontal };
        void Tool(Control c) { c.Margin = new Thickness(0,0,6,0); bar.Children.Add(c); }
        Tool(QuietButton("＋ 新建", NewProject));Tool(QuietButton("打开", Open));Tool(QuietButton("保存", SaveProjectAsync));
        Tool(new Border{Width=1,Height=26,Background=Edge,VerticalAlignment=VerticalAlignment.Center});
        Tool(new TextBlock { Text = "目标", VerticalAlignment = VerticalAlignment.Center, Foreground = Muted,FontSize=12 });Tool(chips);Tool(packages);
        toolbar.Children.Add(bar);
        generateButton.Background=Accent;generateButton.Foreground=Brushes.White;generateButton.Padding=new Thickness(16,7);generateButton.FontWeight=FontWeight.SemiBold;generateButton.CornerRadius=new CornerRadius(8);
        Grid.SetColumn(generateButton,1);toolbar.Children.Add(generateButton);
        view.Children.Add(new Border{Background=Panel,Padding=new Thickness(12,8),BorderBrush=Edge,BorderThickness=new Thickness(0,0,0,1),Child=toolbar});

        workspaceTabs.Margin=new Thickness(6,2,6,2);
        workspaceTabs.Items.Add(Tab("引脚与配置", BuildPinPage()));
        workspaceTabs.Items.Add(Tab("时钟配置", PageCard(clocks)));
        managerTabs.Items.Add(Tab("工程设置",PageCard(system)));
        managerTabs.Items.Add(Tab("Flash 分区",PageCard(partitions)));
        managerTabs.Items.Add(Tab("代码预览",BuildPreviewPage()));
        managerTabs.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.Source,managerTabs)&&managerTabs.SelectedIndex==2)RefreshPreview();};
        workspaceTabs.Items.Add(Tab("工程管理",managerTabs));
        toolTabs.Items.Add(Tab("引脚总览",PageCard(pinTable)));
        toolTabs.Items.Add(Tab("配置检查",PageCard(diagnostics)));
        workspaceTabs.Items.Add(Tab("工具",toolTabs));
        Grid.SetRow(workspaceTabs, 1); view.Children.Add(workspaceTabs);
        return view;
    }

    private void ShowWelcome()
    {
        hasProject = false;
        dirty = false;
        projectFile = null;
        generatedDirectory = null;
        selectedPin = -1;
        selectedPhysical = null;
        counts.Text = "";
        Title = "ESP32CubeMX";
        var page = new WelcomePage();
        page.NewRequested += () => _ = RunGuarded(NewProject);
        page.OpenRequested += () => _ = RunGuarded(Open);
        pageHost.Content = page;
        SetStatus("就绪");
    }

    private void ShowChipPicker()
    {
        hasProject = false;
        counts.Text = "";
        Title = "ESP32CubeMX — 新建工程";
        var page = new ChipPickerPage();
        page.BackRequested += ShowWelcome;
        page.StartRequested += selection =>
        {
            var chip = ChipCatalog.Get(selection.Target);
            project = new()
            {
                Name = "MyESP32Project",
                Target = selection.Target,
                PackageId = selection.PackageId,
                Framework = selection.Framework,
                CpuFrequencyMHz = chip.CpuFrequenciesMHz.Max(),
                SdkPath = selection.SdkPath
            };
            projectFile = null;
            generatedDirectory = null;
            selectedPin = -1;
            selectedPhysical = null;
            dirty = false;
            activeResource = "GPIO";
            activeInstance = "";
            ShowWorkspace();
            SetStatus("已新建工程");
        };
        pageHost.Content = page;
        SetStatus("选择芯片和封装");
    }

    private void ShowWorkspace()
    {
        hasProject = true;
        pageHost.Content = workspacePage;
        Title = $"ESP32CubeMX — {project.Name}";
        RefreshAll();
    }

    private Control BuildPinPage()
    {
        var grid = new Grid { ColumnDefinitions = new("205,5,330,5,*"), ColumnSpacing = 0, Margin = new Thickness(0,3,0,0) };
        var overview = new Grid{RowDefinitions=new("Auto,*,Auto"),RowSpacing=14};
        var details=new StackPanel{Spacing=7,Children={Sub("目标设备"),targetTitle,targetInfo}};
        overview.Children.Add(details);var list=Scroll(resourceList);Grid.SetRow(list,1);overview.Children.Add(list);
        var stats=new Border{Background=Subtle,Padding=new Thickness(8),CornerRadius=new CornerRadius(3),Child=pinUsage};
        Grid.SetRow(stats,2);overview.Children.Add(stats);grid.Children.Add(Card(overview));
        var splitter1=new GridSplitter{ResizeDirection=GridResizeDirection.Columns,Background=Page,HorizontalAlignment=HorizontalAlignment.Stretch};Grid.SetColumn(splitter1,1);grid.Children.Add(splitter1);
        inspectorTabs.Items.Add(Tab("引脚属性",Scroll(pinEditor)));
        inspectorTabs.Items.Add(Tab("外设配置",Scroll(peripherals)));
        inspectorTabs.Items.Add(Tab("FreeRTOS",Scroll(tasks)));
        var right=Card(inspectorTabs);right.Padding=new Thickness(8);Grid.SetColumn(right,2);grid.Children.Add(right);
        var splitter2=new GridSplitter{ResizeDirection=GridResizeDirection.Columns,Background=Page,HorizontalAlignment=HorizontalAlignment.Stretch};Grid.SetColumn(splitter2,3);grid.Children.Add(splitter2);
        var center=new Grid{RowDefinitions=new("Auto,*,Auto"),RowSpacing=0};
        var heading=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=15,Margin=new Thickness(14,10,14,10)};
        heading.Children.Add(new StackPanel{Spacing=3,Children={packageLabel,packageSpec}});search.Width=200;Grid.SetColumn(search,1);heading.Children.Add(search);center.Children.Add(heading);
        Grid.SetRow(diagram,1);center.Children.Add(diagram);
        var bottom=new Grid{ColumnDefinitions=new("*,Auto"),Margin=new Thickness(12,8),ColumnSpacing=8};
        var legend=new WrapPanel();
        foreach(var (label,color) in new[]{("GPIO","#B9C5D2"),("电源","#E9C574"),("已配置","#55B8A2"),("外设","#7798EC"),("模拟","#9D80D9"),("保留","#B79A70")})
            legend.Children.Add(LegendSwatch(label,color));
        bottom.Children.Add(legend);
        var zoom=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4,Children={QuietButton("−",()=>{diagram.ZoomBy(1/1.2);return Task.CompletedTask;}),zoomLabel,QuietButton("+",()=>{diagram.ZoomBy(1.2);return Task.CompletedTask;}),QuietButton("适应",()=>{diagram.ResetView();return Task.CompletedTask;})}};
        Grid.SetColumn(zoom,1);bottom.Children.Add(zoom);Grid.SetRow(bottom,2);center.Children.Add(bottom);
        var centerCard=new Border{Background=Panel,BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(3),ClipToBounds=true,Child=center};
        Grid.SetColumn(centerCard,4);grid.Children.Add(centerCard);
        return grid;
    }

    private async void SwitchChip()
    {
        if (refreshing || chips.SelectedIndex < 0) return;
        var chip = ChipCatalog.All[chips.SelectedIndex];
        if (chip.Target == project.Target) return;
        if (project.Framework == ProjectFrameworks.EspIdf && IdfVersionSupport.TryGetProfile(SdkRunner.ReadVersion(project.SdkPath) ?? "", out var profile)
            && !IdfVersionSupport.SupportsTarget(profile.Version, chip.Target))
        {
            RefreshAll();
            SetStatus($"当前 ESP-IDF {profile.Version} 不支持 {chip.Name}，请先在工程设置中更换 SDK 版本。");
            return;
        }
        if (project.Framework == ProjectFrameworks.PlatformIO && !ProjectFrameworks.SupportsPlatformIO(chip.Target))
        {
            RefreshAll();
            SetStatus($"PlatformIO 官方平台不支持 {chip.Name}，请先在工程设置中改用 ESP-IDF。");
            return;
        }
        if (project.Pins.Count > 0 && !await ConfirmAsync("更换芯片", "更换芯片将清除当前硬件引脚及外设分配。继续？"))
        {
            RefreshAll(); return;
        }
        project.Target = chip.Target;
        project.PackageId = "";
        project.CpuFrequencyMHz = chip.CpuFrequenciesMHz.Max();
        project.EnableWifi = project.EnableWifi && chip.Wifi; project.EnableBluetooth = project.EnableBluetooth && chip.Bluetooth;
        project.Pins.Clear(); project.Peripherals.Clear(); project.Tasks.Clear(); project.OctalMemory = false; selectedPin = -1; selectedPhysical=null; generatedDirectory = null;activeResource="GPIO";
        MarkChanged(); RefreshAll();
    }

    private void SwitchPackage()
    {
        if(refreshing||packages.SelectedItem is not DevicePackage selected||selected.Id==project.PackageId)return;
        project.PackageId=selected.Id;selectedPin=-1;selectedPhysical=null;
        SelectInitialPin();
        MarkChanged();DrawPins();EditPin();Validate();
    }

    private void SelectPhysicalPin(PhysicalPin pin)
    {
        selectedPhysical=pin;selectedPin=pin.Gpio??-1;
        diagram.SetProject(project,selectedPhysical,search.Text??"");
        inspectorTabs.SelectedIndex=0;EditPin();
    }

    private void ShowPinMenu(PhysicalPin physical)
    {
        if(!physical.IsExposedGpio||physical.Gpio is not int gpio)return;
        var pin=ChipCatalog.Get(project.Target).Pins.FirstOrDefault(p=>p.Number==gpio);
        if(pin is null||pin.Reserved||ConfigValidator.IsMemoryReserved(project,gpio))return;
        var old=project.Pins.FirstOrDefault(p=>p.Pin==gpio);
        if(old?.Locked==true){SetStatus("该引脚已锁定，请先取消锁定。");return;}
        var menu=new ContextMenu();
        void Assign(string? function)
        {
            project.Pins.RemoveAll(p=>p.Pin==gpio);
            if(function is not null)
            {
                project.Pins.Add(new(){Pin=gpio,Function=function,Label=old?.Label??"",PullUp=old?.PullUp==true&&!function.StartsWith("ADC"),PullDown=old?.PullDown==true&&!function.StartsWith("ADC")});
            }
            MarkChanged();DrawPins();EditPin();DrawPeripherals();Validate();
        }
        var clear=new MenuItem{Header="取消分配"};clear.Click+=(_,_)=>Assign(null);menu.Items.Add(clear);
        foreach(var family in pin.Functions.GroupBy(f=>System.Text.RegularExpressions.Regex.Replace(f.Split('_')[0],@"\d+$","")))
        {
            var group=new MenuItem{Header=family.Key};
            foreach(var signal in family)
            {
                var entry=new MenuItem{Header=signal,IsEnabled=signal.StartsWith("GPIO_")||project.Pins.All(p=>p.Pin==gpio||p.Function!=signal)};
                entry.Click+=(_,_)=>Assign(signal);group.Items.Add(entry);
            }
            menu.Items.Add(group);
        }
        menu.Open(diagram);
    }

    private void RefreshAll()
    {
        refreshing = true;
        var chip = ChipCatalog.Get(project.Target);
        chips.SelectedIndex = ChipCatalog.All.ToList().FindIndex(c => c.Target == project.Target);
        packages.ItemsSource=PackageCatalog.ForTarget(project.Target);packages.SelectedItem=PackageCatalog.ForProject(project);
        targetTitle.Text = chip.Name; targetInfo.Text = $"{chip.Description}\n{chip.CoreCount} 核心 · {project.CpuFrequencyMHz} MHz";
        refreshing = false;
        SelectInitialPin();
        DrawPins(); EditPin(); DrawPeripherals(); DrawClocks(); DrawPartitions(); DrawSystem(); DrawTasks(); Validate();
    }

    private void SelectInitialPin()
    {
        if(selectedPhysical is not null)return;
        var chip=ChipCatalog.Get(project.Target);
        selectedPhysical=PackageCatalog.ForProject(project).Pins.FirstOrDefault(p=>p.IsExposedGpio&&project.Pins.Any(a=>a.Pin==p.Gpio))??
            PackageCatalog.ForProject(project).Pins.FirstOrDefault(p=>p.IsExposedGpio&&chip.Pins.Any(c=>c.Number==p.Gpio&&!c.Reserved&&!c.Note.Contains("启动")));
        selectedPin=selectedPhysical?.Gpio??-1;
    }

    private void DrawPins()
    {
        var chip = ChipCatalog.Get(project.Target);
        var package=PackageCatalog.ForProject(project);
        packageLabel.Text=package.ToString();
        var geometry=package.Geometry;
        packageSpec.Text=$"{geometry.WidthMm:0.##} × {geometry.HeightMm:0.##} mm  ·  间距 {geometry.PitchMm:0.##} mm  ·  顶视图";
        pinUsage.Text=$"{project.Pins.Count} 已分配 / {package.Pins.Count(p=>p.IsExposedGpio)} 引出 GPIO";
        if(selectedPhysical?.Gpio!=selectedPin)selectedPhysical=package.Pins.FirstOrDefault(p=>p.Gpio==selectedPin);
        diagram.SetProject(project,selectedPhysical,search.Text??"");
        resourceList.Children.Clear();
        resourceList.Children.Add(Heading("外设资源"));
        foreach(var family in new[]{("系统",new[]{"GPIO","FreeRTOS"}),("通信",chip.Peripherals.Where(p=>p.StartsWith("UART")||p.StartsWith("I2C")||p.StartsWith("SPI")).ToArray()),("模拟与定时",new[]{"ADC","LEDC","GPTimer"}),("无线",new[]{chip.Wifi?"Wi-Fi":"",chip.Bluetooth?"Bluetooth":""}.Where(p=>p.Length>0).ToArray())})
        {
            if(family.Item2.Length==0)continue;
            resourceList.Children.Add(new TextBlock{Text=family.Item1,FontSize=11,Foreground=Muted,Margin=new Thickness(4,11,0,2)});
            foreach(var resource in family.Item2)
            {
                bool enabled=resource switch{"Wi-Fi"=>project.EnableWifi,"Bluetooth"=>project.EnableBluetooth,"FreeRTOS"=>project.Tasks.Count>0,_=>project.Pins.Any(p=>p.Function.StartsWith(resource))||project.Peripherals.Any(p=>p.Instance.StartsWith(resource))};
                var row=new Grid{ColumnDefinitions=new("*,Auto")};
                row.Children.Add(new TextBlock{Text=resource,FontSize=13,VerticalAlignment=VerticalAlignment.Center,Foreground=enabled?Accent:Ink,FontWeight=enabled?FontWeight.SemiBold:FontWeight.Normal});
                var state=new TextBlock{Text=enabled?"●":"○",Foreground=enabled?Brush.Parse("#268D78"):Brush.Parse("#9AA9B9"),VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(state,1);row.Children.Add(state);
                var button=new Button{Content=row,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,Background=resource==activeResource?Brush.Parse("#DDEEF3"):enabled?Brush.Parse("#E9F5F0"):Brushes.Transparent,BorderThickness=new Thickness(0),Padding=new Thickness(7,3),MinHeight=25,CornerRadius=new CornerRadius(2)};
                button.Click+=(_,_)=>{if(activeResource!=resource)activeInstance="";activeResource=resource; if(resource is "Wi-Fi" or "Bluetooth"){workspaceTabs.SelectedIndex=2;managerTabs.SelectedIndex=0;}else if(resource=="FreeRTOS")inspectorTabs.SelectedIndex=2;else if(resource=="GPIO")inspectorTabs.SelectedIndex=0;else{inspectorTabs.SelectedIndex=1;DrawPeripherals();}DrawPins();};
                resourceList.Children.Add(button);
            }
        }
        DrawPinTable(package);
    }

    private void DrawPinTable(DevicePackage package)
    {
        pinTable.Children.Clear();
        var heading=new Grid{ColumnDefinitions=new("*,Auto"),Margin=new Thickness(0,0,0,12)};
        heading.Children.Add(new StackPanel{Spacing=4,Children={Heading("物理引脚清单"),Sub(package.ToString())}});
        var export=Button("导出 CSV",ExportPinout);Grid.SetColumn(export,1);heading.Children.Add(export);pinTable.Children.Add(heading);
        pinTable.Children.Add(TableRow(["焊盘","引脚名称","GPIO","分配信号","类别","中心坐标 mm"],true));
        foreach(var pin in package.Pins)
        {
            var assignment=project.Pins.FirstOrDefault(p=>p.Pin==pin.Gpio);
            var land=package.GetPadGeometry(pin);
            var row=TableRow([pin.Number.ToString(),pin.Name,pin.Gpio?.ToString()??"—",assignment?.Function??"—",PhysicalCategory(pin),$"{land.Xmm:0.###}, {land.Ymm:0.###}"],false);
            row.Background=pin.Number%2==0?Subtle:Panel;
            row.PointerPressed+=(_,_)=>{SelectPhysicalPin(pin);workspaceTabs.SelectedIndex=0;};
            pinTable.Children.Add(row);
        }
    }

    private static string PhysicalCategory(PhysicalPin pin)=>pin.Category switch
    {
        "Power"=>"电源 / 地","NC"=>"未连接","RF"=>"射频","Enable"=>"使能 / 复位","Dedicated"=>"专用信号",_=>"GPIO"
    };

    private static Border TableRow(string[] columns,bool header)
    {
        var grid=new Grid{ColumnDefinitions=new("70,1.25*,80,1.6*,1*,1.2*"),ColumnSpacing=9};
        for(int index=0;index<columns.Length;index++)
        {
            var field=new TextBlock{Text=columns[index],FontSize=12,Foreground=header?Muted:Ink,FontWeight=header?FontWeight.SemiBold:FontWeight.Normal,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
            Grid.SetColumn(field,index);grid.Children.Add(field);
        }
        return new Border{Background=header?Brush.Parse("#E8EDF5"):Panel,BorderBrush=Edge,BorderThickness=new Thickness(0,0,0,1),Padding=new Thickness(10,8),Child=grid};
    }

    private async Task ExportPinout()
    {
        var file=await StorageProvider.SaveFilePickerAsync(new(){Title="导出物理引脚清单",SuggestedFileName=project.Name+"-pinout.csv",DefaultExtension="csv",FileTypeChoices=[new("CSV"){Patterns=["*.csv"]}]});
        if(file?.TryGetLocalPath() is not string path)return;
        string Csv(string value)=>"\""+value.Replace("\"","\"\"")+"\"";
        var rows=new List<string>{"Pad,Name,GPIO,Function,Label,Category,X_mm,Y_mm,LandWidth_mm,LandHeight_mm"};
        var package=PackageCatalog.ForProject(project);
        foreach(var pin in package.Pins)
        {
            var assignment=project.Pins.FirstOrDefault(p=>p.Pin==pin.Gpio);
            var land=package.GetPadGeometry(pin);
            rows.Add(FormattableString.Invariant($"{pin.Number},{Csv(pin.Name)},{pin.Gpio},{Csv(assignment?.Function??"")},{Csv(assignment?.Label??"")},{pin.Category},{land.Xmm},{land.Ymm},{land.WidthMm},{land.HeightMm}"));
        }
        File.WriteAllLines(path,rows,new System.Text.UTF8Encoding(true));SetStatus("引脚清单已导出");
    }

    private void EditPin()
    {
        pinEditor.Children.Clear(); pinEditor.Children.Add(Heading("引脚属性"));
        if(selectedPhysical is null)
        {
            pinEditor.Children.Add(new Border{Background=Subtle,CornerRadius=new CornerRadius(8),Padding=new Thickness(16),Child=new StackPanel{Spacing=9,Children={new TextBlock{Text="选择物理焊盘",FontSize=16,FontWeight=FontWeight.SemiBold,Foreground=Ink},Sub("点击封装图上的引脚，查看物理编号、GPIO 能力及可用外设信号。")}}});
            return;
        }
        pinEditor.Children.Add(new Border{Background=Brush.Parse("#E2EFF2"),CornerRadius=new CornerRadius(3),Padding=new Thickness(12),Child=new StackPanel{Spacing=5,Children={Sub($"PAD {selectedPhysical.Number}  ·  {PhysicalCategory(selectedPhysical)}"),new TextBlock{Text=selectedPhysical.Name,FontSize=22,Foreground=Accent,FontWeight=FontWeight.SemiBold}}}});
        if(!selectedPhysical.IsExposedGpio){pinEditor.Children.Add(Sub("当前焊盘是固定资源，无法作为通用 GPIO 配置。"));return;}
        var pin = ChipCatalog.Get(project.Target).Pins.FirstOrDefault(p => p.Number == selectedPin);
        if (pin is null) { pinEditor.Children.Add(Sub("选择一个引脚开始配置。")); return; }
        pinEditor.Children.Add(Sub($"{pin.Name}  ·  {(pin.CanOutput?"输入 / 输出":"仅输入")}  ·  {(pin.HasPull?"内部上下拉":"无内部上下拉")}"));
        if(pin.Note.Length>0)pinEditor.Children.Add(new Border{Background=Brush.Parse("#FFF4D9"),CornerRadius=new CornerRadius(6),Padding=new Thickness(10),Child=new TextBlock{Text=pin.Note,Foreground=Brush.Parse("#865C1E"),TextWrapping=TextWrapping.Wrap}});
        if (pin.Reserved || ConfigValidator.IsMemoryReserved(project,pin.Number)) { pinEditor.Children.Add(Sub("当前配置已将此引脚保留。")); return; }
        var existing = project.Pins.FirstOrDefault(p => p.Pin == pin.Number);
        var choice = new ComboBox { ItemsSource = new[] { "未分配" }.Concat(pin.Functions).ToArray(), SelectedItem = existing?.Function ?? "未分配", HorizontalAlignment = HorizontalAlignment.Stretch };
        var label = new TextBox { Text = existing?.Label ?? "", Watermark = "自定义信号名称" };
        var up = new CheckBox { Content = "内部上拉", IsChecked = existing?.PullUp ?? false, IsEnabled = pin.HasPull };
        var down = new CheckBox { Content = "内部下拉", IsChecked = existing?.PullDown ?? false, IsEnabled = pin.HasPull };
        var locked = new CheckBox { Content = "锁定引脚", IsChecked = existing?.Locked ?? false };
        pinEditor.Children.Add(Labeled("功能",choice)); pinEditor.Children.Add(Labeled("信号标签",label)); pinEditor.Children.Add(up); pinEditor.Children.Add(down); pinEditor.Children.Add(locked);
        var apply=Button("应用引脚配置", () =>
        {
            if (existing?.Locked == true && locked.IsChecked == true && choice.SelectedItem?.ToString() != existing.Function) { SetStatus("请先取消当前引脚的锁定。"); return Task.CompletedTask; }
            project.Pins.RemoveAll(p => p.Pin == pin.Number);
            if (choice.SelectedItem?.ToString() is string function && function != "未分配")
                project.Pins.Add(new() { Pin = pin.Number, Function = function, Label = label.Text ?? "", PullUp = up.IsChecked == true, PullDown = down.IsChecked == true, Locked = locked.IsChecked == true });
            MarkChanged(); DrawPins(); EditPin(); DrawPeripherals(); Validate(); return Task.CompletedTask;
        });
        apply.Background=Accent;apply.Foreground=Brushes.White;apply.HorizontalAlignment=HorizontalAlignment.Stretch;
        apply.HorizontalContentAlignment=HorizontalAlignment.Center;pinEditor.Children.Add(apply);
    }

    private void DrawPeripherals()
    {
        peripherals.Children.Clear();
        var chip = ChipCatalog.Get(project.Target);
        string[] instances=activeResource switch
        {
            "ADC" or "LEDC"=>chip.Pins.SelectMany(p=>p.Functions).Where(f=>f.StartsWith(activeResource)).Select(f=>f.Split('_')[0]).Distinct().Order().ToArray(),
            "GPTimer"=>["GPTimer0","GPTimer1"],
            _ when chip.Peripherals.Contains(activeResource)&&activeResource!="GPIO"=>[activeResource],
            _=>[]
        };
        peripherals.Children.Add(Heading("模式与参数"));
        if(instances.Length==0){peripherals.Children.Add(Sub("从左侧资源树选择一个外设。"));return;}
        if(!instances.Contains(activeInstance))activeInstance=instances[0];
        string instance=activeInstance;
        string kind=System.Text.RegularExpressions.Regex.Replace(instance,@"\d+$","");
        var picker=new ComboBox{ItemsSource=instances,SelectedItem=instance,HorizontalAlignment=HorizontalAlignment.Stretch};
        picker.SelectionChanged+=(_,_)=>{if(picker.SelectedItem is string name&&name!=activeInstance){activeInstance=name;DrawPeripherals();}};
        peripherals.Children.Add(Labeled("外设实例",picker));
        var item=ConfigValidator.EffectivePeripherals(project).FirstOrDefault(p=>p.Instance==instance);
        bool enabled=item is not null;
        var mode=new ComboBox{ItemsSource=new[]{"停用",kind switch{"UART"=>"异步 UART","I2C"=>"I²C Master","SPI"=>"SPI Master","ADC"=>"单次采样","LEDC"=>"PWM 输出",_=>"定时器"}},SelectedIndex=enabled?1:0,HorizontalAlignment=HorizontalAlignment.Stretch};
        mode.SelectionChanged+=async(_,_)=>await RunGuarded(async()=>
        {
            if(mode.SelectedIndex==(enabled?1:0))return;
            if(mode.SelectedIndex==0)
            {
                if(project.Pins.Any(p=>p.Function.StartsWith(instance+"_")&&p.Locked)){SetStatus("存在锁定引脚。");mode.SelectedIndex=1;return;}
                if(!await ConfirmAsync("停用外设",$"清除 {instance} 的引脚及参数？")){mode.SelectedIndex=1;return;}
                project.Pins.RemoveAll(p=>p.Function.StartsWith(instance+"_"));project.Peripherals.RemoveAll(p=>p.Instance==instance);
            }
            else
            {
                string[] required=kind switch
                {
                    "UART"=>[$"{instance}_TX",$"{instance}_RX"],"I2C"=>[$"{instance}_SDA",$"{instance}_SCL"],
                    "SPI"=>[$"{instance}_SCLK",$"{instance}_MOSI",$"{instance}_MISO",$"{instance}_CS"],
                    "LEDC"=>[$"{instance}_PWM"],"ADC"=>chip.Pins.SelectMany(p=>p.Functions).Where(f=>f.StartsWith(instance+"_")&&ConfigValidator.SuggestPin(project,f).HasValue).Distinct().Take(1).ToArray(),_=>[]
                };
                var added=new List<PinAssignment>();
                foreach(string signal in required)
                {
                    if(project.Pins.Any(p=>p.Function==signal))continue;
                    int? gpio=ConfigValidator.SuggestPin(project,signal);
                    if(gpio is null){foreach(var assignment in added)project.Pins.Remove(assignment);SetStatus($"无法分配 {signal}。");mode.SelectedIndex=0;return;}
                    var next=new PinAssignment{Pin=gpio.Value,Function=signal};project.Pins.Add(next);added.Add(next);
                }
                project.Peripherals.Add(new(){Kind=kind,Instance=instance});
            }
            MarkChanged();DrawPins();DrawPeripherals();Validate();
        });
        peripherals.Children.Add(Labeled("工作模式",mode));
        if(!enabled)return;
        var parameters=kind switch
        {
            "UART"=>new[]{("BaudRate","波特率","115200"),("DataBits","数据位","8"),("Parity","校验（0/1/2）","0"),("StopBits","停止位","1")},
            "I2C"=>new[]{("SpeedHz","总线频率 Hz","100000"),("DeviceAddress","7 位设备地址","80")},
            "SPI"=>new[]{("ClockHz","时钟频率 Hz","1000000"),("Mode","SPI 模式","0")},
            "LEDC"=>new[]{("FrequencyHz","PWM 频率 Hz","1000"),("ResolutionBits","分辨率 bit","10"),("DutyPercent","占空比 %","50")},
            "GPTimer"=>new[]{("ResolutionHz","计数频率 Hz","1000000"),("PeriodUs","周期 μs","1000000")},
            _=>[]
        };
        peripherals.Children.Add(Heading("参数设置"));
        var editors=new List<(string Key,TextBox Box)>();
        foreach(var (key,label,defaultValue) in parameters)
        {
            var box=new TextBox{Text=item!.Parameters.GetValueOrDefault(key,defaultValue),HorizontalAlignment=HorizontalAlignment.Stretch};
            editors.Add((key,box));peripherals.Children.Add(Labeled(label,box));
        }
        if(editors.Count>0)peripherals.Children.Add(Button("应用参数",()=>
        {
            var config=project.Peripherals.FirstOrDefault(p=>p.Instance==instance);
            if(config is null){config=new(){Kind=kind,Instance=instance};project.Peripherals.Add(config);}
            foreach(var editor in editors)config.Parameters[editor.Key]=editor.Box.Text??"";
            MarkChanged();Validate();return Task.CompletedTask;
        }));
        var assignedSignals=chip.Pins.SelectMany(p=>p.Functions).Where(f=>f.StartsWith(instance+"_")).Distinct().Order().ToArray();
        if(assignedSignals.Length>0)peripherals.Children.Add(Heading("引脚信号"));
        foreach(string signal in assignedSignals)
        {
            var old=project.Pins.FirstOrDefault(p=>p.Function==signal);
            string[] options=new[]{"未分配"}.Concat(chip.Pins.Where(p=>PackageCatalog.IsExposed(project,p.Number)&&!p.Reserved&&!ConfigValidator.IsMemoryReserved(project,p.Number)&&p.Functions.Contains(signal)&&project.Pins.All(a=>a.Pin!=p.Number||a.Function==signal)).Select(p=>$"GPIO{p.Number}")).ToArray();
            var combo=new ComboBox{ItemsSource=options,SelectedItem=old is null?"未分配":$"GPIO{old.Pin}",IsEnabled=old?.Locked!=true,HorizontalAlignment=HorizontalAlignment.Stretch};
            combo.SelectionChanged+=async(_,_)=>await RunGuarded(()=>
            {
                if(combo.SelectedItem is not string value)return Task.CompletedTask;
                project.Pins.RemoveAll(p=>p.Function==signal);
                if(value!="未分配"&&int.TryParse(value[4..],out int gpio))project.Pins.Add(new(){Pin=gpio,Function=signal,PullUp=old?.PullUp??false,PullDown=old?.PullDown??false,Label=old?.Label??""});
                MarkChanged();DrawPins();DrawPeripherals();Validate();return Task.CompletedTask;
            });
            peripherals.Children.Add(Labeled(signal,combo));
        }
    }

    private void DrawClocks()
    {
        clocks.Children.Clear(); var chip = ChipCatalog.Get(project.Target);
        clocks.Children.Add(Heading("系统时钟配置"));
        var freq = new ComboBox { ItemsSource = chip.CpuFrequenciesMHz, SelectedItem = project.CpuFrequencyMHz, Width = 130 };
        var cpuValue=new TextBlock{Text=$"{project.CpuFrequencyMHz} MHz",FontSize=22,FontWeight=FontWeight.SemiBold,Foreground=Accent};
        freq.SelectionChanged += (_,_) => { if (freq.SelectedItem is int mhz) { project.CpuFrequencyMHz=mhz;cpuValue.Text=$"{mhz} MHz";MarkChanged();DrawPins();Validate(); } };
        Control Node(string label,Control value)=>new Border{Background=Subtle,BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),MinWidth=140,Padding=new Thickness(16),Child=new StackPanel{Spacing=9,Children={Sub(label),value}}};
        var tree = new WrapPanel();
        foreach(var node in new Control[]{Node("晶振 / 时钟源",Heading("XTAL")),new TextBlock{Text="→",FontSize=22,Foreground=Muted,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0)},Node("CPU 时钟",cpuValue),new TextBlock{Text="→",FontSize=22,Foreground=Muted,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0)},Node("外设时钟",Heading("ESP-IDF 自动")),new TextBlock{Text="→",FontSize=22,Foreground=Muted,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0)},Node("外设分频",Heading("Driver"))})tree.Children.Add(node);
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
        bar.Children.Add(Button("默认模板", () => { project.Partitions = [new() {Name="nvs",Subtype="nvs",Offset="0x9000",Size="24K"},new() {Name="phy_init",Subtype="phy",Size="4K"},new() {Name="factory",Type="app",Subtype="factory",Size="1M"}]; MarkChanged(); DrawPartitions(); Validate(); return Task.CompletedTask; }));
        bar.Children.Add(Button("添加分区", () => { project.Partitions.Add(new() { Name=$"data{project.Partitions.Count}",Subtype="nvs",Size="24K" }); MarkChanged(); DrawPartitions(); Validate(); return Task.CompletedTask; }));
        bar.Children.Add(Button("使用 SDK 默认", () => { project.Partitions.Clear(); MarkChanged(); DrawPartitions(); Validate(); return Task.CompletedTask; }));
        partitions.Children.Add(bar);
        if(project.Partitions.Count>0)
        {
            try
            {
                var segments=ConfigValidator.LayoutPartitions(project);double capacity=project.FlashSizeMb*1048576.0;
                var memory=new Grid{Height=42,ClipToBounds=true};
                long next=0;
                void Segment(long bytes,string label,IBrush color)
                {
                    if(bytes<=0)return;
                    int col=memory.ColumnDefinitions.Count;memory.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(bytes,GridUnitType.Star)));
                    var block=new Border{Background=color,Margin=new Thickness(1,0),CornerRadius=new CornerRadius(4),Child=new TextBlock{Text=bytes>capacity*.14?label:"",FontSize=11,Foreground=Brushes.White,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis}};
                    ToolTip.SetTip(block,$"{label} · {bytes/1024.0:F0} KiB");Grid.SetColumn(block,col);memory.Children.Add(block);
                }
                foreach(var (p,start,size) in segments)
                {
                    Segment(start-next,"保留 / 空闲",Brush.Parse("#A5B2C4"));Segment(size,p.Name,p.Type=="app"?Accent:Brush.Parse("#278C7D"));next=start+size;
                }
                Segment((long)capacity-next,"空闲",Brush.Parse("#A5B2C4"));partitions.Children.Add(memory);
                partitions.Children.Add(Sub($"已布局 {next/1048576.0:F2} MiB / {capacity/1048576.0:F0} MiB"));
            }
            catch(Exception ex) when(ex is FormatException or OverflowException){partitions.Children.Add(Sub("请先修正分区参数。"));}
        }
        foreach (var partition in project.Partitions.ToArray())
        {
            var fields = new[] { ("名称",partition.Name),("类型",partition.Type),("子类型",partition.Subtype),("偏移",partition.Offset),("大小",partition.Size),("标记",partition.Flags) };
            var boxes = fields.Select(f => new TextBox { Text=f.Item2, Width=110 }).ToArray();
            var row = new WrapPanel(); for(int i=0;i<fields.Length;i++){var control=Labeled(fields[i].Item1,boxes[i]);control.Margin=new Thickness(0,0,8,6);row.Children.Add(control);}
            row.Children.Add(Button("应用", () => { partition.Name=boxes[0].Text??"";partition.Type=boxes[1].Text??"";partition.Subtype=boxes[2].Text??"";partition.Offset=boxes[3].Text??"";partition.Size=boxes[4].Text??"";partition.Flags=boxes[5].Text??""; MarkChanged(); DrawPartitions(); Validate(); return Task.CompletedTask; }));
            row.Children.Add(Button("删除", () => { project.Partitions.Remove(partition); MarkChanged(); DrawPartitions(); Validate(); return Task.CompletedTask; }));
            partitions.Children.Add(Card(row));
        }
    }

    private void DrawTasks()
    {
        tasks.Children.Clear(); tasks.Children.Add(Heading("FreeRTOS 任务"));
        tasks.Children.Add(Button("新增任务", () => { project.Tasks.Add(new() { Name=$"worker{project.Tasks.Count}" }); MarkChanged(); DrawTasks(); Validate(); return Task.CompletedTask; }));
        foreach (var task in project.Tasks.ToArray())
        {
            var name=new TextBox { Text=task.Name,Width=140 };var prio=new TextBox {Text=task.Priority.ToString(),Width=75};var stack=new TextBox {Text=task.StackSize.ToString(),Width=100};
            var core=new ComboBox { ItemsSource=Enumerable.Range(-1,ChipCatalog.Get(project.Target).CoreCount+1).ToArray(),SelectedItem=task.Core,Width=80 };
            var row=new WrapPanel {Children={Labeled("名称",name),Labeled("优先级",prio),Labeled("栈字节",stack),Labeled("核 (-1 自动)",core)}};
            row.Children.Add(Button("应用",()=>{if(int.TryParse(prio.Text,out int p)&&int.TryParse(stack.Text,out int s)&&core.SelectedItem is int c){task.Name=name.Text??"";task.Priority=p;task.StackSize=s;task.Core=c;MarkChanged();Validate();}return Task.CompletedTask;}));
            row.Children.Add(Button("删除",()=>{project.Tasks.Remove(task);MarkChanged();DrawTasks();Validate();return Task.CompletedTask;}));
            tasks.Children.Add(Card(row));
        }
    }

    private void DrawSystem()
    {
        system.Children.Clear();
        system.Children.Add(Heading("工程及开发环境"));
        var name = new TextBox { Text = project.Name, Width = 300 };
        var sdk = new TextBox { Text = project.SdkPath, Width = 500 };
        var flash = new ComboBox { ItemsSource = new[] { 2, 4, 8, 16, 32 }, SelectedItem = project.FlashSizeMb, Width = 120 };
        var chip = ChipCatalog.Get(project.Target);
        var wifi = new CheckBox { Content = "启用原生 Wi-Fi STA", IsChecked = project.EnableWifi, IsEnabled = chip.Wifi };
        var ble = new CheckBox { Content = "启用 BLE NimBLE", IsChecked = project.EnableBluetooth, IsEnabled = chip.Bluetooth };
        var memory = new CheckBox { Content = "ESP32-S3 Octal Flash / PSRAM 引脚保护", IsChecked = project.OctalMemory, IsEnabled = chip.Target == "esp32s3" };
        system.Children.Add(Labeled("工程名称", name));

        var espIdfRadio = new RadioButton { Content = "ESP-IDF", GroupName = "project-framework", FontSize = 13 };
        var pioRadio = new RadioButton { Content = "PlatformIO", GroupName = "project-framework", FontSize = 13 };
        bool pioSupported = ProjectFrameworks.SupportsPlatformIO(project.Target);
        pioRadio.IsEnabled = pioSupported;
        if (project.Framework == ProjectFrameworks.PlatformIO && pioSupported) pioRadio.IsChecked = true;
        else espIdfRadio.IsChecked = true;
        system.Children.Add(Labeled("开发框架", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { espIdfRadio, pioRadio } }));
        if (!pioSupported)
            system.Children.Add(Sub("当前芯片没有官方 PlatformIO 开发板映射，只能使用 ESP-IDF。"));

        var sdkChoices = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12.5, MaxDropDownHeight = 360 };
        var sdkInfo = new TextBlock { FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap };
        var discover = Button("自动发现 SDK", () =>
        {
            sdk.Text = SdkRunner.Discover() ?? "";
            RefreshSdkChoices(sdk.Text);
            return Task.CompletedTask;
        });
        var install = Button("下载并安装 ESP-IDF…", InstallSdkAsync);
        var sdkBlock = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Sub("检测到的 ESP-IDF 安装："),
                sdkChoices,
                Labeled("ESP-IDF SDK 路径", sdk),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { discover, install } },
                sdkInfo
            }
        };
        var pioNote = Sub("PlatformIO 会使用官方 platformio/espressif32@6.12.0 内置的 ESP-IDF 5.5.0；生成的源码与配置会按该版本适配。");
        pioNote.TextWrapping = TextWrapping.Wrap;
        system.Children.Add(sdkBlock);
        system.Children.Add(pioNote);
        var installations = Array.Empty<SdkInstallation>();
        bool updatingSdkChoice = false;

        void UpdateSdkInfo()
        {
            string path = (sdk.Text ?? "").Trim();
            sdkInfo.Foreground = Muted;
            if (path.Length == 0)
            {
                sdkInfo.Text = "尚未选择 ESP-IDF。可以安装新版本，或填写已有 SDK 的路径。";
                return;
            }
            string? version = SdkRunner.ReadVersion(path);
            if (version is null)
            {
                sdkInfo.Foreground = Brush.Parse("#A32B3C");
                sdkInfo.Text = "无法读取该路径的 ESP-IDF 版本，请选择包含 tools/idf.py 的目录。";
                return;
            }
            if (!IdfVersionSupport.TryGetProfile(version, out var profile))
            {
                sdkInfo.Foreground = Brush.Parse("#A32B3C");
                sdkInfo.Text = $"检测到 ESP-IDF {version}，但软件仅适配 {IdfVersionSupport.SupportedRange}。请选择受支持的版本。";
                return;
            }
            if (!IdfVersionSupport.SupportsTarget(profile.Version, project.Target))
            {
                sdkInfo.Foreground = Brush.Parse("#A8661A");
                sdkInfo.Text = $"ESP-IDF {profile.Version} 不支持当前目标 {chip.Name}，请更换 SDK 版本。";
                return;
            }
            sdkInfo.Text = $"已适配 ESP-IDF {profile.Version}：将按该版本生成对应的依赖、构建配置与源码。";
        }

        void RefreshSdkChoices(string? preferredPath = null)
        {
            installations = SdkRunner.DiscoverAll().ToArray();
            string wanted = (preferredPath ?? sdk.Text ?? "").Trim();
            updatingSdkChoice = true;
            sdkChoices.ItemsSource = installations.Select(item => $"{item.Version}  ·  {item.Path}").ToArray();
            sdkChoices.SelectedIndex = Array.FindIndex(installations, item => string.Equals(item.Path, wanted, StringComparison.OrdinalIgnoreCase));
            updatingSdkChoice = false;
            sdkChoices.IsEnabled = installations.Length > 0;
            UpdateSdkInfo();
        }

        async Task InstallSdkAsync()
        {
            string? selectedPath = sdk.Text?.Trim();
            string initialVersion = (selectedPath is { Length: > 0 } ? SdkRunner.ReadVersion(selectedPath) : null) ?? EspIdfInstaller.DefaultIdfVersion;
            string? installed = await EspIdfSetupDialog.InstallAsync(this, initialVersion, project.Target);
            if (installed is null) return;
            sdk.Text = installed;
            RefreshSdkChoices(installed);
            SetStatus("ESP-IDF 安装完成，已选择新版本。");
        }

        sdkChoices.SelectionChanged += (_, _) =>
        {
            if (updatingSdkChoice || sdkChoices.SelectedIndex < 0 || sdkChoices.SelectedIndex >= installations.Length) return;
            sdk.Text = installations[sdkChoices.SelectedIndex].Path;
            UpdateSdkInfo();
        };
        sdk.TextChanged += (_, _) => UpdateSdkInfo();
        espIdfRadio.IsCheckedChanged += (_, _) => { if (espIdfRadio.IsChecked == true) { sdkBlock.IsVisible = true; pioNote.IsVisible = false; } };
        pioRadio.IsCheckedChanged += (_, _) => { if (pioRadio.IsChecked == true) { sdkBlock.IsVisible = false; pioNote.IsVisible = true; } };
        RefreshSdkChoices(project.SdkPath);
        bool showEspIdf = espIdfRadio.IsChecked == true;
        sdkBlock.IsVisible = showEspIdf;
        pioNote.IsVisible = !showEspIdf;

        system.Children.Add(Labeled("Flash 容量 (MB)", flash));
        system.Children.Add(wifi);
        system.Children.Add(ble);
        system.Children.Add(memory);
        var kconfig = new TextBox { Text = string.Join('\n', project.Kconfig.Select(p => $"{p.Key}={p.Value}")), AcceptsReturn = true, Height = 125, Watermark = "CONFIG_...=y", FontFamily = new("Consolas") };
        system.Children.Add(Labeled("附加 Kconfig 参数（一行一项）", kconfig));
        system.Children.Add(Button("应用工程配置", () =>
        {
            var items = new Dictionary<string, string>();
            foreach (var row in (kconfig.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var pair = row.Split('=', 2);
                if (pair.Length != 2 || !items.TryAdd(pair[0].Trim(), pair[1].Trim())) { SetStatus("Kconfig 格式无效或出现重复参数。"); return Task.CompletedTask; }
            }
            project.Name = name.Text ?? "";
            project.Framework = espIdfRadio.IsChecked == true ? ProjectFrameworks.EspIdf : ProjectFrameworks.PlatformIO;
            project.SdkPath = sdk.Text ?? "";
            project.FlashSizeMb = flash.SelectedItem is int size ? size : 4;
            project.EnableWifi = wifi.IsChecked == true;
            project.EnableBluetooth = ble.IsChecked == true;
            project.OctalMemory = memory.IsChecked == true;
            project.Kconfig = items;
            MarkChanged();
            RefreshAll();
            return Task.CompletedTask;
        }));
        system.Children.Add(Sub($"软件已适配 ESP-IDF {IdfVersionSupport.SupportedRange}，会按所选版本生成对应代码；PlatformIO 使用内置的 ESP-IDF {ProjectFrameworks.PlatformIoIdfVersion}。"));
    }

    private void Validate()
    {
        var messages = ConfigValidator.Validate(project); diagnostics.Children.Clear(); diagnostics.Children.Add(Heading("实时配置检查"));
        foreach (var diagnostic in messages) diagnostics.Children.Add(new Border{Background=Brush.Parse(diagnostic.Severity=="错误"?"#FDECEC":"#FFF5DF"),CornerRadius=new CornerRadius(7),Padding=new Thickness(10),Child=new TextBlock { Text=$"{diagnostic.Severity} · {diagnostic.Message}", Foreground=diagnostic.Severity=="错误"?Brush.Parse("#A32B3C"):Brush.Parse("#825919"),TextWrapping=TextWrapping.Wrap }});
        if(messages.Count==0)diagnostics.Children.Add(Sub("当前配置通过已实现的校验规则。"));
        counts.Text=$"{project.Pins.Count} 引脚  ·  {messages.Count(d=>d.Severity=="错误")} 错误  ·  {messages.Count(d=>d.Severity=="警告")} 警告";
    }

    public async Task SaveProjectAsync()
    {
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
        dirty=false;selectedPin=-1;selectedPhysical=null;ShowWorkspace();SetStatus("工程已打开");
    }

    private async Task Open()
    {
        if(dirty&&!await ConfirmAsync("打开工程","当前工程修改尚未保存，继续打开其他工程？"))return;
        var files=await StorageProvider.OpenFilePickerAsync(new(){Title="打开工程配置",FileTypeFilter=[new("ESP32CubeMX 工程"){Patterns=["*.espmx"]}]});
        if(files.FirstOrDefault()?.TryGetLocalPath() is string path)OpenProject(path);
    }

    private async Task NewProject()
    {
        if(hasProject&&dirty&&!await ConfirmAsync("新建工程","当前工程修改尚未保存，继续新建？"))return;
        hasProject=false;dirty=false;projectFile=null;generatedDirectory=null;selectedPin=-1;selectedPhysical=null;
        ShowChipPicker();
    }

    public async Task Generate()
    {
        var errors=ConfigValidator.Validate(project).Where(d=>d.Severity=="错误").ToArray();
        if(errors.Length!=0){SetStatus("请先解决配置检查中的错误。");workspaceTabs.SelectedIndex=3;toolTabs.SelectedIndex=1;return;}
        if(generatedDirectory is null)
        {
            var dirs=await StorageProvider.OpenFolderPickerAsync(new(){Title="选择生成工程的目录"});
            if(dirs.FirstOrDefault()?.TryGetLocalPath() is not string path)return;
            generatedDirectory=path;
        }
        ProjectGenerator.Generate(project,generatedDirectory);projectFile=Path.Combine(generatedDirectory,"project.espmx");dirty=false;
        SetStatus("工程生成完成 · "+generatedDirectory);
    }

    public async Task<bool> ConfirmAsync(string title,string message)
    {
        var dialog=new Window{Title=title,Icon=Ui.AppIcon,Width=440,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,CanResize=false,Background=Panel,Foreground=Ink};
        var body=new StackPanel{Spacing=20,Margin=new Thickness(22),Children={new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap}}};
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=10};
        var no=new Button{Content="取消"};no.Click+=(_,_)=>dialog.Close(false);var yes=new Button{Content="确认"};yes.Click+=(_,_)=>dialog.Close(true);actions.Children.Add(no);actions.Children.Add(yes);body.Children.Add(actions);dialog.Content=body;
        return await dialog.ShowDialog<bool>(this);
    }

    public void SetStatus(string text)=>Dispatcher.UIThread.Post(()=>status.Text=text);
    private void MarkChanged(){dirty=true;Title=$"ESP32CubeMX — {project.Name} *";}
    private async Task RunGuarded(Func<Task> action){try{await action();}catch(Exception ex){SetStatus(ex.Message);}}
    private Task InvokeAction(Func<MainWindow,Task>? action)=>action?.Invoke(this)??Task.CompletedTask;
    // Lucian UX/UI Prompt #416 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#416
    private Control BuildPreviewPage()
    {
        var head=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=12};
        head.Children.Add(previewFiles);var reload=QuietButton("刷新预览",()=>{RefreshPreview();return Task.CompletedTask;});
        Grid.SetColumn(reload,1);head.Children.Add(reload);
        previewFiles.SelectionChanged+=(_,_)=>{if(previewFiles.SelectedItem is string name&&previewContents.TryGetValue(name,out var code))previewCode.Text=code;};
        var page=new Grid{RowDefinitions=new("Auto,*"),RowSpacing=12};
        page.Children.Add(head);Grid.SetRow(previewCode,1);page.Children.Add(previewCode);return Card(page);
    }
    private void RefreshPreview()
    {
        if (refreshingPreview) return;
        refreshingPreview = true;
        try
        {
            previewContents.Clear();
            if(ConfigValidator.Validate(project).Any(d=>d.Severity=="错误"))
            {
                previewFiles.ItemsSource=Array.Empty<string>();previewCode.Text="请先在配置检查页面解决错误。";return;
            }
            try{foreach(var pair in ProjectGenerator.Render(project))previewContents[pair.Key]=pair.Value;}
            catch(Exception ex){previewCode.Text=ex.Message;return;}
            previewFiles.ItemsSource=previewContents.Keys.ToArray();previewFiles.SelectedIndex=previewContents.Count>0?0:-1;
        }
        finally
        {
            refreshingPreview = false;
        }
    }
    private Button Button(string label,Func<Task> action)
    {
        var button=new Button{Content=label,Padding=new Thickness(12,7),CornerRadius=new CornerRadius(7),Background=Panel,BorderBrush=Edge,BorderThickness=new Thickness(1),Foreground=Ink,FontSize=13};
        button.Click+=async(_,_)=>await RunGuarded(action);return button;
    }
    private Button QuietButton(string label,Func<Task> action)
    {
        var button=Button(label,action);button.Background=Subtle;button.BorderThickness=new Thickness(0);return button;
    }
    private static TextBlock Heading(string text)=>new(){Text=text,FontSize=15,FontWeight=FontWeight.SemiBold,Foreground=Ink};
    private static TextBlock Sub(string text)=>new(){Text=text,Foreground=Muted,TextWrapping=TextWrapping.Wrap,FontSize=12};
    private static Control LegendSwatch(string text,string color)=>new StackPanel{Orientation=Orientation.Horizontal,Spacing=5,Margin=new Thickness(0,0,9,4),Children={new Border{Background=Brush.Parse(color),Width=9,Height=9,CornerRadius=new CornerRadius(2),VerticalAlignment=VerticalAlignment.Center},new TextBlock{Text=text,FontSize=11,Foreground=Muted,VerticalAlignment=VerticalAlignment.Center}}};
    private static StackPanel Labeled(string label,Control field)=>new(){Spacing=5,Children={Sub(label),field}};
    private static Border Card(Control child)=>new(){Background=Panel,BorderBrush=Edge,BorderThickness=new Thickness(1),Padding=new Thickness(10),CornerRadius=new CornerRadius(3),Child=child};
    private static Border PageCard(Control child){var card=Card(Scroll(child));card.Margin=new Thickness(0,10,0,0);return card;}
    private static ScrollViewer Scroll(Control control)=>new(){Content=control,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
    private static TabItem Tab(string header,Control content)=>new(){Header=header,Content=content,FontSize=13,FontWeight=FontWeight.SemiBold,Padding=new Thickness(12,7)};
}
