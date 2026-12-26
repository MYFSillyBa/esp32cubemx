using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

/// <summary>Native STM32 configuration workspace. It is a peer of the ESP32 workspace with its own model, pins, clocks and generator.</summary>
internal sealed class Stm32Window : Window
{
    private Stm32ProjectConfig project;
    private string? projectFile;
    private string selectedPin="PA9",pinNotice="",clockNotice="",peripheralNotice="",projectNotice="";
    private bool dirty,closingApproved;
    private readonly TabControl tabs=new();
    private readonly TabItem pinTab=new(){Header="引脚配置"},peripheralTab=new(){Header="外设配置"},clockTab=new(){Header="时钟配置"},projectTab=new(){Header="工程管理"};
    private readonly TextBlock status=new(){Foreground=Ui.Muted,FontSize=12,VerticalAlignment=VerticalAlignment.Center};
    private readonly TextBlock counts=new(){Foreground=Ui.Muted,FontSize=12,VerticalAlignment=VerticalAlignment.Center};

    public Stm32Window(string? path=null)
    {
        if(path is null)project=Stm32ProjectRules.NewProject();
        else { project=Stm32ProjectStore.Load(path);projectFile=path; }
        selectedPin=project.Pins.FirstOrDefault()?.Pin??"PA9";
        Title="SECubemx — STM32 配置";Icon=Ui.AppIcon;Width=1500;Height=900;MinWidth=1100;MinHeight=700;
        Background=Ui.Page;Foreground=Ui.Ink;FontFamily=new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        tabs.Items.Add(pinTab);tabs.Items.Add(peripheralTab);tabs.Items.Add(clockTab);tabs.Items.Add(projectTab);
        tabs.Margin=new Thickness(8,6,8,0);
        Content=BuildLayout();
        RefreshAll();
        Closing+=async (_,e)=>
        {
            if(!dirty||closingApproved)return;
            e.Cancel=true;
            var choice=await AskCloseChoiceAsync();
            if(choice=="save"){if(await SaveProjectAsync()){closingApproved=true;Close();}}
            else if(choice=="discard"){closingApproved=true;Close();}
        };
    }

    private Control BuildLayout()
    {
        var root=new Grid{RowDefinitions=new("Auto,Auto,*,28")};
        var brand=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=14,Margin=new Thickness(16,10)};
        var logo=new Border{Width=36,Height=36,CornerRadius=new CornerRadius(9),Background=Brushes.Transparent,Child=new Image{Source=Ui.AppBitmap,Stretch=Stretch.Uniform},ClipToBounds=true};
        var mark=new StackPanel{Orientation=Orientation.Horizontal,Spacing=10,VerticalAlignment=VerticalAlignment.Center};
        mark.Children.Add(logo);mark.Children.Add(new StackPanel{Spacing=1,VerticalAlignment=VerticalAlignment.Center,Children={
            new TextBlock{Text="SECubemx · STM32 工作台",FontSize=16,FontWeight=FontWeight.SemiBold,Foreground=Ui.Ink},
            new TextBlock{Text="STM32F407VG · 引脚复用 / 时钟 / CMake / Keil",FontSize=11.5,Foreground=Ui.Muted}}});
        brand.Children.Add(mark);
        var navigation=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,VerticalAlignment=VerticalAlignment.Center};
        var back=new Button{Content="返回",Padding=new Thickness(12,6),CornerRadius=new CornerRadius(7),Background=Brush.Parse("#EEF5F7"),BorderThickness=new Thickness(0),Foreground=Ui.Ink};
        back.Click+=async(_,_)=>await Guard(async()=>Close());navigation.Children.Add(back);
        Grid.SetColumn(navigation,1);brand.Children.Add(navigation);
        root.Children.Add(new Border{Background=Brush.Parse("#F7FBFC"),BorderBrush=Ui.Edge,BorderThickness=new Thickness(0,0,0,1),Child=brand});

        var toolbar=new Grid{ColumnDefinitions=new("*,Auto"),Margin=new Thickness(10,7)};
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};
        void Add(Control control){control.Margin=new Thickness(0,0,6,0);actions.Children.Add(control);}
        Add(ToolbarButton("新建",NewProjectAsync));Add(ToolbarButton("打开",OpenProjectAsync));Add(ToolbarButton("保存",SaveProjectAsync));Add(ToolbarButton("另存为…",async()=>{await SaveProjectAsAsync(true);}));Add(ToolbarButton("生成代码",GenerateAsync));
        toolbar.Children.Add(actions);
        var typeLabel=new Border{Background=Brush.Parse("#EAF6FA"),BorderBrush=Ui.Accent,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(7),Padding=new Thickness(10,4),Child=new TextBlock{Text="STM32F407VG · LQFP100",Foreground=Ui.Accent,FontSize=12,FontWeight=FontWeight.SemiBold}};
        Grid.SetColumn(typeLabel,1);toolbar.Children.Add(typeLabel);
        root.Children.Add(new Border{Background=Ui.Panel,BorderBrush=Ui.Edge,BorderThickness=new Thickness(0,0,0,1),Child=toolbar});Grid.SetRow((Control)root.Children[^1],1);

        Grid.SetRow(tabs,2);root.Children.Add(tabs);
        var footer=new Grid{ColumnDefinitions=new("*,Auto")};footer.Children.Add(status);Grid.SetColumn(counts,1);footer.Children.Add(counts);
        var footerBorder=new Border{Background=Brush.Parse("#F1F6F8"),BorderBrush=Ui.Edge,BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(10,4),Child=footer};Grid.SetRow(footerBorder,3);root.Children.Add(footerBorder);
        return root;
    }

    private Button ToolbarButton(string label,Func<Task> action)
    {
        var button=new Button{Content=label,Padding=new Thickness(12,6),CornerRadius=new CornerRadius(7),Background=Ui.Subtle,BorderThickness=new Thickness(0),Foreground=Ui.Ink,FontSize=13};
        button.Click+=async(_,_)=>await Guard(action);return button;
    }
    private Button ActionButton(string label,Func<Task> action,int padX=12,int padY=7)
    {
        var button=new Button{Content=label,Padding=new Thickness(padX,padY),CornerRadius=new CornerRadius(7),Background=Ui.Panel,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),Foreground=Ui.Ink,FontSize=13};
        button.Click+=async(_,_)=>await Guard(action);return button;
    }
    private async Task Guard(Func<Task> action){try{await action();}catch(Exception ex){SetStatus(ex.Message);await MessageAsync("STM32 配置",ex.Message);}}
    private void SetStatus(string text)=>Dispatcher.UIThread.Post(()=>status.Text=text);
    private void MarkChanged(){dirty=true;Title=$"SECubemx — {project.Name} *";}
    private void RefreshTitle()=>Title=$"SECubemx — {project.Name}{(dirty?" *":"")}";

    private void RefreshAll()
    {
        var mcu=Stm32Catalog.Get(project.Target);
        pinTab.Content=BuildPinPage(mcu);peripheralTab.Content=BuildPeripheralPage(mcu);clockTab.Content=BuildClockPage(mcu);projectTab.Content=BuildProjectPage(mcu);
        var d=Stm32ProjectRules.Validate(project);
        counts.Text=$"{project.Pins.Count} 引脚 · {d.Count(x=>x.Severity=="错误")} 错误 · {d.Count(x=>x.Severity=="警告")} 警告";
        RefreshTitle();
    }
    private static TextBlock Heading(string text)=>new(){Text=text,FontSize=16,FontWeight=FontWeight.SemiBold,Foreground=Ui.Ink};
    private static TextBlock Sub(string text)=>new(){Text=text,FontSize=12,Foreground=Ui.Muted,TextWrapping=TextWrapping.Wrap};
    private static Control PageScroll(Control content)=>new ScrollViewer{Content=new Border{Background=Ui.Panel,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),Padding=new Thickness(14),Margin=new Thickness(6),Child=content},HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
    private static Border Notice(string text)=>new(){Background=Brush.Parse("#FFF1E4"),BorderBrush=Brush.Parse("#E8C59A"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(7),Padding=new Thickness(10,7),Child=new TextBlock{Text=text,Foreground=Brush.Parse("#825919"),TextWrapping=TextWrapping.Wrap,FontSize=12}};
    private Control DiagnosticBanner()
    {
        var list=Stm32ProjectRules.Validate(project);
        if(list.Count==0)return new Border{Background=Brush.Parse("#EEF8F3"),BorderBrush=Brush.Parse("#B9DBC9"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(7),Padding=new Thickness(10,6),Child=Sub("当前配置通过校验。")};
        return Notice(string.Join("\n",list.Take(5).Select(d=>$"{d.Severity} · {d.Message}"))+(list.Count>5?$"\n…另有 {list.Count-5} 条":"")); 
    }

    private Control BuildPinPage(Stm32Mcu mcu)
    {
        var page=new Grid{RowDefinitions=new("Auto,Auto,*"),RowSpacing=8,Margin=new Thickness(6)};
        page.Children.Add(DiagnosticBanner());
        page.Children.Add(Sub("选择左侧引脚后，在右侧从该引脚真实支持的复用功能中选择。功能名可为 USART1_TX、I2C1_SCL、SPI1_SCK、TIM1_CH1、ADC1_IN0 等；GPIO_Input/Output/OpenDrain/Interrupt 为通用模式。"));
        Grid.SetRow(page.Children[^1],1);
        var body=new Grid{ColumnDefinitions=new("*,12,360")};Grid.SetRow(body,2);page.Children.Add(body);
        var table=new StackPanel{Spacing=0};
        var head=new Grid{ColumnDefinitions=new("42,92,1.3*,1.4*"),ColumnSpacing=8,Margin=new Thickness(4,5)};
        foreach(var (text,col) in new[]{("焊盘",0),("引脚",1),("分配功能",2),("标签",3)}){var t=new TextBlock{Text=text,FontSize=11.5,Foreground=Ui.Muted,FontWeight=FontWeight.SemiBold};Grid.SetColumn(t,col);head.Children.Add(t);}
        table.Children.Add(head);
        foreach(var pin in mcu.Pins)
        {
            var assignment=project.Pins.FirstOrDefault(p=>p.Pin==pin.Name);bool selected=pin.Name==selectedPin;
            var row=new Button{Padding=new Thickness(4,5),HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,Background=selected?Brush.Parse("#E2F1F7"):Ui.Panel,BorderBrush=Ui.Edge,BorderThickness=new Thickness(0,0,0,1),CornerRadius=new CornerRadius(0),MinHeight=29};
            var grid=new Grid{ColumnDefinitions=new("42,92,1.3*,1.4*"),ColumnSpacing=8};
            void AddText(string? value,int col,bool bold=false,IBrush? brush=null){var t=new TextBlock{Text=value??"",FontSize=12,Foreground=brush??(pin.IsIo?Ui.Ink:Ui.Muted),FontWeight=bold?FontWeight.SemiBold:FontWeight.Normal,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};Grid.SetColumn(t,col);grid.Children.Add(t);}
            AddText(pin.Number.ToString(),0);AddText(pin.Name,1,pin.IsIo);AddText(assignment?.Function??(pin.IsIo?"未配置":pin.Type),2);AddText(assignment?.Label??"",3,false,Ui.Muted);
            row.Content=grid;string pinName=pin.Name;row.Click+=(_,_)=>{selectedPin=pinName;pinNotice="";RefreshAll();};table.Children.Add(row);
        }
        body.Children.Add(new ScrollViewer{Content=new Border{Background=Ui.Panel,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),Padding=new Thickness(6),Child=table},HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled});
        Grid.SetColumn(body.Children[^1],0);
        var editor=new ScrollViewer{Content=BuildPinEditor(mcu),HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
        Grid.SetColumn(editor,2);body.Children.Add(editor);
        return page;
    }

    private Control BuildPinEditor(Stm32Mcu mcu)
    {
        var pin=mcu.FindPin(selectedPin)??mcu.FindPin("PA9")!;selectedPin=pin.Name;
        var panel=new StackPanel{Spacing=9};
        panel.Children.Add(Heading($"{pin.Name} · 焊盘 {pin.Number}"));
        if(!pin.IsIo)
        {
            panel.Children.Add(Notice($"{pin.Name} 是{TypeLabel(pin.Type)}引脚，不是可配置 I/O。请在左侧选择 I/O 引脚。"));
            return new Border{Background=Ui.Panel,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),Padding=new Thickness(14),Child=panel};
        }
        var existing=project.Pins.FirstOrDefault(p=>p.Pin==pin.Name);
        var funcs=Stm32Catalog.Functions(mcu,pin).Select(f=>f.Name).Prepend("未配置").ToArray();
        var function=new ComboBox{ItemsSource=funcs,SelectedItem=existing?.Function??"未配置",HorizontalAlignment=HorizontalAlignment.Stretch};
        var label=new TextBox{Text=existing?.Label??"",Watermark="用户标签",HorizontalAlignment=HorizontalAlignment.Stretch};
        var pullUp=new CheckBox{Content="内部上拉",IsChecked=existing?.PullUp??false};var pullDown=new CheckBox{Content="内部下拉",IsChecked=existing?.PullDown??false};
        var initialHigh=new CheckBox{Content="上电初始高电平（输出）",IsChecked=existing?.InitialHigh??false};
        var interrupt=new ComboBox{ItemsSource=new[]{"Both","Rising","Falling"},SelectedItem=existing?.InterruptMode??"Both",HorizontalAlignment=HorizontalAlignment.Stretch};
        panel.Children.Add(Field("复用功能 / GPIO 模式",function));
        panel.Children.Add(Field("标签",label));
        var checks=new WrapPanel();checks.Children.Add(pullUp);checks.Children.Add(pullDown);panel.Children.Add(checks);
        panel.Children.Add(initialHigh);
        panel.Children.Add(Field("GPIO_Interrupt 触发方式",interrupt));
        if(pinNotice.Length>0)panel.Children.Add(Notice(pinNotice));
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        actions.Children.Add(ActionButton("应用该引脚",()=>{
            string choice=function.SelectedItem as string??"未配置";
            if(choice=="未配置")project.Pins.RemoveAll(p=>p.Pin==pin.Name);
            else
            {
                var item=project.Pins.FirstOrDefault(p=>p.Pin==pin.Name);
                if(item is null){item=new Stm32PinAssignment{Pin=pin.Name};project.Pins.Add(item);}
                item.Function=choice;item.Label=(label.Text??"").Trim();item.PullUp=pullUp.IsChecked==true;item.PullDown=pullDown.IsChecked==true;item.InitialHigh=initialHigh.IsChecked==true;item.InterruptMode=interrupt.SelectedItem as string??"Both";
            }
            Stm32ProjectRules.SynchronizePeripherals(project);
            var errors=Stm32ProjectRules.Validate(project).Where(d=>d.Severity=="错误").ToArray();
            pinNotice=errors.Length==0?"":errors[0].Message;MarkChanged();RefreshAll();SetStatus(errors.Length==0?"已应用 "+pin.Name+" 的配置":"已应用，但仍有校验问题："+errors[0].Message);return Task.CompletedTask;
        }));
        actions.Children.Add(ActionButton("清除该引脚",()=>{project.Pins.RemoveAll(p=>p.Pin==pin.Name);Stm32ProjectRules.SynchronizePeripherals(project);pinNotice="";MarkChanged();RefreshAll();return Task.CompletedTask;}));
        panel.Children.Add(actions);
        panel.Children.Add(Sub("可用功能来自 STM32CubeMX 官方数据库的 Alternate Function 映射。选用外设信号后，会自动建立对应外设参数页。"));
        return new Border{Background=Ui.Panel,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),Padding=new Thickness(14),Child=panel};
    }
    private static Control Field(string label,Control editor)=>new StackPanel{Spacing=4,Children={Sub(label),editor}};
    private static string TypeLabel(string type)=>type switch{"Power"=>"电源","Reset"=>"复位","Boot"=>"启动","I/O"=>"I/O",_=>type};

    private Control BuildPeripheralPage(Stm32Mcu mcu)
    {
        var panel=new StackPanel{Spacing=12};
        panel.Children.Add(Heading("外设参数"));
        panel.Children.Add(DiagnosticBanner());
        panel.Children.Add(Sub("在“引脚配置”中把引脚设为外设复用功能（例如 PA9=USART1_TX、PA10=USART1_RX）后，对应实例会出现在这里。参数会写入生成的 HAL 初始化代码。"));
        var uses=Stm32ProjectRules.EffectivePeripherals(project).OrderBy(u=>KindOrder(u.Kind)).ThenBy(u=>u.Instance,StringComparer.Ordinal).ToArray();
        if(peripheralNotice.Length>0)panel.Children.Add(Notice(peripheralNotice));
        if(uses.Length==0)panel.Children.Add(Sub("当前还没有启用外设。也可以使用下面的“一键添加常用外设”快速创建可运行示例。"));
        foreach(var use in uses)panel.Children.Add(BuildPeripheralCard(use));
        panel.Children.Add(Heading("一键添加常用外设"));
        panel.Children.Add(Sub("仅在相关引脚空闲且功能不冲突时生效。STM32F407G-Discovery 风格的常用引脚：USART1(PA9/PA10)、I2C1(PB6/PB7)、SPI1(PA5/PA6/PA7)、TIM1_CH1(PA8)、ADC1_IN0(PA0)。"));
        var quick=new WrapPanel();
        AddQuick(quick,"USART1 · PA9/PA10",[("PA9","USART1_TX"),("PA10","USART1_RX")]);
        AddQuick(quick,"I2C1 · PB6/PB7",[("PB6","I2C1_SCL"),("PB7","I2C1_SDA")]);
        AddQuick(quick,"SPI1 · PA5/PA6/PA7",[("PA5","SPI1_SCK"),("PA6","SPI1_MISO"),("PA7","SPI1_MOSI")]);
        AddQuick(quick,"TIM1 PWM · PA8",[("PA8","TIM1_CH1")]);
        AddQuick(quick,"ADC1 · PA0",[("PA0-WKUP","ADC1_IN0")]);
        panel.Children.Add(quick);
        return PageScroll(panel);
    }
    private static int KindOrder(string kind)=>kind switch{"UART"=>1,"I2C"=>2,"SPI"=>3,"TIM"=>4,"ADC"=>5,_=>9};

    private void AddQuick(Panel parent,string title,(string Pin,string Function)[] signals)
    {
        var button=ActionButton(title,()=>{
            foreach(var (pinName,function) in signals)
            {
                var existing=project.Pins.FirstOrDefault(p=>p.Function==function);
                if(existing is not null)continue;
                var pin=Stm32Catalog.Get(project.Target).FindPin(pinName);
                if(pin is null||!Stm32Catalog.IsAllowed(Stm32Catalog.Get(project.Target),pin,function)){peripheralNotice=$"无法分配 {pinName} → {function}。";return Task.CompletedTask;}
                var used=project.Pins.FirstOrDefault(p=>p.Pin==pin.Name);
                if(used is not null){peripheralNotice=$"{pin.Name} 已用于 {used.Function}，不能同时分配给 {function}。";return Task.CompletedTask;}
                project.Pins.Add(new Stm32PinAssignment{Pin=pin.Name,Function=function});
            }
            Stm32ProjectRules.SynchronizePeripherals(project);peripheralNotice="";MarkChanged();RefreshAll();SetStatus("已添加 "+title);return Task.CompletedTask;
        },10,6);button.Margin=new Thickness(0,0,8,8);parent.Children.Add(button);
    }

    private Control BuildPeripheralCard(Stm32PeripheralUse use)
    {
        var card=new StackPanel{Spacing=7};
        var head=new StackPanel{Orientation=Orientation.Horizontal,Spacing=10};
        head.Children.Add(new TextBlock{Text=use.Instance,FontSize=15,FontWeight=FontWeight.SemiBold,Foreground=Ui.Ink});
        head.Children.Add(new Border{Background=Ui.Subtle,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(5),Padding=new Thickness(6,1),Child=new TextBlock{Text=use.Kind,FontSize=11,Foreground=Ui.Muted}});
        card.Children.Add(head);
        card.Children.Add(Sub("引脚："+string.Join(" · ",use.Pins.Select(p=>p.Pin+" → "+p.Function))));
        var settings=use.Settings;
        StackPanel Param(string label,string key,int fallback) {var box=new TextBox{Text=settings.Parameters.GetValueOrDefault(key)??fallback.ToString(),Width=150,HorizontalAlignment=HorizontalAlignment.Left};var panel=new StackPanel{Spacing=3};panel.Children.Add(Sub(label));panel.Children.Add(box);return panel;}
        void Apply(params (string Key,TextBox Box)[] fields){foreach(var f in fields){if(!int.TryParse(f.Box.Text,out int value)){peripheralNotice=f.Key+" 必须是整数。";RefreshAll();return;}settings.Parameters[f.Key]=value.ToString();}peripheralNotice="";MarkChanged();RefreshAll();SetStatus(use.Instance+" 参数已更新");}
        void Remove(){project.Pins.RemoveAll(p=>Stm32ProjectRules.Split(p.Function).Instance==use.Instance);Stm32ProjectRules.SynchronizePeripherals(project);peripheralNotice="";MarkChanged();RefreshAll();}
        if(use.Kind=="UART")
        {
            var baud=Param("波特率 (bps)","BaudRate",115200);var word=Param("数据位 (8/9)","WordLength",8);var stop=Param("停止位 (1/2)","StopBits",1);var parity=Param("校验 (0 无 / 1 偶 / 2 奇)","Parity",0);
            var row=new WrapPanel();foreach(var f in new[]{baud,word,stop,parity})row.Children.Add(f);card.Children.Add(row);
            var button=ActionButton("应用参数",()=>{Apply(("BaudRate",(TextBox)baud.Children[1]),("WordLength",(TextBox)word.Children[1]),("StopBits",(TextBox)stop.Children[1]),("Parity",(TextBox)parity.Children[1]));return Task.CompletedTask;});card.Children.Add(button);
        }
        else if(use.Kind is "I2C" or "SPI")
        {
            string key=use.Kind=="I2C"?"ClockHz":"ClockHz";var clock=Param(use.Kind=="I2C"?"I²C 时钟 (Hz)":"SPI 时钟 (Hz)",key,use.Kind=="I2C"?100000:1000000);
            if(use.Kind=="SPI"){var mode=Param("SPI 模式 (0–3)","Mode",0);var row=new WrapPanel();row.Children.Add(clock);row.Children.Add(mode);card.Children.Add(row);var button=ActionButton("应用参数",()=>{Apply(("ClockHz",(TextBox)clock.Children[1]),("Mode",(TextBox)mode.Children[1]));return Task.CompletedTask;});card.Children.Add(button);}
            else{card.Children.Add(clock);var button=ActionButton("应用参数",()=>{Apply(("ClockHz",(TextBox)clock.Children[1]));return Task.CompletedTask;});card.Children.Add(button);}
        }
        else if(use.Kind=="TIM")
        {
            var freq=Param("PWM 频率 (Hz)","FrequencyHz",1000);var duty=Param("占空比 (%)","DutyPercent",50);var row=new WrapPanel();row.Children.Add(freq);row.Children.Add(duty);card.Children.Add(row);
            var button=ActionButton("应用参数",()=>{Apply(("FrequencyHz",(TextBox)freq.Children[1]),("DutyPercent",(TextBox)duty.Children[1]));return Task.CompletedTask;});card.Children.Add(button);
        }
        else if(use.Kind=="ADC")card.Children.Add(Sub("ADC1 单通道：上电只初始化该通道，读数由用户代码通过 HAL_ADC_Start / HAL_ADC_PollForConversion / HAL_ADC_GetValue 完成。"));
        card.Children.Add(ActionButton("移除此外设引脚",()=>{Remove();return Task.CompletedTask;},10,5));
        return new Border{Background=Ui.Panel,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),Padding=new Thickness(12),Child=card};
    }

    private Control BuildClockPage(Stm32Mcu mcu)
    {
        var panel=new StackPanel{Spacing=10};
        panel.Children.Add(Heading("STM32 时钟配置 · 完整交互式时钟树"));
        panel.Children.Add(DiagnosticBanner());
        var clock=Stm32Clock.Calculate(project.Clock);
        if(clockNotice.Length>0)panel.Children.Add(Notice(clockNotice));
        var tree=new Stm32ClockTree(project,next=>
        {
            var result=Stm32Clock.Calculate(next);project.Clock=next;
            clockNotice=result.Valid?"":string.Join("；",result.Errors);MarkChanged();RefreshAll();
            SetStatus(result.Valid?$"时钟已更新：SYSCLK {result.Rate(result.SysClkHz)} · HCLK {result.Rate(result.HclkHz)} · APB1 {result.Rate(result.Apb1Hz)} · APB2 {result.Rate(result.Apb2Hz)} · RTC {result.Rate(Stm32Clock.RtcHz(next)??0)}":"时钟配置已更新但存在错误："+clockNotice);
        });
        panel.Children.Add(tree);
        if(!clock.Valid)panel.Children.Add(Notice("当前时钟配置无效："+string.Join("；",clock.Errors)));
        panel.Children.Add(Sub("上图是 STM32F407 的完整主时钟树：HSI/HSE/LSE/LSI、PLL 输入选择与 M/N/P/Q、SYSCLK 选择、AHB→HCLK→APB1/APB2、定时器倍频、ADC 预分频、PLL48CLK、RTC 时钟源和 IWDG。每个数值框都可以直接填写，不再使用 CPU 目标频率预设下拉框。"));
        panel.Children.Add(Sub($"当前：{Stm32Clock.Describe(clock)}；Flash 等待周期 {clock.FlashWaitStates}。约束：HSE 4–26 MHz；PLLM 2–63、PLLN 50–432、PLLP 只能 2/4/6/8、PLLQ 2–15；VCO 输入 1–2 MHz、VCO 输出 192–432 MHz；SYSCLK/HCLK ≤168 MHz；APB1 ≤42 MHz；APB2 ≤84 MHz；ADC ≤36 MHz；AHB/APB 分频只能取 1/2/4/8/16（AHB 还可 64/128/256/512）。"));
        panel.Children.Add(Sub("时钟源来自 STM32F407 数据手册 RCC 规则与 STM32CubeMX 的时钟配置模型；HSE 通过 HAL 的 HSE_VALUE 传给驱动。RTC 选择 HSE÷N 时会启用 HSE 并写入 RCC 外设时钟配置。"));
        return PageScroll(panel);
    }
    private Control BuildProjectPage(Stm32Mcu mcu)
    {
        var panel=new StackPanel{Spacing=12};
        panel.Children.Add(Heading("工程管理"));
        panel.Children.Add(DiagnosticBanner());
        panel.Children.Add(new Border{Background=Ui.Subtle,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),Padding=new Thickness(12),Child=new StackPanel{Spacing=4,Children={
            new TextBlock{Text=mcu.Name+"  ·  "+mcu.Package,FontSize=15,FontWeight=FontWeight.SemiBold},Sub($"{mcu.Core} · 最高 {mcu.MaxCpuMHz} MHz · {mcu.FlashKb} KB Flash · {mcu.RamKb} KB SRAM + {mcu.CcmRamKb} KB CCM"),Sub("芯片数据："+mcu.Source+" · SHA-256 "+mcu.SourceSha256[..16]+"…")}}});
        var name=new TextBox{Text=project.Name,Width=350};var pathBox=new TextBox{Text=project.CubeF4Path,Width=650};var cmake=new CheckBox{Content="CMake + arm-none-eabi-gcc",IsChecked=project.GenerateCMake};var keil=new CheckBox{Content="Keil MDK-ARM (.uvprojx)",IsChecked=project.GenerateKeil};
        panel.Children.Add(Field("工程名称（C 标识符，字母/数字/下划线）",name));
        var pathRow=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};pathRow.Children.Add(pathBox);
        pathRow.Children.Add(ActionButton("自动查找 STM32CubeF4",()=>{string found=Stm32ProjectRules.FindCubeF4Path()??"";if(found.Length==0){projectNotice="没有找到 STM32CubeF4 固件包，请手动填写路径或设置 STM32_CUBE_F4_PATH。";RefreshAll();return Task.CompletedTask;}pathBox.Text=found;return Task.CompletedTask;}));
        panel.Children.Add(Field("STM32CubeF4 固件包目录",pathRow));
        panel.Children.Add(cmake);panel.Children.Add(keil);
        if(projectNotice.Length>0)panel.Children.Add(Notice(projectNotice));
        panel.Children.Add(ActionButton("应用工程设置",()=>{project.Name=(name.Text??"").Trim();project.CubeF4Path=(pathBox.Text??"").Trim();project.GenerateCMake=cmake.IsChecked==true;project.GenerateKeil=keil.IsChecked==true;Stm32ProjectRules.SynchronizePeripherals(project);projectNotice=Stm32ProjectRules.Validate(project).All(d=>d.Severity!="错误")?"":"配置仍有错误，请查看页面顶部提示。";MarkChanged();RefreshAll();SetStatus("已应用 STM32 工程设置");return Task.CompletedTask;}));
        panel.Children.Add(Sub("生成时写出 Core/Src/main.c、Core/Inc/main.h、HAL 配置头文件、CMakeLists.txt 与/或 <工程名>.uvprojx；同时写出工程根目录的 .stmx 以便继续编辑。"));
        panel.Children.Add(Sub("当前内容：GPIO、UART/USART、I2C、SPI、TIM PWM、ADC1 单通道。CMake 需要 STM32CubeF4 与 Arm GNU 工具链，Keil 需要已安装 STM32F4 DFP 与 ARM Compiler。重新生成会保留 main.c 的 USER CODE 区块。"));
        panel.Children.Add(Sub("工程文件："+(projectFile??"未保存（首次保存时选择 .stmx 路径）")));
        panel.Children.Add(Sub("CMake 生成后在工程目录运行： cmake -S . -B build -G Ninja -DCMAKE_TOOLCHAIN_FILE=cmake/gcc-arm-none-eabi.cmake ; cmake --build build"));
        return PageScroll(panel);
    }

    private async Task NewProjectAsync()
    {
        if(dirty&&!await ConfirmAsync("新建 STM32 工程","当前 STM32 工程有未保存的修改，继续新建？"))return;
        project=Stm32ProjectRules.NewProject();projectFile=null;dirty=false;selectedPin="PA9";pinNotice=clockNotice=peripheralNotice=projectNotice="";RefreshAll();SetStatus("已新建 STM32F407VG 工程");
    }
    private async Task OpenProjectAsync()
    {
        if(dirty&&!await ConfirmAsync("打开 STM32 工程","当前 STM32 工程有未保存的修改，继续打开其他工程？"))return;
        var files=await StorageProvider.OpenFilePickerAsync(new(){Title="打开 STM32 工程",FileTypeFilter=[new("STM32 工程"){Patterns=["*.stmx","*.ioc","*.stm2mx"]}]});
        if(files.FirstOrDefault()?.TryGetLocalPath() is not string path)return;
        try{
            var ioc=Stm32ProjectRouting.IsIoc(path);
            var format=ioc?Stm32ProjectFormat.Official:Stm32ProjectRouting.Detect(path);
            if(format==Stm32ProjectFormat.Hal2){await Stm32Hal2DeviceWindow.OpenSavedAsync(this,path);return;}
            if(format==Stm32ProjectFormat.Official)
            {
                var installed=Stm32OfficialDatabase.DiscoverInstallation()??throw new InvalidDataException("当前缺少此 STM32 工程所需的器件资料。");
                var db=await Task.Run(()=>Stm32OfficialDatabase.Open(installed));
                await new Stm32OfficialWindow(db,path).ShowDialog(this);return;
            }
            var loaded=Stm32ProjectStore.Load(path);project=loaded;projectFile=path;dirty=false;selectedPin=project.Pins.FirstOrDefault()?.Pin??"PA9";pinNotice=clockNotice=peripheralNotice=projectNotice="";RefreshAll();SetStatus("已打开 STM32 工程："+path);}catch(Exception ex){await MessageAsync("打开 STM32 工程失败",ex.Message);}
    }
    private Task<bool> SaveProjectAsync()=>SaveProjectAsAsync(false);
    private async Task<bool> SaveProjectAsAsync(bool choosePath)
    {
        string? path=projectFile;
        if(path is null||choosePath)
        {
            path=await new Stm32SaveFormatDialog(project.Name,path,"此旧工程的专用配置尚未验证到 .ioc 的完整映射，请保存为 .stmx。").ShowDialog<string?>(this);
            if(path is null)return false;
        }
        try{Stm32ProjectStore.Save(project,path);projectFile=path;dirty=false;RefreshTitle();SetStatus("STM32 工程已保存："+path);return true;}
        catch(Exception ex){await MessageAsync("保存失败",ex.Message);return false;}
    }
    private async Task GenerateAsync()
    {
        var validation=Stm32ProjectRules.Validate(project).Where(d=>d.Severity=="错误").ToArray();
        if(validation.Length>0){await MessageAsync("STM32 配置尚不能生成","请先修复以下问题：\n\n"+string.Join("\n",validation.Take(8).Select(d=>"• "+d.Message)));return;}
        var dirs=await StorageProvider.OpenFolderPickerAsync(new(){Title="选择 STM32 工程输出目录"});
        if(dirs.FirstOrDefault()?.TryGetLocalPath() is not string directory)return;
        try
        {
            Stm32ProjectGenerator.Generate(project,directory);
            string stem=Path.GetFileNameWithoutExtension(Stm32ProjectGenerator.SafeName(project.Name));
            string projectPath=Path.Combine(directory,stem+".stmx");
            if(File.Exists(projectPath)){projectFile=projectPath;dirty=false;RefreshTitle();}
            SetStatus("STM32 工程已生成："+directory);
            await MessageAsync("STM32 工程已生成",$"输出目录：\n{directory}\n\n"+(project.GenerateCMake?"• CMake：使用 STM32CubeF4 与 arm-none-eabi-gcc\n":"")+(project.GenerateKeil?"• Keil：打开 "+stem+".uvprojx\n":"")+"\n请查看 README.md 中的构建命令。");
        }
        catch(Exception ex){await MessageAsync("STM32 工程生成失败",ex.Message);}
    }
    private async Task<bool> ConfirmAsync(string title,string message)
    {
        var dialog=new Window{Title=title,Icon=Ui.AppIcon,Width=460,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,CanResize=false,Background=Ui.Panel,Foreground=Ui.Ink};
        bool result=false;var no=new Button{Content="取消"};no.Click+=(_,_)=>dialog.Close();var yes=new Button{Content="确认"};yes.Click+=(_,_)=>{result=true;dialog.Close();};
        dialog.Content=new StackPanel{Spacing=18,Margin=new Thickness(22),Children={new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap},new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=8,Children={no,yes}}}};
        await dialog.ShowDialog(this);return result;
    }
    private async Task<string?> AskCloseChoiceAsync()
    {
        var dialog=new Window{Title="STM32 工程尚未保存",Icon=Ui.AppIcon,Width=500,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,CanResize=false,Background=Ui.Panel,Foreground=Ui.Ink};
        string? result=null;var save=new Button{Content="保存"};save.Click+=(_,_)=>{result="save";dialog.Close();};var discard=new Button{Content="不保存"};discard.Click+=(_,_)=>{result="discard";dialog.Close();};var cancel=new Button{Content="取消"};cancel.Click+=(_,_)=>dialog.Close();
        dialog.Content=new StackPanel{Spacing=18,Margin=new Thickness(22),Children={new TextBlock{Text="是否保存 STM32 工程？",TextWrapping=TextWrapping.Wrap},new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=8,Children={cancel,discard,save}}}};
        await dialog.ShowDialog(this);return result;
    }
    private async Task MessageAsync(string title,string message)
    {
        var dialog=new Window{Title=title,Icon=Ui.AppIcon,Width=560,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,CanResize=false,Background=Ui.Panel,Foreground=Ui.Ink};
        var ok=new Button{Content="确定"};ok.Click+=(_,_)=>dialog.Close();
        dialog.Content=new StackPanel{Spacing=18,Margin=new Thickness(22),Children={new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap},new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Children={ok}}}};
        await dialog.ShowDialog(this);
    }
}
