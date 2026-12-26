using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ESP32CubeMX.Core;
using ESP32CubeMX.Updater;

namespace ESP32CubeMX.Desktop;

public sealed partial class MainWindow : Window
{
    // Workspace hierarchy: physical device is primary, contextual properties secondary, diagnostics tertiary.
    // Palette adapted from Lucian UX/UI Prompt light theme, with an engineering-oriented blue accent.
    private static readonly IBrush Ink = Ui.Ink, Muted = Ui.Muted,
        Accent = Ui.Accent, Panel = Ui.Panel, Edge = Ui.Edge,
        Page = Ui.Page, Subtle = Ui.Subtle;
    private ProjectConfig project = new() { SdkPath = SdkRunner.Discover() ?? "" };
    private string? projectFile;
    private string? generatedDirectory;
    private bool dirty, hasProject, refreshingPreview;
    private readonly ContentControl pageHost = new();
    private Control? workspacePage;
    private int selectedPin = -1;
    private PhysicalPin? selectedPhysical;
    private readonly TextBlock status = new() { Text = "就绪", Foreground = Muted };
    private readonly TextBlock counts = new() { Foreground = Accent };
    private readonly TextBlock targetTitle = new() { FontSize = 20, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock targetInfo = new() { Foreground = Muted, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox search = new() { Watermark = "搜索引脚 / 功能 / 标签" };
    private readonly TextBox resourceSearch = new() { Watermark = "搜索外设", FontSize=12 };
    private readonly StackPanel pinEditor = new() { Spacing = 9 }, resourceList = new() { Spacing = 4 }, pinTable = new() { Spacing = 0 };
    private readonly PackageDiagram diagram = new();
    private readonly TextBlock zoomLabel = new() { Text = "适应", Foreground = Muted, VerticalAlignment=VerticalAlignment.Center };
    private readonly TextBlock packageLabel = new(){FontSize=16,FontWeight=FontWeight.SemiBold,Foreground=Ink};
    private readonly TextBlock packageSpec = new(){FontSize=12,Foreground=Muted};
    private readonly TextBlock pinUsage = new(){Foreground=Muted,FontSize=12};
    private readonly ContentControl workspaceBody = new();
    private readonly List<(Button Button,Control Page,IBrush Fill,IBrush Ink,IBrush Active)> workspaceNavigation=[];
    private readonly TabControl inspectorTabs = new(), managerTabs = new(), toolTabs = new();
    private string activeResource="GPIO";
    private string activeInstance="";
    private int activePeripheralSection;
    private readonly TextBox previewCode = new(){AcceptsReturn=true,IsReadOnly=true,FontFamily=new("Cascadia Mono, Consolas"),FontSize=12,TextWrapping=TextWrapping.NoWrap};
    private readonly ComboBox previewFiles = new(){HorizontalAlignment=HorizontalAlignment.Stretch};
    private readonly Dictionary<string,string> previewContents=[];
    private readonly StackPanel peripherals = new() { Spacing = 10 }, clocks = new() { Spacing = 12 }, partitions = new() { Spacing = 10 }, system = new() { Spacing = 10 }, diagnostics = new() { Spacing = 6 };
    private readonly StackPanel tasks = new() { Spacing = 10 };
    private string clockNotice="";
    private bool showDisabledClockBranches;
    private readonly Button generateButton = new() { Content = "生成代码" };
    private Button? undoButton,redoButton;
    private readonly Stack<string> undoHistory=new(),redoHistory=new();
    private string snapshot="",savedSnapshot="";
    public bool IsDirty => hasProject&&(dirty||projectFile is null);
    public bool HasProject => hasProject;
    internal string CurrentChipName => ChipCatalog.Get(project.Target).Name;
    internal void OpenCurrentChipDocumentation() => Ui.OpenUrl(ChipCatalog.Get(project.Target).Documentation);
    public event Func<MainWindow, Task>? SettingsRequested;

    public MainWindow()
    {
        Title = "SECubemx";
        Icon = Ui.AppIcon;
        Width = 1500; Height = 900; MinWidth = 1080; MinHeight = 700;
        Background = Page; Foreground = Ink;
        FontFamily = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        search.TextChanged += (_, _) => DrawPins();
        resourceSearch.TextChanged += (_,_) => {if(hasProject)DrawPins();};
        diagram.PinSelected+=SelectPhysicalPin;
        diagram.PinMenuRequested+=ShowPinMenu;
        diagram.ZoomChanged+=ratio=>zoomLabel.Text=$"{ratio*100:F0}%";
        generateButton.Click += async (_, _) => await RunGuarded(Generate);
        Content = BuildLayout();
        Closing += async (_, e) =>
        {
            if(closeApproved||(!IsDirty&&!IsAiBusy&&!preparingToClose))return;
            e.Cancel=true;
            if(await PrepareForCloseAsync("退出软件"))CloseAfterPreparation();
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
            Width = 36, Height = 36, CornerRadius = new CornerRadius(9), Background = Brushes.Transparent,
            Child = new Image { Source=Ui.AppBitmap,Stretch=Stretch.Uniform },ClipToBounds=true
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
                        new TextBlock { Text = ProductIdentity.DisplayName, FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = Ink },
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
        // Brand symbols from Simple Icons (CC0), https://simpleicons.org/.
        var links=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,VerticalAlignment=VerticalAlignment.Center};
        var ai=Button("AI自动配置",OpenAiChatAsync);
        ai.Background=Brush.Parse("#6545B5");ai.Foreground=Brushes.White;ai.BorderThickness=new Thickness(0);
        ai.FontWeight=FontWeight.SemiBold;ai.CornerRadius=new CornerRadius(9);ai.Padding=new Thickness(15,7);
        ToolTip.SetTip(ai,"打开独立的 AI 配置助手");
        links.Children.Add(ai);
        links.Children.Add(RepositoryButton("GitHub",UpdateManager.GitHub,"M12 .297c-6.63 0-12 5.373-12 12 0 5.303 3.438 9.8 8.205 11.385.6.113.82-.258.82-.577 0-.285-.01-1.04-.015-2.04-3.338.724-4.042-1.61-4.042-1.61C4.422 18.07 3.633 17.7 3.633 17.7c-1.087-.744.084-.729.084-.729 1.205.084 1.838 1.236 1.838 1.236 1.07 1.835 2.809 1.305 3.495.998.108-.776.417-1.305.76-1.605-2.665-.3-5.466-1.332-5.466-5.93 0-1.31.465-2.38 1.235-3.22-.135-.303-.54-1.523.105-3.176 0 0 1.005-.322 3.3 1.23.96-.267 1.98-.399 3-.405 1.02.006 2.04.138 3 .405 2.28-1.552 3.285-1.23 3.285-1.23.645 1.653.24 2.873.12 3.176.765.84 1.23 1.91 1.23 3.22 0 4.61-2.805 5.625-5.475 5.92.42.36.81 1.096.81 2.22 0 1.606-.015 2.896-.015 3.286 0 .315.21.69.825.57C20.565 22.092 24 17.592 24 12.297c0-6.627-5.373-12-12-12Z",Brush.Parse("#24292F")));
        links.Children.Add(RepositoryButton("Gitee",UpdateManager.Gitee,"M11.984 0A12 12 0 0 0 0 12a12 12 0 0 0 12 12 12 12 0 0 0 12-12A12 12 0 0 0 12 0a12 12 0 0 0-.016 0zm6.09 5.333c.328 0 .593.266.592.593v1.482a.594.594 0 0 1-.593.592H9.777c-.982 0-1.778.796-1.778 1.778v5.63c0 .327.266.592.593.592h5.63c.982 0 1.778-.796 1.778-1.778v-.296a.593.593 0 0 0-.592-.593h-4.15a.592.592 0 0 1-.592-.592v-1.482a.593.593 0 0 1 .593-.592h6.815c.327 0 .593.265.593.592v3.408a4 4 0 0 1-4 4H5.926a.593.593 0 0 1-.593-.593V9.778a4.444 4.444 0 0 1 4.445-4.444h8.296Z",Brush.Parse("#C71D23")));
        links.Children.Add(settings);Grid.SetColumn(links,1);brand.Children.Add(links);
        return new Border { Background = Brush.Parse("#F7FBFC"), BorderBrush = Brush.Parse("#E4EDF0"), BorderThickness = new Thickness(0, 0, 0, 1), Child = brand };
    }

    private Button RepositoryButton(string name,string url,string path,IBrush fill)
    {
        var button=QuietButton(name,()=>{Ui.OpenUrl(url);return Task.CompletedTask;});
        button.Content=new PathIcon{Data=Geometry.Parse(path),Width=22,Height=22,Foreground=fill};
        button.Width=38;button.Height=36;button.Padding=new Thickness(6);
        button.Background=Brushes.Transparent;button.HorizontalContentAlignment=HorizontalAlignment.Center;button.VerticalContentAlignment=VerticalAlignment.Center;
        AutomationProperties.SetName(button,"打开 "+name+" 项目仓库");ToolTip.SetTip(button,"打开 "+name+" 项目仓库");return button;
    }

    private Control BuildWorkspace()
    {
        var view = new Grid { RowDefinitions = new("Auto,Auto,*") };
        var toolbar=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=16};
        var bar = new WrapPanel { Orientation = Orientation.Horizontal };
        void Tool(Control c) { c.Margin = new Thickness(0,0,6,0); bar.Children.Add(c); }
        Tool(QuietButton("＋ 新建", NewProject));Tool(QuietButton("打开", Open));Tool(QuietButton("保存", SaveProjectAsync));Tool(QuietButton("从嘉立创更新配置", UpdateFromEasyEdaAsync));
        undoButton=QuietButton("撤销",()=>{RestoreHistory(undoHistory,redoHistory);return Task.CompletedTask;});redoButton=QuietButton("重做",()=>{RestoreHistory(redoHistory,undoHistory);return Task.CompletedTask;});Tool(undoButton);Tool(redoButton);
        toolbar.Children.Add(bar);
        generateButton.Background=Accent;generateButton.Foreground=Brushes.White;generateButton.Padding=new Thickness(16,7);generateButton.FontWeight=FontWeight.SemiBold;generateButton.CornerRadius=new CornerRadius(8);
        Grid.SetColumn(generateButton,1);toolbar.Children.Add(generateButton);
        view.Children.Add(new Border{Background=Panel,Padding=new Thickness(12,8),BorderBrush=Edge,BorderThickness=new Thickness(0,0,0,1),Child=toolbar});

        var navigation=new Grid{ColumnDefinitions=new("*,*,*,*,*,*,*"),ColumnSpacing=7,Margin=new Thickness(10,8,10,8)};
        void AddPage(string title,Control page,bool violet,string tip)
        {
            int index=workspaceNavigation.Count;
            var button=new Button{Content=title,MinHeight=42,Padding=new Thickness(8,8),CornerRadius=new CornerRadius(6),BorderThickness=new Thickness(0),FontSize=14,FontWeight=FontWeight.SemiBold,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center};
            workspaceNavigation.Add((button,page,Brush.Parse(violet?"#EEE8FB":"#E2EDFA"),Brush.Parse(violet?"#5A389B":"#23558B"),Brush.Parse(violet?"#6944AE":"#2662A8")));
            button.Click+=(_,_)=>SelectWorkspace(index);ToolTip.SetTip(button,tip);AutomationProperties.SetName(button,title);
            Grid.SetColumn(button,index);navigation.Children.Add(button);
        }
        AddPage("引脚与配置",BuildPinPage(),false,"分配 GPIO、选择外设和设置 FreeRTOS");
        AddPage("时钟配置",PageCard(clocks),false,"CPU 与外设时钟源");
        managerTabs.Items.Add(Tab("工程设置",PageCard(system)));
        managerTabs.Items.Add(Tab("Flash 分区",PageCard(partitions)));
        managerTabs.Items.Add(Tab("代码预览",BuildPreviewPage()));
        managerTabs.Items.Add(Tab("SDK 配置", PageCard(sdkSettings)));
        managerTabs.Items.Add(Tab("无线通信", PageCard(wirelessSettings)));
        managerTabs.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.Source,managerTabs)&&managerTabs.SelectedIndex==2)RefreshPreview();};
        AddPage("工程管理",managerTabs,true,"工程设置、分区、代码预览、SDK 和无线通信");
        toolTabs.Items.Add(Tab("引脚总览",PageCard(pinTable)));
        toolTabs.Items.Add(Tab("配置检查",PageCard(diagnostics)));
        toolTabs.Items.Add(Tab("芯片数据库",PageCard(hardwareDetails)));
        toolTabs.Items.Add(Tab("DMA 与中断",PageCard(resourceSettings)));
        toolTabs.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.Source,toolTabs)&&toolTabs.SelectedIndex==3&&hasProject)DrawResources();};
        AddPage("工具",toolTabs,true,"引脚总览、配置检查、芯片数据库、DMA 与中断");
        AddPage("电源配置",PageCard(powerSettings),false,"低功耗与唤醒设置");
        AddPage("组件管理",PageCard(componentSettings),true,"组件库和中间件依赖");
        AddPage("开发与验证",BuildEngineeringWorkspace(),true,"器件手册、板级驱动、AI 业务固件、编译、软件仿真、迁移和时序分析");
        Grid.SetRow(navigation,1);view.Children.Add(navigation);
        workspaceBody.Margin=new Thickness(8,0,8,5);Grid.SetRow(workspaceBody,2);view.Children.Add(workspaceBody);
        SelectWorkspace(0);
        return view;
    }

    private void SelectWorkspace(int index)
    {
        for(int i=0;i<workspaceNavigation.Count;i++)
        {
            var entry=workspaceNavigation[i];bool selected=i==index;
            entry.Button.Background=selected?entry.Active:entry.Fill;
            entry.Button.Foreground=selected?Brushes.White:entry.Ink;
            entry.Button.FontWeight=selected?FontWeight.Bold:FontWeight.SemiBold;
        }
        workspaceBody.Content=workspaceNavigation[index].Page;
        if(!hasProject)return;
        if(index==1)DrawClocks();
        if(index==2&&managerTabs.SelectedIndex==2)RefreshPreview();
        if(index==3&&toolTabs.SelectedIndex==3)DrawResources();
        if(index==4)DrawPower();
        if(index==6)DrawEngineeringPage();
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
        Title = "SECubemx";
        var page = new WelcomePage();
        page.NewRequested += () => _ = RunGuarded(NewProject);
        page.OpenRequested += () => _ = RunGuarded(Open);
        page.ImportRequested += () => _ = RunGuarded(ImportFromEasyEdaAsync);
        page.ImportFileRequested += () => _ = RunGuarded(ImportSnapshotFileAsync);
        page.NewStm32Requested += () => _ = RunGuarded(()=>OpenStm32Async());
        page.OpenStm32Requested += () => _ = RunGuarded(OpenStm32FromPickerAsync);
        pageHost.Content = page;
        SetStatus("就绪");
    }

    private void ShowChipPicker()
    {
        hasProject = false;
        counts.Text = "";
        Title = "SECubemx — 新建工程";
        var page = new ChipPickerPage();
        page.BackRequested += ShowWelcome;
        page.StartRequested += selection =>
        {
            var chip = ChipCatalog.Get(selection.Target);
            var config = new ProjectConfig
            {
                Name = "MyESP32Project",
                Target = selection.Target,
                PackageId = selection.PackageId,
                Framework = selection.Framework,
                CpuFrequencyMHz = chip.CpuFrequenciesMHz.Max(),
                SdkPath = selection.SdkPath
            };
            StartProjectConfig(config);
        };
        pageHost.Content = page;
        SetStatus("选择芯片和封装");
    }

    private void StartProjectConfig(ProjectConfig config)
    {
        project=config;
        ApplySelectedMemory(PackageCatalog.ForProject(project));
        projectFile=null;
        generatedDirectory=null;
        selectedPin=-1;
        selectedPhysical=null;
        dirty=false;
        activeResource="GPIO";
        activeInstance="";
        ShowWorkspace();
        SetStatus("已新建工程");
    }

    private void ShowWorkspace()
    {
        hasProject = true;
        clockNotice="";showDisabledClockBranches=false;
        pageHost.Content = workspacePage;
        SelectWorkspace(0);
        Title = $"SECubemx — {project.Name}";
        RefreshAll();
        undoHistory.Clear();redoHistory.Clear();snapshot=SerializeProject();savedSnapshot=snapshot;UpdateHistoryButtons();
    }

    private Control BuildPinPage()
    {
        var grid = new Grid { ColumnDefinitions = new("224,5,320,5,*"), ColumnSpacing = 0, Margin = new Thickness(0,3,0,0) };
        var overview = new Grid{RowDefinitions=new("Auto,*,Auto"),RowSpacing=14};
        var details=new StackPanel{Spacing=7,Children={Sub("目标设备"),targetTitle,targetInfo,resourceSearch}};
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
        foreach(var (label,color) in new[]{("空闲","#B9C5D2"),("电源","#E9C574"),("GPIO","#55B8A2"),("IO MUX","#467CD8"),("Matrix","#A35DB9"),("专用","#9D80D9"),("驱动路由","#7798EC"),("保留","#B79A70")})
            legend.Children.Add(LegendSwatch(label,color));
        bottom.Children.Add(legend);
        var zoom=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4,Children={QuietButton("−",()=>{diagram.ZoomBy(1/1.2);return Task.CompletedTask;}),zoomLabel,QuietButton("+",()=>{diagram.ZoomBy(1.2);return Task.CompletedTask;}),QuietButton("适应",()=>{diagram.ResetView();return Task.CompletedTask;})}};
        Grid.SetColumn(zoom,1);bottom.Children.Add(zoom);Grid.SetRow(bottom,2);center.Children.Add(bottom);
        var centerCard=new Border{Background=Panel,BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(3),ClipToBounds=true,Child=center};
        Grid.SetColumn(centerCard,4);grid.Children.Add(centerCard);
        return grid;
    }

    private void ApplySelectedMemory(DevicePackage package)
    {
        if(package.IntegratedFlashMb>0)project.FlashSizeMb=package.IntegratedFlashMb;
        if(package.IntegratedPsramMb>0)project.EnablePsram=true;
        if(package.OctalMemoryRequired)project.OctalMemory=true;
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
        var chip = ChipCatalog.Get(project.Target);
        targetTitle.Text = chip.Name; targetInfo.Text = $"{chip.Description}\n{chip.CoreCount} 核心 · {project.CpuFrequencyMHz} MHz";
        SelectInitialPin();
        DrawPins(); EditPin(); DrawPeripherals(); DrawClocks(); DrawPartitions(); DrawSystem(); DrawTasks(); Validate();
        DrawPower();DrawComponents();DrawWireless();DrawSdkSettings();DrawHardwareDetails();DrawResources();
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
        packageSpec.Text=$"{geometry.WidthMm:0.##} × {geometry.HeightMm:0.##} mm · 间距 {geometry.PitchMm:0.##} mm · {(package.HasVerifiedPinout?"顶视图":"官方封装，功能待核实")}";
        pinUsage.Text=$"{project.Pins.Count} 已分配 / {package.Pins.Count(p=>p.IsExposedGpio)} 引出 GPIO";
        if(selectedPhysical?.Gpio!=selectedPin)selectedPhysical=package.Pins.FirstOrDefault(p=>p.Gpio==selectedPin);
        diagram.SetProject(project,selectedPhysical,search.Text??"");
        resourceList.Children.Clear();
        resourceList.Children.Add(Heading("外设资源"));
        resourceList.Children.Add(QuietButton("自动分配全部外设",()=>
        {
            if(!PinAllocator.TryReassign(project,out string reason)){SetStatus(reason);return Task.CompletedTask;}
            MarkChanged();DrawPins();EditPin();DrawPeripherals();Validate();SetStatus("自动分配完成，保留了锁定引脚。既有 GPIO 配置仍可编辑。");return Task.CompletedTask;
        }));
        var definitions=PeripheralCatalog.Instances(chip.Target).Keys.Where(k=>k!="DMA").Select(k=>PeripheralCatalog.Definitions[k]);
        var families=new[]{("系统",new[]{"GPIO","FreeRTOS"}),("无线",new[]{chip.Wifi?"Wi-Fi":"",chip.Bluetooth?"Bluetooth":""}.Where(p=>p.Length>0).ToArray())}
            .Concat(definitions.GroupBy(d=>d.Category).Select(g=>(g.Key,g.Select(d=>d.Kind).ToArray())));
        foreach(var family in families.GroupBy(f=>f.Item1).Select(g=>(g.Key,g.SelectMany(f=>f.Item2).ToArray())))
        {
            string[] filtered=family.Item2.Where(r=>r.Contains(resourceSearch.Text??"",StringComparison.OrdinalIgnoreCase)||
                (PeripheralCatalog.Definitions.TryGetValue(r,out var d)&&d.Mode.Contains(resourceSearch.Text??"",StringComparison.OrdinalIgnoreCase))).ToArray();
            if(filtered.Length==0)continue;
            resourceList.Children.Add(new TextBlock{Text=family.Item1,FontSize=11,Foreground=Muted,Margin=new Thickness(4,11,0,2)});
            foreach(var resource in filtered)
            {
                bool enabled=resource switch{"Wi-Fi"=>project.EnableWifi,"Bluetooth"=>project.EnableBluetooth,"FreeRTOS"=>project.Tasks.Count>0||project.RtosObjects.Count>0,_=>project.Pins.Any(p=>p.Function.StartsWith(resource))||project.Peripherals.Any(p=>p.Instance.StartsWith(resource))};
                bool available=!PeripheralCatalog.Definitions.ContainsKey(resource)||IdfVersionSupport.TryResolve(project,out var sdk,out _)&&PeripheralCatalog.CanGenerate(project.Target,resource,sdk);
                var row=new Grid{ColumnDefinitions=new("*,Auto")};
                row.Children.Add(new TextBlock{Text=resource,FontSize=13,VerticalAlignment=VerticalAlignment.Center,Foreground=enabled?Accent:available?Ink:Muted,FontWeight=enabled?FontWeight.SemiBold:FontWeight.Normal});
                var state=new TextBlock{Text=enabled?"●":available?"○":"—",Foreground=enabled?Brush.Parse("#268D78"):Muted,VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(state,1);row.Children.Add(state);
                var button=new Button{Content=row,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,Background=resource==activeResource?Brush.Parse("#DDEEF3"):enabled?Brush.Parse("#E9F5F0"):Brushes.Transparent,BorderThickness=new Thickness(0),Padding=new Thickness(7,3),MinHeight=25,CornerRadius=new CornerRadius(2)};
                button.Click+=(_,_)=>{if(activeResource!=resource){activeInstance="";activePeripheralSection=0;}activeResource=resource; if(resource is "Wi-Fi" or "Bluetooth"){managerTabs.SelectedIndex=4;SelectWorkspace(2);}else if(resource=="FreeRTOS")inspectorTabs.SelectedIndex=2;else if(resource=="GPIO")inspectorTabs.SelectedIndex=0;else{inspectorTabs.SelectedIndex=1;DrawPeripherals();}DrawPins();};
                if(!available)ToolTip.SetTip(button,"芯片具备该资源，当前配置或 SDK 的生成适配待完善");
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
        pinTable.Children.Add(TableRow(["焊盘","引脚名称","GPIO","分配信号","路由 / 类别","中心坐标 mm"],true));
        foreach(var pin in package.Pins)
        {
            var assignment=project.Pins.FirstOrDefault(p=>p.Pin==pin.Gpio);
            var land=package.GetPadGeometry(pin);
            var route=assignment is null?null:PinRouting.Describe(project,assignment.Pin,assignment.Function);
            var row=TableRow([pin.Number.ToString(),pin.Name,pin.Gpio?.ToString()??"—",assignment?.Function??"—",route?.Label??PhysicalCategory(pin),$"{land.Xmm:0.###}, {land.Ymm:0.###}"],false);
            if(route is not null)ToolTip.SetTip(row,route.Detail);
            row.Background=pin.Number%2==0?Subtle:Panel;
            row.PointerPressed+=(_,_)=>{SelectPhysicalPin(pin);SelectWorkspace(0);};
            pinTable.Children.Add(row);
        }
    }

    private static string PhysicalCategory(PhysicalPin pin)=>pin.Category switch
    {
        "Power"=>"电源 / 地","NC"=>"未连接","RF"=>"射频","Enable"=>"使能 / 复位","Dedicated"=>"专用信号","Unknown"=>"引脚功能待核实",_=>"GPIO"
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

    private async Task<string?> ExportPinout()
    {
        var file=await StorageProvider.SaveFilePickerAsync(new(){Title="导出物理引脚清单",SuggestedFileName=project.Name+"-pinout.csv",DefaultExtension="csv",FileTypeChoices=[new("CSV"){Patterns=["*.csv"]}]});
        if(file?.TryGetLocalPath() is not string path)return null;
        string Csv(string value)=>"\""+value.Replace("\"","\"\"")+"\"";
        var rows=new List<string>{"Pad,Name,GPIO,Function,Label,Category,Route,X_mm,Y_mm,LandWidth_mm,LandHeight_mm"};
        var package=PackageCatalog.ForProject(project);
        foreach(var pin in package.Pins)
        {
            var assignment=project.Pins.FirstOrDefault(p=>p.Pin==pin.Gpio);
            var land=package.GetPadGeometry(pin);
            rows.Add(FormattableString.Invariant($"{pin.Number},{Csv(pin.Name)},{pin.Gpio},{Csv(assignment?.Function??"")},{Csv(assignment?.Label??"")},{pin.Category},{Csv(assignment is null?"":PinRouting.Describe(project,assignment.Pin,assignment.Function).Label)},{land.Xmm},{land.Ymm},{land.WidthMm},{land.HeightMm}"));
        }
        File.WriteAllLines(path,rows,new System.Text.UTF8Encoding(true));SetStatus("引脚清单已导出");return path;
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
        string[] mux=HardwareDatabase.Get(project.Target).IoMux.Keys.Where(k=>k.StartsWith("FUNC_GPIO"+pin.Number+"_",StringComparison.Ordinal)||k.StartsWith("FUNC_"+selectedPhysical.Name+"_",StringComparison.Ordinal)).Select(k=>k[5..]).Distinct().ToArray();
        if(mux.Length>0)pinEditor.Children.Add(Sub("IO MUX · "+string.Join(" / ",mux)));
        if(pin.Note.Length>0)pinEditor.Children.Add(new Border{Background=Brush.Parse("#FFF4D9"),CornerRadius=new CornerRadius(6),Padding=new Thickness(10),Child=new TextBlock{Text=pin.Note,Foreground=Brush.Parse("#865C1E"),TextWrapping=TextWrapping.Wrap}});
        if (pin.Reserved || ConfigValidator.IsMemoryReserved(project,pin.Number)) { pinEditor.Children.Add(Sub("当前配置已将此引脚保留。")); return; }
        var existing = project.Pins.FirstOrDefault(p => p.Pin == pin.Number);
        var choice = new ComboBox { ItemsSource = new[] { "未分配" }.Concat(pin.Functions).ToArray(), SelectedItem = existing?.Function ?? "未分配", HorizontalAlignment = HorizontalAlignment.Stretch };
        var label = new TextBox { Text = existing?.Label ?? "", Watermark = "自定义信号名称" };
        var up = new CheckBox { Content = "内部上拉", IsChecked = existing?.PullUp ?? false, IsEnabled = pin.HasPull };
        var down = new CheckBox { Content = "内部下拉", IsChecked = existing?.PullDown ?? false, IsEnabled = pin.HasPull };
        var locked = new CheckBox { Content = "锁定引脚", IsChecked = existing?.Locked ?? false };
        var initial = new CheckBox{Content="初始高电平",IsChecked=existing?.InitialHigh??false,IsEnabled=pin.CanOutput};
        var drive = new ComboBox{ItemsSource=new[]{"默认","0","1","2","3"},SelectedIndex=(existing?.DriveStrength??-1)+1,IsEnabled=pin.CanOutput,HorizontalAlignment=HorizontalAlignment.Stretch};
        var interrupt = new ComboBox{ItemsSource=new[]{"Both","Rising","Falling","Low","High"},SelectedItem=existing?.InterruptMode??"Both",HorizontalAlignment=HorizontalAlignment.Stretch};
        var priority=new ComboBox{ItemsSource=new[]{"自动","Level 1","Level 2","Level 3"},SelectedIndex=Math.Clamp(project.GpioInterruptPriority,0,3),HorizontalAlignment=HorizontalAlignment.Stretch};
        var hold = new CheckBox{Content="保持引脚电平",IsChecked=existing?.Hold??false};
        pinEditor.Children.Add(Labeled("功能",choice)); pinEditor.Children.Add(Labeled("信号标签",label));
        var pullOptions=new WrapPanel{Children={up,down}};pinEditor.Children.Add(pullOptions);pinEditor.Children.Add(locked);
        var driveField=Labeled("驱动强度",drive);var interruptField=Labeled("中断触发方式",interrupt);
        var priorityField=Labeled("GPIO ISR 优先级（所有 GPIO 共用）",priority);
        pinEditor.Children.Add(initial);pinEditor.Children.Add(driveField);pinEditor.Children.Add(interruptField);pinEditor.Children.Add(priorityField);pinEditor.Children.Add(hold);
        void UpdatePinFields(){string selected=choice.SelectedItem?.ToString()??"";bool gpioOutput=selected is "GPIO_Output" or "GPIO_OpenDrain" or "GPIO_InputOutput" or "GPIO_RTC_Output" or "GPIO_RTC_OpenDrain" or "GPIO_RTC_InputOutput";initial.IsEnabled=initial.IsVisible=gpioOutput&&pin.CanOutput;drive.IsEnabled=driveField.IsVisible=gpioOutput&&pin.CanOutput;interrupt.IsEnabled=interruptField.IsVisible=priorityField.IsVisible=selected=="GPIO_Interrupt";hold.IsEnabled=hold.IsVisible=selected.StartsWith("GPIO_");pullOptions.IsVisible=pin.HasPull&&!DedicatedPinFunctions.IsDedicated(selected)&&!selected.StartsWith("ADC")&&!selected.StartsWith("DAC")&&!selected.StartsWith("Touch");}
        var routeInfo=Sub("");pinEditor.Children.Insert(4,routeInfo);
        void UpdateRoute(){string selected=choice.SelectedItem?.ToString()??"未分配";var route=selected=="未分配"?null:PinRouting.Describe(project,pin.Number,selected);routeInfo.Text=route is null?"":$"{route.Label} · {route.Detail}";routeInfo.IsVisible=route is not null;}
        choice.SelectionChanged+=(_,_)=>{UpdatePinFields();UpdateRoute();};UpdatePinFields();UpdateRoute();
        var apply=Button("应用引脚配置", () =>
        {
            if (existing?.Locked == true && locked.IsChecked == true && choice.SelectedItem?.ToString() != existing.Function) { SetStatus("请先取消当前引脚的锁定。"); return Task.CompletedTask; }
            project.Pins.RemoveAll(p => p.Pin == pin.Number);
            if (choice.SelectedItem?.ToString() is string function && function != "未分配")
                project.Pins.Add(new() { Pin = pin.Number, Function = function, Label = label.Text ?? "", PullUp = pullOptions.IsVisible&&up.IsChecked == true, PullDown = pullOptions.IsVisible&&down.IsChecked == true, Locked = locked.IsChecked == true, InitialHigh=initial.IsEnabled&&initial.IsChecked==true,DriveStrength=drive.IsEnabled?drive.SelectedIndex-1:-1,InterruptMode=interrupt.SelectedItem?.ToString()??"Both",Hold=hold.IsEnabled&&hold.IsChecked==true });
            if(priorityField.IsVisible)project.GpioInterruptPriority=priority.SelectedIndex;
            MarkChanged(); DrawPins(); EditPin(); DrawPeripherals(); Validate(); return Task.CompletedTask;
        });
        apply.Background=Accent;apply.Foreground=Brushes.White;apply.HorizontalAlignment=HorizontalAlignment.Stretch;
        apply.HorizontalContentAlignment=HorizontalAlignment.Center;pinEditor.Children.Add(apply);
    }

    private void DrawPeripherals()
    {
        peripherals.Children.Clear();
        var chip = ChipCatalog.Get(project.Target);
        string[] instances=PeripheralCatalog.Names(chip.Target,activeResource);
        peripherals.Children.Add(Heading("模式与参数"));
        if(instances.Length==0){peripherals.Children.Add(Sub("从左侧资源树选择一个外设。"));return;}
        if(!instances.Contains(activeInstance))activeInstance=instances[0];
        string instance=activeInstance;
        string kind=System.Text.RegularExpressions.Regex.Replace(instance,@"\d+$","");
        var schema=PeripheralCatalog.Definitions[kind];
        var picker=new ComboBox{ItemsSource=instances,SelectedItem=instance,HorizontalAlignment=HorizontalAlignment.Stretch};
        picker.SelectionChanged+=(_,_)=>{if(picker.SelectedItem is string name&&name!=activeInstance){activeInstance=name;DrawPeripherals();}};
        peripherals.Children.Add(Labeled("外设实例",picker));
        var item=ConfigValidator.EffectivePeripherals(project).FirstOrDefault(p=>p.Instance==instance);
        bool enabled=item is not null;
        bool supported=IdfVersionSupport.TryResolve(project,out var profile,out _)&&PeripheralCatalog.CanGenerate(project.Target,kind,profile);
        if(!supported&&!enabled)
        {
            peripherals.Children.Add(Heading(schema.Mode));
            peripherals.Children.Add(Sub("硬件数据库已识别该外设。所选 SDK 的配置及代码生成适配尚待完成。"));
            peripherals.Children.Add(Button("查阅官方资料",()=>{Ui.OpenUrl(chip.Documentation);return Task.CompletedTask;}));return;
        }
        var mode=new ComboBox{ItemsSource=new[]{"停用",schema.Mode},SelectedIndex=enabled?1:0,HorizontalAlignment=HorizontalAlignment.Stretch};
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
                string[] required=kind is "ADC" or "Touch"?chip.Pins.SelectMany(p=>p.Functions).Where(f=>f.StartsWith(instance+"_")&&ConfigValidator.SuggestPin(project,f).HasValue).Distinct().Take(1).ToArray():PeripheralCatalog.RequiredSignals(new(){Kind=kind,Instance=instance}).ToArray();
                if(kind is "ADC" or "Touch" && required.Length==0){SetStatus("没有空闲模拟输入通道。");mode.SelectedIndex=0;return;}
                if(!PinAllocator.TryAssign(project,required,out var reason)){SetStatus(reason);mode.SelectedIndex=0;return;}
                project.Peripherals.Add(new(){Kind=kind,Instance=instance});
            }
            MarkChanged();DrawPins();DrawPeripherals();Validate();
        });
        peripherals.Children.Add(Labeled("工作模式",mode));
        if(!enabled)return;
        var general=new StackPanel{Spacing=9};
        var dma=new StackPanel{Spacing=9};
        var interrupts=new StackPanel{Spacing=9};
        var signals=new StackPanel{Spacing=9};
        var usage=ResourceAllocation.Describe(project).FirstOrDefault(r=>r.Instance==instance);
        dma.Children.Add(ResourceSection("DMA 资源",usage?.Dma??"—",usage?.Detail??""));
        interrupts.Children.Add(ResourceSection("中断资源",usage?.Interrupt??"驱动管理",""));
        bool uartDmaAvailable=kind=="UART"&&PeripheralCatalog.SupportsUartDma(project);
        if(kind=="UART")dma.Children.Add(Sub(uartDmaAvailable?"UHCI 自动分配共享的 TX/RX DMA 通道，选择所需方向即可生成接口。串口 DMA 与蓝牙、RS485 半双工互斥。":"UART DMA 需要芯片支持 UHCI，并选择 ESP-IDF 5.5 或更高版本。"));
        string[] sources=ClockCatalog.Options(project,kind).ToArray();
        var sourcePicker=new ComboBox{ItemsSource=new[]{"SDK 自动选择"}.Concat(sources).ToArray(),SelectedItem=item!.ClockSource.Length>0?item.ClockSource:"SDK 自动选择",HorizontalAlignment=HorizontalAlignment.Stretch};
        if(sources.Length>0)general.Children.Add(Labeled("外设时钟源",sourcePicker));
        var editors=new List<(string Key,Func<string> Read)>();
        var uartDmaFields=new List<Control>();
        var uartBufferFields=new List<Control>();
        ComboBox? uartDmaMode=null,uartPriority=null;
        foreach(var parameter in schema.Parameters)
        {
            int value=ConfigValidator.Number(item!,parameter.Key,parameter.Default);
            var panel=parameter.Key=="InterruptPriority"?interrupts:IsDmaParameter(kind,parameter.Key)?dma:general;
            Control field;
            if(kind=="UART"&&parameter.Key=="DmaMode")
            {
                uartDmaMode=new ComboBox{ItemsSource=uartDmaAvailable?new[]{"关闭","发送 TX","接收 RX","发送与接收 TX/RX"}:new[]{"关闭"},SelectedIndex=uartDmaAvailable?Math.Clamp(value,0,3):0,IsEnabled=uartDmaAvailable,HorizontalAlignment=HorizontalAlignment.Stretch};
                editors.Add((parameter.Key,()=>uartDmaMode.SelectedIndex.ToString()));
                field=Labeled("DMA 传输方向",uartDmaMode);
            }
            else if(parameter.Key=="InterruptPriority")
            {
                var priority=new ComboBox{ItemsSource=new[]{"自动","Level 1","Level 2","Level 3"},SelectedIndex=Math.Clamp(value,0,3),HorizontalAlignment=HorizontalAlignment.Stretch};
                if(kind=="UART")uartPriority=priority;
                editors.Add((parameter.Key,()=>kind=="UART"&&uartDmaMode?.SelectedIndex>0?"0":priority.SelectedIndex.ToString()));
                field=Labeled("中断优先级",priority);
            }
            else if(kind=="UART"&&parameter.Key=="DmaRxEnd")
            {
                var ending=new ComboBox{ItemsSource=new[]{"空闲结束 Idle","Break 结束","固定长度"},SelectedIndex=Math.Clamp(value,0,2),HorizontalAlignment=HorizontalAlignment.Stretch};
                editors.Add((parameter.Key,()=>ending.SelectedIndex.ToString()));
                field=Labeled("接收结束条件",ending);
            }
            else if(kind=="UART"&&parameter.Key=="DmaBurstSize")
            {
                var burst=new ComboBox{ItemsSource=new[]{0,4,8,16,32},SelectedItem=value,HorizontalAlignment=HorizontalAlignment.Stretch};
                if(burst.SelectedIndex<0)burst.SelectedItem=32;
                editors.Add((parameter.Key,()=>burst.SelectedItem?.ToString()??"32"));
                field=Labeled("DMA 突发大小 (B，0 禁用)",burst);
            }
            else if(parameter.Minimum==0&&parameter.Maximum==1&&parameter.Key!="Role")
            {
                var toggle=new CheckBox{Content=parameter.Label,IsChecked=value==1};
                if(parameter.Key=="Dma"&&kind is "RMTTX" or "RMTRX"&&HardwareDatabase.Get(project.Target).Count("RMT_SUPPORT_DMA")==0)
                {
                    toggle.IsEnabled=value==1;
                    ToolTip.SetTip(toggle,"当前芯片不支持 RMT DMA。");
                }
                editors.Add((parameter.Key,()=>toggle.IsChecked==true?"1":"0"));field=toggle;
            }
            else if(parameter.Key=="Role")
            {
                var role=new ComboBox{ItemsSource=new[]{"主机 Master","从机 Slave"},SelectedIndex=Math.Clamp(value,0,1),HorizontalAlignment=HorizontalAlignment.Stretch};
                editors.Add((parameter.Key,()=>role.SelectedIndex.ToString()));field=Labeled("工作角色",role);
            }
            else
            {
                var box=new NumericUpDown{Value=value,Minimum=parameter.Minimum,Maximum=parameter.Maximum,Increment=1,FormatString="0",HorizontalAlignment=HorizontalAlignment.Stretch};
                editors.Add((parameter.Key,()=>box.Value?.ToString("0",System.Globalization.CultureInfo.InvariantCulture)??""));field=Labeled(parameter.Label,box);
            }
            panel.Children.Add(field);
            if(kind=="UART"&&parameter.Key.StartsWith("Dma")&&parameter.Key!="DmaMode")uartDmaFields.Add(field);
            if(kind=="UART"&&parameter.Key is "RxBuffer" or "TxBuffer")uartBufferFields.Add(field);
        }
        if(uartDmaMode is not null)
        {
            var irqNote=Sub("启用 UHCI 时 DMA 中断由驱动自动分配。");interrupts.Children.Add(irqNote);
            void UpdateUartMode()
            {
                bool useDma=uartDmaMode.SelectedIndex>0;
                foreach(var field in uartDmaFields)field.IsEnabled=useDma;
                foreach(var field in uartBufferFields)field.IsEnabled=!useDma;
                if(uartPriority is not null)uartPriority.IsEnabled=!useDma;
                irqNote.IsVisible=useDma;
            }
            uartDmaMode.SelectionChanged+=(_,_)=>UpdateUartMode();UpdateUartMode();
        }
        if(general.Children.Count==0)general.Children.Add(Sub("使用 SDK 默认参数。"));
        if(dma.Children.Count==1)dma.Children.Add(Sub("该外设的 DMA 资源由驱动管理，当前没有可单独设置的参数。"));
        if(interrupts.Children.Count==1)interrupts.Children.Add(Sub("当前外设的中断资源由驱动管理。"));
        if(kind is "I2C" or "SPI" && ConfigValidator.Number(item!, "Role",0)==0)DrawBusDevices(item!,general);
        var sections=new TabControl();
        sections.Items.Add(Tab("参数",general));sections.Items.Add(Tab("DMA",dma));sections.Items.Add(Tab("中断",interrupts));sections.Items.Add(Tab("引脚",signals));
        sections.SelectedIndex=Math.Clamp(activePeripheralSection,0,3);
        sections.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.Source,sections)&&sections.SelectedIndex>=0)activePeripheralSection=sections.SelectedIndex;};
        if(editors.Count>0||sources.Length>0)peripherals.Children.Add(Button("应用参数",()=>
        {
            var config=project.Peripherals.FirstOrDefault(p=>p.Instance==instance);
            if(config is null){config=new(){Kind=kind,Instance=instance};project.Peripherals.Add(config);}
            foreach(var editor in editors)config.Parameters[editor.Key]=editor.Read();
            if(sources.Length>0)config.ClockSource=sourcePicker.SelectedIndex>0?sourcePicker.SelectedItem?.ToString()??"":"";
            if(!PinAllocator.TryAssign(project,PeripheralCatalog.RequiredSignals(config),out var reason))SetStatus(reason);
            MarkChanged();DrawPins();EditPin();DrawPeripherals();DrawClocks();Validate();return Task.CompletedTask;
        }));
        peripherals.Children.Add(sections);
        var assignedSignals=chip.Pins.SelectMany(p=>p.Functions).Where(f=>f.StartsWith(instance+"_")).Distinct().Order().ToArray();
        if(assignedSignals.Length==0)signals.Children.Add(Sub("此外设无可重映射的 GPIO 信号。"));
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
            signals.Children.Add(Labeled(signal,combo));
        }
    }

    private void DrawClocks()
    {
        clocks.Children.Clear();
        var chip=ChipCatalog.Get(project.Target);
        var model=ClockTreeCatalog.Describe(project,showDisabledClockBranches);
        clocks.Children.Add(Heading("时钟树"));
        clocks.Children.Add(Sub("选择 CPU 频率、主晶振和 RTC 时钟源；时钟节点的频率与“× / ÷”关系会立即重新计算。外设分支的时钟源可分别选择。"));

        Control ValuePill(string text)=>new Border{Background=Ui.Subtle,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(7),Padding=new Thickness(10,5),Child=new TextBlock{Text=text,FontSize=12,Foreground=Ui.Ink,VerticalAlignment=VerticalAlignment.Center}};
        var inputs=new StackPanel{Orientation=Orientation.Horizontal,Spacing=18};
        var frequency=new ComboBox{ItemsSource=chip.CpuFrequenciesMHz,SelectedItem=project.CpuFrequencyMHz,Width=135};
        frequency.SelectionChanged+=(_,_)=>{if(frequency.SelectedItem is int mhz&&mhz!=project.CpuFrequencyMHz){project.CpuFrequencyMHz=mhz;clockNotice="";MarkChanged();RefreshAll();SetStatus("CPU 时钟已设为 "+mhz+" MHz");}};
        inputs.Children.Add(Labeled("CPU 频率 (MHz)",frequency));
        if(model.XtalChoices.Length>1)
        {
            var xtalPicker=new ComboBox{ItemsSource=model.XtalChoices.Select(XtalChoiceLabel).ToArray(),SelectedItem=XtalChoiceLabel(model.XtalChoice),Width=145};
            xtalPicker.SelectionChanged+=(_,_)=>{
                if(xtalPicker.SelectedIndex<0||xtalPicker.SelectedIndex>=model.XtalChoices.Length)return;
                string choice=model.XtalChoices[xtalPicker.SelectedIndex];if(choice==model.XtalChoice)return;
                if(!ClockTreeCatalog.TrySelectXtal(project,choice,out string error)){clockNotice=error;SetStatus(error);DrawClocks();return;}
                clockNotice="";MarkChanged();RefreshAll();SetStatus("主晶振已切换到 "+XtalChoiceLabel(choice));
            };
            inputs.Children.Add(Labeled("主晶振",xtalPicker));
        }
        else
        {
            string xtalRate=model.Sources.TryGetValue("XTAL",out var xtal)?xtal.Rate:ClockTreeCatalog.FormatFrequency(null);
            inputs.Children.Add(Labeled("主晶振",ValuePill(xtalRate)));
        }
        var rtcChoices=model.RtcChoices;
        var rtcPicker=new ComboBox{ItemsSource=rtcChoices.Select(RtcChoiceLabel).ToArray(),SelectedIndex=Math.Max(0,Array.IndexOf(rtcChoices,model.RtcChoice)),Width=245};
        rtcPicker.SelectionChanged+=(_,_)=>{
            if(rtcPicker.SelectedIndex<0||rtcPicker.SelectedIndex>=rtcChoices.Length)return;
            string choice=rtcChoices[rtcPicker.SelectedIndex];if(choice==model.RtcChoice)return;
            if(!ClockTreeCatalog.TrySelectRtc(project,choice,out string error)){clockNotice=error;SetStatus(error);DrawClocks();return;}
            clockNotice="";MarkChanged();RefreshAll();SetStatus("RTC 时钟源： "+RtcChoiceLabel(choice));
        };
        inputs.Children.Add(Labeled("RTC 时钟源",rtcPicker));
        clocks.Children.Add(inputs);
        if(clockNotice.Length>0)
            clocks.Children.Add(new Border{Background=Brush.Parse("#FFF1E4"),BorderBrush=Brush.Parse("#E8C59A"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(7),Padding=new Thickness(10,7),Child=new TextBlock{Text=clockNotice,Foreground=Brush.Parse("#825919"),TextWrapping=TextWrapping.Wrap}});

        var diagram=new ClockDiagram(model){Height=ClockDiagram.SuggestedHeight(model)};
        clocks.Children.Add(new Border{Background=Brush.Parse("#F7FAFC"),BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),Padding=new Thickness(4),Child=diagram});
        var legend=new WrapPanel{Margin=new Thickness(0,0,0,0)};
        legend.Children.Add(LegendSwatch("时钟源","#A8C7D4"));
        legend.Children.Add(LegendSwatch("PLL / 分频时钟","#C7B9DF"));
        legend.Children.Add(LegendSwatch("CPU / 总线 / RTC 输出","#77AFC4"));
        clocks.Children.Add(legend);
        clocks.Children.Add(Sub("频率按当前配置和 ESP-IDF 时钟树推导。带 ≈ 的是内部 RC 的近似值；“SDK 自动”选项的最终分频由驱动决定。"));

        clocks.Children.Add(Heading("外设时钟分支"));
        clocks.Children.Add(Sub("修改即写回当前工程；启用外设后才会出现在分支列表。"));
        Border Row(Control[] cells,bool header=false,bool disabled=false)
        {
            var grid=new Grid{ColumnDefinitions=new("105,215,165,135,*"),ColumnSpacing=10};
            for(int index=0;index<cells.Length;index++){Grid.SetColumn(cells[index],index);grid.Children.Add(cells[index]);}
            return new Border{Background=header?Brush.Parse("#E8EDF5"):disabled?Ui.Subtle:Ui.Panel,BorderBrush=Ui.Edge,BorderThickness=new Thickness(0,0,0,1),Padding=new Thickness(10,7),Child=grid};
        }
        TextBlock Cell(string text,bool header=false,bool dim=false)=>new(){Text=text,FontSize=header?11.5:12.5,FontWeight=header?FontWeight.SemiBold:FontWeight.Normal,Foreground=dim?Ui.Muted:header?Ui.Muted:Ui.Ink,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
        var enabledBranches=model.Branches.Where(b=>b.Enabled).ToArray();
        if(enabledBranches.Length==0)clocks.Children.Add(Sub("尚未启用外设。到“引脚与配置”启用 UART、I²C、SPI、GPTimer 等后，这里会显示其实际时钟来源、目标频率和分频关系。"));
        else
        {
            var branchTable=new StackPanel{Spacing=0};
            branchTable.Children.Add(Row([Cell("外设实例",true),Cell("时钟源",true),Cell("来源与频率",true),Cell("目标 / 输出",true),Cell("分频关系",true)],true));
            foreach(var branch in enabledBranches)
            {
                string instance=branch.Peripheral.Instance;
                var instanceCell=Cell(instance);instanceCell.FontWeight=FontWeight.SemiBold;ToolTip.SetTip(instanceCell,instance+" · "+branch.Peripheral.Kind);
                Control sourceCell;
                if(branch.Choices.Length==0)
                {
                    var text=branch.Peripheral.Kind=="SPI"&&ConfigValidator.Number(branch.Peripheral,"Role",0)==1?"外部 SCLK（从机）":branch.Selected;
                    sourceCell=Cell(text,false,true);
                }
                else
                {
                    var choices=new[]{ClockTreeCatalog.Automatic}.Concat(branch.Choices).ToArray();
                    var picker=new ComboBox{ItemsSource=choices,SelectedItem=branch.Selected,Width=205,FontSize=12};
                    ToolTip.SetTip(picker,"外设时钟源（"+branch.Peripheral.Kind+"）");
                    picker.SelectionChanged+=(_,_)=>{
                        if(picker.SelectedIndex<0||picker.SelectedIndex>=choices.Length)return;
                        string selected=choices[picker.SelectedIndex];if(selected==branch.Selected)return;
                        var config=project.Peripherals.FirstOrDefault(p=>p.Instance==instance);
                        if(config is null){config=new PeripheralConfig{Kind=branch.Peripheral.Kind,Instance=instance};project.Peripherals.Add(config);}
                        config.ClockSource=selected==ClockTreeCatalog.Automatic?"":selected;
                        clockNotice="";MarkChanged();DrawPeripherals();DrawClocks();Validate();
                    };
                    sourceCell=picker;
                }
                string sourceText=branch.SourceHz is double hz?branch.Source+" · "+ClockTreeCatalog.FormatFrequency(hz):branch.Source;
                branchTable.Children.Add(Row([instanceCell,sourceCell,Cell(sourceText),Cell(branch.Rate),Cell(branch.Divider)]));
            }
            clocks.Children.Add(branchTable);
        }
        var showDisabled=new CheckBox{Content="显示未启用的外设实例（只读预览）",IsChecked=showDisabledClockBranches,Margin=new Thickness(0,4,0,0)};
        showDisabled.IsCheckedChanged+=(_,_)=>{bool next=showDisabled.IsChecked==true;if(next==showDisabledClockBranches)return;showDisabledClockBranches=next;DrawClocks();};
        clocks.Children.Add(showDisabled);
        if(showDisabledClockBranches)
        {
            var disabledBranches=model.Branches.Where(b=>!b.Enabled).ToArray();
            if(disabledBranches.Length==0)clocks.Children.Add(Sub("所有外设实例都已启用。"));
            else
            {
                var disabledTable=new StackPanel{Spacing=0};
                disabledTable.Children.Add(Row([Cell("未启用实例",true),Cell("当前选择",true),Cell("默认来源",true),Cell("目标 / 输出",true),Cell("分频关系",true)],true));
                foreach(var branch in disabledBranches)
                {
                    string sourceText=branch.SourceHz is double hz?branch.Source+" · "+ClockTreeCatalog.FormatFrequency(hz):branch.Source;
                    disabledTable.Children.Add(Row([Cell(branch.Peripheral.Instance,false,true),Cell(branch.Choices.Length==0?(branch.Peripheral.Kind=="SPI"&&ConfigValidator.Number(branch.Peripheral,"Role",0)==1?"外部 SCLK":"—"):branch.Selected,false,true),Cell(sourceText,false,true),Cell(branch.Rate,false,true),Cell(branch.Divider,false,true)],false,true));
                }
                clocks.Children.Add(disabledTable);
            }
        }

        clocks.Children.Add(Heading("外设与 DMA / 中断资源"));
        var hardware=HardwareDatabase.Get(project.Target);
        foreach(var cap in hardware.Caps.Where(c=>c.Key.Contains("INTR_NUM")||c.Key.Contains("GDMA_PAIRS")||c.Key.Contains("GDMA_NUM_GROUPS")||c.Key=="SOC_RMT_CHANNELS_PER_GROUP"||c.Key=="SOC_LEDC_TIMER_NUM"||c.Key=="SOC_TIMER_GROUP_TOTAL_TIMERS").OrderBy(c=>c.Key))
            clocks.Children.Add(Sub($"{cap.Key}  =  {cap.Value}"));
    }

    private static string XtalChoiceLabel(string choice)=>choice switch
    {
        ClockTreeCatalog.Automatic=>"SDK 自动",
        _ when choice.StartsWith("CONFIG_XTAL_FREQ_",StringComparison.Ordinal)=>choice["CONFIG_XTAL_FREQ_".Length..]+" MHz",
        _=>choice
    };

    private static string RtcChoiceLabel(string choice)
    {
        if(choice==ClockTreeCatalog.Automatic)return "SDK 自动";
        string name=choice.StartsWith("CONFIG_RTC_CLK_SRC_",StringComparison.Ordinal)?choice["CONFIG_RTC_CLK_SRC_".Length..]:choice;
        return name switch
        {
            "INT_RC"=>"内部 RC 振荡器",
            "EXT_CRYS"=>"外部 32.768 kHz 晶振",
            "EXT_OSC"=>"外部时钟输入",
            "INT_RC32K"=>"内部 32 kHz RC",
            "INT_8MD256"=>"内部 8 MHz / 256",
            _=>name.Replace('_',' ')
        };
    }

    private void DrawPartitions()
    {
        partitions.Children.Clear(); partitions.Children.Add(Heading($"Flash 分区 · {project.FlashSizeMb} MB"));
        bool automaticZigbee=project.Partitions.Count==0&&ConfigValidator.EffectivePartitions(project).Count>0;
        partitions.Children.Add(Sub(automaticZigbee?"当前 Zigbee 工程自动使用含 zb_storage 和 zb_fct 的分区布局。":"空表使用 SDK 默认布局。自定义表会检查偏移、对齐和空间占用。"));
        if(automaticZigbee)partitions.Children.Add(Button("将 Zigbee 布局转为可编辑分区",()=>{project.Partitions=ConfigValidator.EffectivePartitions(project).ToList();MarkChanged();DrawPartitions();Validate();return Task.CompletedTask;}));
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        bar.Children.Add(Button("默认模板", () => { project.Partitions = [new() {Name="nvs",Subtype="nvs",Offset="0x9000",Size="24K"},new() {Name="phy_init",Subtype="phy",Size="4K"},new() {Name="factory",Type="app",Subtype="factory",Size="1M"}]; MarkChanged(); DrawPartitions(); Validate(); return Task.CompletedTask; }));
        bar.Children.Add(Button("OTA 双分区",()=>{long appSize=((project.FlashSizeMb*1048576L-0x20000)/2/0x10000)*0x10000;project.Partitions=[new(){Name="nvs",Subtype="nvs",Offset="0x9000",Size="24K"},new(){Name="otadata",Subtype="ota",Size="8K"},new(){Name="phy_init",Subtype="phy",Size="4K"},new(){Name="ota_0",Type="app",Subtype="ota_0",Offset="0x20000",Size=appSize.ToString()},new(){Name="ota_1",Type="app",Subtype="ota_1",Size=appSize.ToString()}];MarkChanged();DrawPartitions();Validate();return Task.CompletedTask;}));
        bar.Children.Add(Button("添加分区", () => { project.Partitions.Add(new() { Name=$"data{project.Partitions.Count}",Subtype="nvs",Size="24K" }); MarkChanged(); DrawPartitions(); Validate(); return Task.CompletedTask; }));
        bar.Children.Add(Button("使用 SDK 默认", () => { project.Partitions.Clear(); MarkChanged(); DrawPartitions(); Validate(); return Task.CompletedTask; }));
        partitions.Children.Add(bar);
        if(ConfigValidator.EffectivePartitions(project).Count>0)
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
        DrawRtosObjects();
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
        var package=PackageCatalog.ForProject(project);
        var memory = new CheckBox { Content = "ESP32-S3 Octal Flash / PSRAM 引脚保护", IsChecked = project.OctalMemory||package.OctalMemoryRequired, IsEnabled = chip.Target == "esp32s3"&&!package.OctalMemoryRequired };
        var psram=new CheckBox{Content="启用 PSRAM",IsChecked=project.EnablePsram,IsEnabled=package.IntegratedPsramMb>0||chip.Target is "esp32" or "esp32s2" or "esp32s3" or "esp32c5" or "esp32c61" or "esp32p4" or "esp32s31"};
        if(package.IntegratedFlashMb>0)flash.IsEnabled=false;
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
        system.Children.Add(psram);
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
            project.EnablePsram=psram.IsChecked==true;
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
        foreach (var diagnostic in messages.OrderByDescending(d=>d.Severity=="错误")) diagnostics.Children.Add(new Border{Background=Brush.Parse(diagnostic.Severity=="错误"?"#FDECEC":"#FFF5DF"),CornerRadius=new CornerRadius(7),Padding=new Thickness(10),Child=new TextBlock { Text=$"{diagnostic.Severity} · {diagnostic.Category}\n{diagnostic.Message}"+(diagnostic.Suggestion.Length>0?"\n"+diagnostic.Suggestion:""), Foreground=diagnostic.Severity=="错误"?Brush.Parse("#A32B3C"):Brush.Parse("#825919"),TextWrapping=TextWrapping.Wrap }});
        if(messages.Count==0)diagnostics.Children.Add(Sub("当前配置通过已实现的校验规则。"));
        counts.Text=$"{project.Pins.Count} 引脚  ·  {messages.Count(d=>d.Severity=="错误")} 错误  ·  {messages.Count(d=>d.Severity=="警告")} 警告";
        if(toolTabs.SelectedIndex==3)DrawResources();
    }

    public async Task<bool> SaveProjectAsync()
    {
        string? path=projectFile;
        if (path is null)
        {
            var file=await StorageProvider.SaveFilePickerAsync(new() { Title="保存工程配置", SuggestedFileName=project.Name+".espmx", DefaultExtension="espmx",FileTypeChoices=[new("SECubemx 工程"){Patterns=["*.espmx"]}] });
            path=file?.TryGetLocalPath();
            if(path is null)return false;
        }
        ProjectStore.Save(project,path);projectFile=path;dirty=false;savedSnapshot=SerializeProject();Title=$"SECubemx — {project.Name}";SetStatus("工程已保存");return true;
    }

    public void OpenProject(string path)
    {
        project=ProjectStore.Load(path);projectFile=path;generatedDirectory=Path.GetFileName(path)=="project.espmx"&&File.Exists(Path.Combine(Path.GetDirectoryName(path)!,"CMakeLists.txt"))?Path.GetDirectoryName(path):null;
        dirty=false;selectedPin=-1;selectedPhysical=null;ShowWorkspace();SetStatus("工程已打开");
    }

    private async Task<bool> Open()
    {
        if(dirty&&!await ConfirmAsync("打开工程","当前工程修改尚未保存，继续打开其他工程？"))return false;
        var files=await StorageProvider.OpenFilePickerAsync(new(){Title="打开工程配置",FileTypeFilter=[new("SECubemx 工程"){Patterns=["*.espmx"]}]});
        if(files.FirstOrDefault()?.TryGetLocalPath() is not string path)return false;
        OpenProject(path);return true;
    }

    /// <summary>Open the native STM32 workspace as a modal peer of the ESP32 main window.</summary>
    public async Task OpenStm32Async(string? path=null)
    {
        if(path is not null&&!File.Exists(path)){SetStatus("找不到 STM32 工程："+path);return;}
        try
        {
            var format=path is null||Stm32ProjectRouting.IsIoc(path)?(Stm32ProjectFormat?)null:Stm32ProjectRouting.Detect(path);
            if(path!=null&&format==Stm32ProjectFormat.Hal2)
            {
                await Stm32Hal2DeviceWindow.OpenSavedAsync(this,path);SetStatus("已返回 SECubemx 工作台");return;
            }
            var isLegacy=format==Stm32ProjectFormat.Legacy;
            var installation=isLegacy?null:Stm32OfficialDatabase.DiscoverInstallation();
            // A newly selected HAL2 catalog is independent of HAL1 XML or the legacy F407 fallback.
            // Existing projects still enter their original parser; do not open HAL2 as a HAL1 project.
            Stm32Hal2Catalog? hal2=null;
            if(path is null)try{hal2=await Task.Run(()=>Stm32Hal2Catalog.Discover());}catch(Exception ex){SetStatus("内置芯片资料读取失败："+ex.Message);}
            Stm32OfficialDatabase? db=null;
            string? legacyError=null;
            if(installation is not null)
            {
                SetStatus("正在加载 STM32 官方器件目录…");
                try{db=await Task.Run(()=>Stm32OfficialDatabase.Open(installation));}
                catch(Exception ex) when(path is null&&hal2!=null){legacyError="本机部分芯片目录不可用："+ex.Message;}
            }
            if(db is not null)
            {
                SetStatus($"已加载 {db.Entries.Count} 个 STM32 型号记录");
                await new Stm32OfficialWindow(db,path,hal2).ShowDialog(this);
            }
            else if(hal2 is not null&&path is null)
            {
                var chooser=new Window{Title="SECubemx · STM32 器件选择",Icon=Ui.AppIcon,Width=1400,Height=880,MinWidth=1100,MinHeight=680,
                    Background=Ui.Page,Foreground=Ui.Ink,FontFamily=new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI")};
                var layout=new DockPanel();
                if(legacyError!=null){var note=Stm32CatalogPicker.Message(legacyError);DockPanel.SetDock(note,Dock.Top);layout.Children.Add(note);}
                var fallback=new Button{Content="打开 F407 快速配置（无本机官方目录）",Margin=new Avalonia.Thickness(12,2,12,8)};
                fallback.Click+=async(_,_)=>await new Stm32Window(null).ShowDialog(chooser);DockPanel.SetDock(fallback,Dock.Bottom);layout.Children.Add(fallback);
                layout.Children.Add(new Stm32CatalogPicker(null,hal2,_=>Task.CompletedTask,
                    async (source,entry)=>await new Stm32Hal2DeviceWindow(source,entry).ShowDialog(chooser)));
                chooser.Content=layout;await chooser.ShowDialog(this);
            }
            else
            {
                if(path!=null&&!isLegacy)throw new InvalidDataException("当前缺少此芯片所需的器件资料，原工程未修改。");
                await new Stm32Window(path).ShowDialog(this);
                if(!isLegacy)SetStatus("未找到本机 STM32CubeMX 数据库，已打开 F407 快速配置。");
            }
            SetStatus("已返回 ESP32 工作台");
        }
        catch(Exception ex){SetStatus("打开 STM32 工程失败："+ex.Message);}
    }

    private async Task OpenStm32FromPickerAsync()
    {
        var files=await StorageProvider.OpenFilePickerAsync(new(){Title="打开 STM32 工程",FileTypeFilter=[new("STM32 工程"){Patterns=["*.stmx","*.ioc","*.stm2mx"]}]});
        if(files.FirstOrDefault()?.TryGetLocalPath() is string path)await OpenStm32Async(path);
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
        if(errors.Length!=0){SetStatus("请先解决配置检查中的错误。");toolTabs.SelectedIndex=1;SelectWorkspace(3);return;}
        if(generatedDirectory is null)
        {
            var dirs=await StorageProvider.OpenFolderPickerAsync(new(){Title="选择生成工程的目录"});
            if(dirs.FirstOrDefault()?.TryGetLocalPath() is not string path)return;
            generatedDirectory=path;
        }
        ProjectGenerator.Generate(project,generatedDirectory);projectFile=Path.Combine(generatedDirectory,"project.espmx");dirty=false;
        savedSnapshot=SerializeProject();Title=$"SECubemx — {project.Name}";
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
    private string SerializeProject()=>System.Text.Json.JsonSerializer.Serialize(project);
    private void UpdateHistoryButtons(){if(undoButton is not null)undoButton.IsEnabled=undoHistory.Count>0;if(redoButton is not null)redoButton.IsEnabled=redoHistory.Count>0;}
    private void RestoreHistory(Stack<string> source,Stack<string> destination)
    {
        if(source.Count==0)return;string previousTarget=project.Target;destination.Push(SerializeProject());snapshot=source.Pop();project=System.Text.Json.JsonSerializer.Deserialize<ProjectConfig>(snapshot)!;
        if(previousTarget!=project.Target)generatedDirectory=null;
        selectedPin=-1;selectedPhysical=null;activeResource="GPIO";dirty=snapshot!=savedSnapshot;Title=$"SECubemx — {project.Name}{(dirty?" *":"")}";RefreshAll();UpdateHistoryButtons();
    }
    private void MarkChanged()
    {
        string next=SerializeProject();if(snapshot.Length>0&&next!=snapshot){undoHistory.Push(snapshot);redoHistory.Clear();}snapshot=next;dirty=snapshot!=savedSnapshot;
        Title=$"SECubemx — {project.Name}{(dirty?" *":"")}";UpdateHistoryButtons();
    }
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
            try
            {
                foreach(var pair in ProjectGenerator.Render(project))
                {
                    string? existing=generatedDirectory is not null&&ProjectGenerator.IsEditableFile(pair.Key)?System.IO.Path.Combine(generatedDirectory,pair.Key):null;
                    previewContents[pair.Key]=existing is not null&&File.Exists(existing)?File.ReadAllText(existing):pair.Value;
                }
            }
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
    // UI Moments, Leaf Tabs (MIT): https://github.com/guanmo-ai/ui-moments
    private static TabItem Tab(string header,Control content)
    {
        var text=new TextBlock{Text=header,Foreground=Muted,FontSize=13,FontWeight=FontWeight.Medium};
        var surface=new Border{Padding=new Thickness(11,6),CornerRadius=new CornerRadius(5),Child=text};
        var tab=new TabItem{Header=surface,Content=content,Padding=new Thickness(3,3),FontSize=13};
        void ShowSelection(){surface.Background=tab.IsSelected?Panel:Brushes.Transparent;text.Foreground=tab.IsSelected?Accent:Muted;text.FontWeight=tab.IsSelected?FontWeight.SemiBold:FontWeight.Medium;}
        tab.PropertyChanged+=(_,e)=>{if(e.Property==TabItem.IsSelectedProperty)ShowSelection();};ShowSelection();return tab;
    }
}
