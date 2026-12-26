using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Shapes;
using Avalonia.Platform.Storage;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

/// <summary>Package-specific HAL2 data browser and bounded pin-route editor.</summary>
internal sealed partial class Stm32Hal2DeviceWindow : Window
{
    private readonly Stm32Hal2Catalog catalog;
    private readonly Stm32Hal2DeviceEntry entry;
    private readonly ComboBox orderCodes;
    private readonly TextBlock orderNote;
    private readonly TabControl tabs=new();
    private string? code;
    private Stm32Hal2Limitations? restrictions;
    private string limitationStatus="";
    private static T Id<T>(T c,string id) where T:Control {AutomationProperties.SetAutomationId(c,id);return c;}
    private static TextBlock Text(string text,bool title=false)=>Stm32CatalogPicker.Message(text,title);
    private static Border Card(Control child)=>Stm32CatalogPicker.Card(child);
    private static ScrollViewer Scroll(Control child)=>new(){Content=child};
    private static string Dash(string? value)=>string.IsNullOrWhiteSpace(value)?"未记录":value;
    private static string Freq(decimal? hz)=>hz.HasValue?hz.Value.ToString("0.###",CultureInfo.InvariantCulture)+" Hz":"未知";

    public Stm32Hal2DeviceWindow(Stm32Hal2Catalog catalog,Stm32Hal2DeviceEntry entry,Stm32Hal2PinConfiguration? opened=null,string? openedPath=null)
    {
        this.catalog=catalog;this.entry=entry;config=opened;projectPath=openedPath;Title=WindowTitle;
        Icon=Ui.AppIcon;Width=1440;Height=900;MinWidth=1100;MinHeight=680;
        Background=Ui.Page;Foreground=Ui.Ink;FontFamily=new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        var header=new StackPanel{Spacing=4};
        header.Children.Add(Id(Text("SECubemx · "+entry.ReferenceName,true),"Hal2DeviceTitle"));
        header.Children.Add(Text($"{entry.Family} · {entry.Line} · {entry.Package} · 裸片 {entry.DieName}"));
        header.Children.Add(Id(new Border{Background=Ui.BrandYellowSoft,Padding=new Thickness(8,6),Child=Text("可配置引脚并保存 STM32 工程。外设、时钟和中断页面当前提供器件资料，不写入芯片。")},"Hal2ReadOnlyNotice"));
        orderCodes=Id(new ComboBox{ItemsSource=entry.OrderCodes,SelectedItem=opened?.OrderCode??(entry.OrderCodes.Count==1?entry.OrderCodes[0]:null),
            PlaceholderText="请选择订货号",MinWidth=245},"Hal2OrderCode");
        code=orderCodes.SelectedItem as string;
        orderNote=Text("");header.Children.Add(EditorToolbar(opened));header.Children.Add(orderNote);
        var root=new Grid{Margin=new Thickness(12),RowDefinitions=new("Auto,*,Auto"),RowSpacing=9};
        root.Children.Add(Card(header));Grid.SetRow(tabs,1);root.Children.Add(tabs);
        var footer=Footer();Grid.SetRow(footer,2);root.Children.Add(footer);
        Content=root;Id(tabs,"Hal2DeviceTabs");
        var builders=new (string Caption,Func<Control> Build)[]{("引脚与封装",BuildPins),("外设资料",BuildPeripherals),("时钟树",BuildClock),("DMA / NVIC / EXTI",BuildAuxiliary),("来源与上下文",BuildSource)};
        foreach(var b in builders)tabs.Items.Add(new TabItem{Header=b.Caption});
        void ShowTab(){if(tabs.SelectedItem is TabItem t&&t.Content is null){
            try{t.Content=builders[tabs.SelectedIndex].Build();}
            catch(Exception ex){t.Content=Card(Text("该页静态描述不可用："+ex.Message));}}}
        orderCodes.SelectionChanged+=(_,_)=>{
            code=orderCodes.SelectedItem as string;UpdateOrderNote();UpdateToolbar();
            // SKU-dependent view is rebuilt from the same source, not guessed from a die-wide capability.
            if(tabs.Items[1] is TabItem t)t.Content=null;ShowTab();
        };
        try{var path=catalog.ResolveDescriptor(entry,"limitations");if(path is not null)restrictions=Stm32Hal2Metadata.LoadLimitations(path);
            else limitationStatus="未匹配限制描述符。";}
        catch(Exception ex){limitationStatus="限制描述读取失败："+ex.Message;}
        UpdateOrderNote();UpdateToolbar();tabs.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.Source,tabs))ShowTab();};tabs.SelectedIndex=0;ShowTab();
    }
    private void UpdateOrderNote()=>orderNote.Text=code is null?"未选具体订货号：以下为封装与裸片级资料，不代表每款可订购芯片的全部外设均可用。":
        "已选择 "+code+"；"+(restrictions?.For(code) is {} cut?
            $"官方该订货号记录移除 {cut.RemovedPeripherals.Count} 个外设、{cut.RemovedMiddlewares.Count} 个中间件、{cut.RemovedUtilities.Count} 个 utility。":
            "没有该订货号的明确限制记录，不能推断无任何限制。"+limitationStatus);
    private string Required(string kind)=>catalog.ResolveDescriptor(entry,kind)??throw new InvalidDataException("缺少经过匹配的 "+kind+" 描述符。");
    private Control BuildPins()
    {
        var data=Stm32Hal2Metadata.LoadPinout(Required("pinout"));
        var device=Stm32CatalogPicker.DiagramDevice(entry,data);
        var host=Id(new ContentControl(),"Hal2PinReadback");
        var list=Id(new ListBox{ItemTemplate=new FuncDataTemplate<Stm32Hal2Position>((p,_)=>Text(p is null?"":PositionText(p)))},"Hal2PinList");
        string PositionText(Stm32Hal2Position p)=>p.Position+" · "+(p.Bonds.Count==0?"NC":string.Join(" / ",p.Bonds.Select(b=>b.DiePad)));
        var query=Id(new TextBox{Watermark="搜索焊盘、引脚、信号或 AF"},"Hal2PinSearch");
        var left=new Grid{RowDefinitions=new("Auto,Auto,*"),RowSpacing=5};
        left.Children.Add(Text($"{data.PackageName} · {data.Positions.Count} 个封装位置"+(data.DeclaredIoCount is {} c?$" · 声明 I/O {c}":"")));
        Grid.SetRow(query,1);left.Children.Add(query);Grid.SetRow(list,2);left.Children.Add(list);
        Stm32OfficialPackageView? diagram=null;
        void Show(Stm32Hal2Position p)
        {
            var r=new StackPanel{Spacing=5};
            r.Children.Add(Text("物理焊盘 "+p.Position,true));
            if(p.Bonds.Count==0)r.Children.Add(Text("官方记录中未连接芯片内部焊盘 (NC)。"));
            if(p.Bonds.Count>1)r.Children.Add(Text("同一物理位置对应多个裸片焊盘；未代替用户选择共享模式。"));
            foreach(var bond in p.Bonds){
                var pad=data.DiePads[bond.DiePad];
                r.Children.Add(Text(pad.Name+" · "+(pad.IsGpio?"GPIO 输入/输出":Dash(pad.PinType)),true));
                r.Children.Add(Text($"类型：{pad.Type} · 功能：{Dash(pad.Function)} · 电源域：{Dash(pad.PowerSource)}"));
                if(bond.HasSharing)r.Children.Add(Text("此焊盘具共享/复用限制，需结合上下文。"));
                foreach(var s in data.SignalsForPad(pad.Name))r.Children.Add(Text(Stm32ChineseUi.Signal(s.Name)+(s.Alternate is {} af?$" · AF{af}":"")+
                    " · "+s.FunctionType+(s.Instance.Length>0?" · "+s.Instance:"")));
            }
            var choices=new Expander{Header="查看此脚的全部官方候选资料",Content=r};
            var editor=new StackPanel{Spacing=6};editor.Children.Add(Text("引脚 "+PositionText(p),true));
            RenderPinEditor(editor,p.Position);editor.Children.Add(choices);host.Content=Scroll(editor);
            var first=device.Pins.FirstOrDefault(x=>x.Position==p.Position);
            if(first is not null)diagram?.UpdatePins(PinMap(),first.Name,first.Position);
        }
        Stm32Hal2Position? lastPosition=null;
        refreshPins=()=>{if(lastPosition!=null)Show(lastPosition);else diagram?.UpdatePins(PinMap(),null,null);};
        diagram=new Stm32OfficialPackageView(device,PinMap(),null,p=>{
            var position=data.Positions.FirstOrDefault(x=>x.Position==p.Position);if(position is null)return;
            lastPosition=position;Show(position);if(list.Items.Contains(position))list.SelectedItem=position;
        });
        void Filter(){
            string q=query.Text?.Trim()??"";
            var matching=data.Positions.Where(p=>PositionText(p).Contains(q,StringComparison.OrdinalIgnoreCase)||p.Bonds.Any(b=>
                data.SignalsForPad(b.DiePad).Any(s=>s.Name.Contains(q,StringComparison.OrdinalIgnoreCase)||
                    Stm32ChineseUi.Signal(s.Name).Contains(q,StringComparison.OrdinalIgnoreCase)||(s.Alternate is {} a&&("AF"+a).Contains(q,StringComparison.OrdinalIgnoreCase))))).ToArray();
            list.ItemsSource=matching;
        }
        query.TextChanged+=(_,_)=>Filter();list.SelectionChanged+=(_,_)=>{if(list.SelectedItem is Stm32Hal2Position p){lastPosition=p;Show(p);}};
        Filter();host.Content=Text("选择物理焊盘查看实际候选信号与复用功能。");
        var body=new Grid{ColumnDefinitions=new("220,*,340"),ColumnSpacing=6};
        body.Children.Add(Card(left));var center=Card(diagram);Grid.SetColumn(center,1);body.Children.Add(center);var detail=Card(host);Grid.SetColumn(detail,2);body.Children.Add(detail);return body;
    }
    private Control BuildPeripherals()
    {
        var data=Stm32Hal2Metadata.LoadPeripherals(Required("peripherals"));
        var cut=code is null?null:restrictions?.For(code);
        var removed=cut?.RemovedPeripherals.ToHashSet(StringComparer.OrdinalIgnoreCase)??new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Removed(Stm32Hal2Peripheral p)=>removed.Contains(p.Name)||removed.Contains(p.Id);
        var query=Id(new TextBox{Watermark="搜索外设实例 / 类型 / 协议"},"Hal2PeripheralSearch");
        var list=Id(new ListBox{ItemTemplate=new FuncDataTemplate<Stm32Hal2Peripheral>((p,_)=>Text(p is null?"":p.Name+" · "+p.Type+(Removed(p)?" · 本订货号不提供":"")))},"Hal2PeripheralList");
        var host=Id(new ContentControl{Content=Text("选择外设实例查看裸片级官方静态描述。")},"Hal2PeripheralReadback");
        var side=new Grid{RowDefinitions=new("Auto,Auto,*"),RowSpacing=5};
        side.Children.Add(Text($"官方裸片外设描述：{data.Peripherals.Count} 个条目",true));Grid.SetRow(query,1);side.Children.Add(query);
        Grid.SetRow(list,2);side.Children.Add(list);
        bool Contains(string text,string q)=>text.Contains(q,StringComparison.OrdinalIgnoreCase);
        void Filter(){var q=query.Text?.Trim()??"";list.ItemsSource=data.Peripherals.Where(p=>Contains(p.Name,q)||Contains(p.Type,q)||p.Protocols.Any(r=>Contains(r.Type,q))).ToArray();}
        query.TextChanged+=(_,_)=>Filter();Filter();
        list.SelectionChanged+=(_,_)=>{
            if(list.SelectedItem is not Stm32Hal2Peripheral p)return;
            var r=new StackPanel{Spacing=5};r.Children.Add(Text(p.Name+" · "+p.Type,true));
            r.Children.Add(Text($"实体 {p.EntityType} · 版本 {Dash(p.Version)} · ID {p.Id}"));
            r.Children.Add(Text(Removed(p)?"明确限制：该订货号移除此外设；下面仅保留裸片原始资料用于对照。":"裸片级描述；订货号、上下文及关联限制需要独立确认。以下不是当前模式。"));
            foreach(var pr in p.Protocols){r.Children.Add(Text("协议："+pr.Type+" "+pr.Version,true));
                foreach(var mode in pr.Modes)r.Children.Add(Text(Stm32ChineseUi.WithToken(Stm32ChineseUi.Mode(mode),mode)));
                foreach(var signal in pr.Signals)r.Children.Add(Text("信号 "+signal.Signal+" · "+signal.Role));}
            if(p.PinSignals.Count>0){r.Children.Add(Text("外设级候选引脚信号",true));foreach(var s in p.PinSignals)r.Children.Add(Text(s.Signal+" · "+s.Role));}
            if(p.Connections.Count>0){r.Children.Add(Text("资源连接（只读）",true));foreach(var c in p.Connections)
                r.Children.Add(Text($"{c.Kind} · {c.Id} · {c.IpSignal} · {c.Source} → {string.Join(", ",c.Destinations)}"));}
            var raw=new Expander{Header="官方完整原始外设描述",Content=new TextBox{Text=p.Raw.GetRawText(),AcceptsReturn=true,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MaxHeight=260}};
            r.Children.Add(raw);host.Content=Scroll(r);
        };
        var body=new Grid{ColumnDefinitions=new("300,*"),ColumnSpacing=6};body.Children.Add(Card(side));var right=Card(host);Grid.SetColumn(right,1);body.Children.Add(right);return body;
    }
    private Control BuildClock()
    {
        var clock=Stm32Hal2Clock.Load(Required("clock"));
        var panel=new Grid{RowDefinitions=new("Auto,*"),RowSpacing=5};
        panel.Children.Add(Text($"{clock.Nodes.Count} 个原始节点 · {clock.Edges.Count} 条拓扑关系 · {clock.Diagnostics.Count} 条诊断。默认值为描述符名义读回，不是已配置或实测频率；不提供编辑。图中包含共用描述的节点，实际可用外设仍受订货号和启用条件限制。"));
        var modes=new TabControl();modes.Items.Add(new TabItem{Header="拓扑图（只读）"});modes.Items.Add(new TabItem{Header="节点和诊断",Content=ClockList(clock)});
        ((TabItem)modes.Items[0]!).Content=ClockGraph(clock);
        modes.SelectedIndex=0;Grid.SetRow(modes,1);panel.Children.Add(modes);return panel;
    }
    private static string NodeText(Stm32Hal2ClockNode n)
    {
        string value=n.Kind is "multiplier" or "divider" or "fractionalValue" or "multiplexor"?
            (n.RawDefault.Length>0?"默认 "+n.RawDefault:"默认未知"):
            n.ComputedHz.HasValue?Freq(n.ComputedHz):n.DeclaredHz.HasValue?"声明 "+Freq(n.DeclaredHz):
            n.RawDefault.Length>0?"默认 "+n.RawDefault:"未知";
        if(n.MatchesDeclaredFrequency==false)value+=" / 声明 "+Freq(n.DeclaredHz);
        return value;
    }
    private static string DescribeNode(Stm32Hal2ClockNode n)=>Stm32Hal2ClockUiText.Describe(n);
    private static Control ClockList(Stm32Hal2ClockSnapshot clock)
    {
        var q=Id(new TextBox{Watermark="搜索时钟节点 ID / 标签"},"Hal2ClockSearch");
        var list=Id(new ListBox{ItemTemplate=new FuncDataTemplate<Stm32Hal2ClockNode>((n,_)=>Text(n is null?"":n.Id+" · "+NodeText(n)))},"Hal2ClockNodes");
        var right=new ContentControl{Content=Text("选择节点读取默认值、声明值、计算值及约束。")};
        void Filter(){string s=q.Text??"";list.ItemsSource=clock.Nodes.Where(n=>n.Id.Contains(s,StringComparison.OrdinalIgnoreCase)||n.Label.Contains(s,StringComparison.OrdinalIgnoreCase)).ToArray();}
        q.TextChanged+=(_,_)=>Filter();Filter();
        list.SelectionChanged+=(_,_)=>{if(list.SelectedItem is Stm32Hal2ClockNode n){var r=new StackPanel{Spacing=6,Children={Text(DescribeNode(n))}};
            foreach(var d in clock.Diagnostics.Where(d=>d.NodeId==n.Id))r.Children.Add(Text(Stm32Hal2ClockUiText.Diagnostic(d)));right.Content=Scroll(r);}};
        var left=new Grid{RowDefinitions=new("Auto,*"),RowSpacing=4};left.Children.Add(q);Grid.SetRow(list,1);left.Children.Add(list);
        var body=new Grid{ColumnDefinitions=new("*,*"),ColumnSpacing=6};body.Children.Add(Card(left));var card=Card(right);Grid.SetColumn(card,1);body.Children.Add(card);return body;
    }
    private static Control ClockGraph(Stm32Hal2ClockSnapshot clock)
    {
        var nodes=clock.Nodes.Where(n=>!n.IsDecoration&&double.IsFinite(n.X)&&double.IsFinite(n.Y)&&Math.Abs(n.X)<20000&&Math.Abs(n.Y)<20000).ToArray();
        if(nodes.Length==0)return Text("该描述无可绘制的节点坐标；请使用节点列表。");
        double minX=nodes.Min(n=>n.X),minY=nodes.Min(n=>n.Y);
        var boxes=nodes.ToDictionary(n=>n.Id,n=>new Rect(n.X-minX+12,n.Y-minY+12,Math.Clamp(n.Width,90,260),Math.Clamp(n.Height,47,96)));
        var canvas=new Canvas{Width=boxes.Values.Max(b=>b.Right)+12,Height=boxes.Values.Max(b=>b.Bottom)+12,Background=Ui.Subtle};
        foreach(var edge in clock.Edges)
        {
            if(!boxes.TryGetValue(edge.From,out var a)||!boxes.TryGetValue(edge.To,out var b))continue;
            canvas.Children.Add(new Line{StartPoint=new Point(a.Right,a.Center.Y),EndPoint=new Point(b.Left,b.Center.Y),
                Stroke=edge.DefaultSelected==true?Ui.Accent:Ui.Edge,StrokeThickness=edge.DefaultSelected==true?2:1,IsHitTestVisible=false});
        }
        var detail=Id(Text("点击节点查看源描述、候选值、名义频率及诊断。"),"Hal2ClockDetail");
        foreach(var n in nodes)
        {
            var rect=boxes[n.Id];
            var cell=Id(new Button{Width=rect.Width,Height=rect.Height,Padding=new Thickness(2),Background=Ui.Panel,
                BorderBrush=n.MatchesDeclaredFrequency==false?Ui.BrandYellow:Ui.Edge,BorderThickness=new Thickness(1),
                Content=new StackPanel{Children={new TextBlock{Text=n.Label.Length==0?n.Id:n.Label,FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis},new TextBlock{Text=NodeText(n),FontSize=10,TextWrapping=TextWrapping.Wrap}}}},"Hal2ClockNode-"+n.Id);
            ToolTip.SetTip(cell,DescribeNode(n));cell.Click+=(_,_)=>detail.Text=DescribeNode(n)+"\n"+string.Join("\n",clock.Diagnostics.Where(d=>d.NodeId==n.Id).Select(Stm32Hal2ClockUiText.Diagnostic));
            Canvas.SetLeft(cell,rect.X);Canvas.SetTop(cell,rect.Y);canvas.Children.Add(cell);
        }
        var body=new Grid{RowDefinitions=new("Auto,*,125"),RowSpacing=4};
        body.Children.Add(Text("节点位置来自官方坐标；连线按实际拓扑直连，蓝线标记已知描述符默认源。"));
        var view=new ScrollViewer{Content=canvas,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto};
        Grid.SetRow(view,1);body.Children.Add(view);var inspector=Card(Scroll(detail));Grid.SetRow(inspector,2);body.Children.Add(inspector);return body;
    }
    private Control BuildAuxiliary()
    {
        var choice=Id(new ComboBox{ItemsSource=new[]{"DMA","NVIC","EXTI"},SelectedIndex=0},"Hal2AuxKind");
        var query=Id(new TextBox{Watermark="搜索资源名称、信号、IRQ注释或连接"},"Hal2AuxSearch");
        var list=Id(new ListBox{ItemTemplate=new FuncDataTemplate<string>((str,_)=>Text(str??""))},"Hal2AuxReadback");
        string[] rows=[];
        string Bool(bool? b)=>b.HasValue?(b.Value?"是":"否"):"未记录";
        void Filter(){string q=query.Text??"";list.ItemsSource=rows.Where(r=>r.Contains(q,StringComparison.OrdinalIgnoreCase)).ToArray();}
        void Load(){try{
            string kind=choice.SelectedItem?.ToString()??"DMA";using var doc=catalog.ReadDescriptor(entry,kind);
            if(kind=="DMA"){var dma=Stm32Hal2Metadata.ReadDma(doc.RootElement);
                rows=dma.Instances.Select(i=>i.Name+" · 通道："+string.Join(", ",i.Channels.Select(c=>c.Name)))
                    .Concat(dma.Links.Select(x=>$"{x.DmaInstance} · {x.Event} ← {x.SourceInstance} / {x.SignalId} · {x.Type}")).ToArray();}
            else if(kind=="NVIC"){var nvic=Stm32Hal2Metadata.ReadNvic(doc.RootElement);
                rows=nvic.Instances.SelectMany(i=>i.Interrupts.Select(x=>$"{i.Instance} ({i.CpuInstance}) · {x.Name} · {x.Description} · Secure {Bool(x.Secure)} / NonSecure {Bool(x.NonSecure)} · 优先级位数 {i.PriorityBits}"+(x.DocumentedIrqNumber is {} n?$" · IRQ编号（官方注释）{n}":""))).ToArray();}
            else{var exti=Stm32Hal2Metadata.ReadExti(doc.RootElement);
                rows=exti.Lines.Select(x=>$"{x.LineId} · 对应 NVIC {Dash(x.ConnectedNvic)} · 描述可配置 {Bool(x.Configurable)}\n"+string.Join(" / ",x.Sources.Select(s=>$"{s.Instance} {s.Pin} {s.Source}"))).ToArray();}
            }
            catch(Exception ex){rows=["描述不可用："+ex.Message];}Filter();}
        query.TextChanged+=(_,_)=>Filter();choice.SelectionChanged+=(_,_)=>Load();Load();
        var panel=new Grid{RowDefinitions=new("Auto,Auto,Auto,*"),RowSpacing=5};
        panel.Children.Add(Text("官方 DMA/NVIC/EXTI 静态描述：不推断请求号、映射、共享、安全域或中断是否可启用，不进入 HAL1 编辑器。"));
        Grid.SetRow(choice,1);panel.Children.Add(choice);Grid.SetRow(query,2);panel.Children.Add(query);Grid.SetRow(list,3);panel.Children.Add(list);return panel;
    }
    private Control BuildSource()
    {
        var p=new StackPanel{Spacing=8};p.Children.Add(Text("官方来源与执行上下文",true));
        p.Children.Add(Text(entry.ReferenceName+" · "+entry.PackName+" "+entry.PackVersion));
        p.Children.Add(Text("订货号："+string.Join(" / ",entry.OrderCodes)));
        p.Children.Add(Text("上下文（只读，不自动选择 TrustZone）",true));
        foreach(var e in entry.ExecutionEngines)p.Children.Add(Text($"{e.Name} · TrustZone {Dash(e.TrustZone)} · Security {Dash(e.Security)}"+(e.IsDefault?" · 默认声明":"")));
        p.Children.Add(Text("描述符匹配结果",true));
        foreach(var d in entry.Descriptors.Values.OrderBy(d=>d.Kind))
            p.Children.Add(Text($"{d.Kind} · {(d.Available?"已匹配":"不可用")} · {d.RelativePath} · schema {d.ActualSchemaVersion} · 版本 {d.ActualVersion}"+(d.Diagnostic is {} note?" · "+note:"")));
        p.Children.Add(Text("引脚分配采用 HAL2 封装、复用和订货号约束，与其他 STM32 工程一样保存在 .stmx 文件。仅显示时钟和外设的官方描述，不等于支持全部硬件配置、信号电气属性或模式。"));
        return Scroll(Card(p));
    }
}

