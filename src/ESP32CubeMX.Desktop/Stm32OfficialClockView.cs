using System.Globalization;
using Path = System.IO.Path;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

/// <summary>Paint installed CubeMX artwork in its native pixel coordinate system; place live editors over it.</summary>
internal sealed class Stm32OfficialClockView : UserControl
{
    // CubeMX ZoomPanel uses artwork zoom 0.75 at its native XML control layout; base and overlays use the same transform.
    private const double BaseArtScale = 0.75;
    private static readonly IBrush SourceFill = Brush.Parse("#39A9DC"), Ink = Brush.Parse("#233749"), Edge = Brush.Parse("#6C7780");
    private readonly Stm32OfficialClockGraph graph;
    private readonly Dictionary<string, Stm32OfficialParameter> parameters;
    private readonly IReadOnlyList<Stm32OfficialParameter> parameterDefinitions;
    private readonly bool confirmedSnapshot;
    private readonly IReadOnlyDictionary<string,decimal?>? nativeReadbacks;
    private bool Unresolved(Stm32OfficialClockNode n)=>nativeReadbacks!=null&&(!nativeReadbacks.TryGetValue(n.Id,out var v)||v==null);
    private readonly IReadOnlyDictionary<string,string> values;
    private readonly HashSet<string> rccModes;
    private readonly string model;
    private bool FourPixelVariant=>new[]{"STM32F427","STM32F429","STM32F437","STM32F439"}.Any(prefix=>model.StartsWith(prefix,StringComparison.OrdinalIgnoreCase));
    private readonly Action<Stm32OfficialAction,string?> commit;
    private readonly Action<Stm32OfficialClockNode,string,double,string?> resolve;
    private readonly Action<string> status;
    private readonly Dictionary<string, Bitmap> bitmaps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Canvas canvas = new() { Background = Brushes.White, ClipToBounds = true };
    private readonly ScrollViewer viewport;
    private bool released;
    private readonly List<Control> editControls=[];
    private void TrackEditable(Control field){if(!editControls.Contains(field))editControls.Add(field);}
    public void SetEditingEnabled(bool enabled)
    {
        foreach(var control in editControls)control.IsEnabled=enabled;
    }

    public Stm32OfficialClockView(Stm32OfficialClockGraph graph, IEnumerable<Stm32OfficialParameter> parameters,
        IReadOnlyDictionary<string,string> values, Action<Stm32OfficialAction,string?> commit, Action<Stm32OfficialClockNode,string,double,string?> resolve, Action<string> status,
        Vector offset, Action<Vector> offsetChanged, IEnumerable<string> modes, string model, bool readOnly=false,string? restoreFocusId=null,bool confirmedSnapshot=false,IReadOnlyDictionary<string,decimal?>? nativeReadbacks=null)
    {
        this.graph = graph; this.values = values; this.commit = commit; this.resolve=resolve; this.status = status;
        rccModes=modes.ToHashSet(StringComparer.OrdinalIgnoreCase);this.model=model;
        this.confirmedSnapshot=confirmedSnapshot;this.nativeReadbacks=nativeReadbacks;
        parameterDefinitions=parameters.ToArray();
        this.parameters = parameterDefinitions.GroupBy(p=>p.Name,StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g=>g.Key,g=>g.FirstOrDefault(p=>p.Conditions.Count>0&&p.Conditions.All(ConfirmedCondition))??g.FirstOrDefault(p=>p.Conditions.Count==0)??g.First(),StringComparer.OrdinalIgnoreCase);
        viewport = new ScrollViewer { Content = canvas, Background = Brushes.White,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetAutomationId(viewport,"stm32-clock-scroll");
        // Disable all child edit controls in a scoped IOC preview, but not its scroll viewer.
        canvas.IsEnabled=!readOnly;
        Content = viewport;
        Build();
        bool restored = false;
        AttachedToVisualTree += (_,_) =>
        {
            if(released) { released=false; Build(); }
            Dispatcher.UIThread.Post(() =>
            {
                if(released)return;
                viewport.Offset=offset;
                if(!readOnly&&restoreFocusId is not null)
                {
                    var target=canvas.GetVisualDescendants().OfType<Control>()
                        .FirstOrDefault(c=>AutomationProperties.GetAutomationId(c)==restoreFocusId);
                    if(target is {IsEffectivelyEnabled:true,Focusable:true})
                    {
                        target.Focus();
                        // Focus restoration must not pan the chart to a different position.
                        viewport.Offset=offset;
                    }
                    restoreFocusId=null;
                }
                restored=true;
            }, DispatcherPriority.Loaded);
        };
        viewport.ScrollChanged += (_,_) => { if(restored && !released) offsetChanged(viewport.Offset); };
        DetachedFromVisualTree += (_,_) =>
        {
            restored=false; released=true;
            canvas.Children.Clear();
            editControls.Clear();
            foreach(var image in bitmaps.Values) image.Dispose();
            bitmaps.Clear();
        };
    }

    private void Build()
    {
        editControls.Clear();
        double width=0,height=0;
        void Place(Control c,double x,double y,double w,double h)
        {
            Canvas.SetLeft(c,x); Canvas.SetTop(c,y);
            c.Width=w; c.Height=h; canvas.Children.Add(c);
            width=Math.Max(width,x+w); height=Math.Max(height,y+h);
        }
        bool Artwork(string? path,int x,int y,string id)
        {
            if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return false;
            try
            {
                if(!bitmaps.TryGetValue(path,out var bitmap))
                {
                    using var stream=File.OpenRead(path);
                    bitmap=new Bitmap(stream); bitmaps[path]=bitmap;
                }
                var image=new Image {Source=bitmap,Stretch=Stretch.Fill,IsHitTestVisible=false};
                AutomationProperties.SetAutomationId(image,id);
                RenderOptions.SetBitmapInterpolationMode(image,BitmapInterpolationMode.LowQuality);
                Place(image,x*BaseArtScale,y*BaseArtScale,bitmap.PixelSize.Width*BaseArtScale,bitmap.PixelSize.Height*BaseArtScale); return true;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
            { return false; }
        }
        bool hasBase=Artwork(graph.BackgroundImagePath,0,0,"stm32-clock-artwork");
        foreach(var layer in graph.Backgrounds??[])
            Artwork(layer.ImagePath,layer.X,layer.Y,"stm32-clock-layer-"+layer.Name);
        // The base and the optional opaque masks already contain the exact routes. A generic
        // orthogonal connector would double-draw or add non-existent connections.
        void Caption(string value,double x,double y,double w,double h,IBrush color,bool bold=false)
        {
            if(string.IsNullOrWhiteSpace(value))return;
            TextBlock Line(string line)=>new() {Text=line,FontSize=9,FontFamily=new("Arial, Microsoft YaHei UI"),
                FontWeight=bold?FontWeight.Bold:FontWeight.Normal,Foreground=color,VerticalAlignment=VerticalAlignment.Center,
                IsHitTestVisible=false,TextWrapping=TextWrapping.NoWrap};
            var lines=value.Split('\n');
            if(lines.Length>1)
            {
                // Separate controls keep Avalonia's no-wrap paragraph formatter from
                // dropping text after the line break in ST's two-line AHB bus label.
                var stack=new StackPanel {VerticalAlignment=VerticalAlignment.Center,Spacing=0,IsHitTestVisible=false};
                foreach(var line in lines)stack.Children.Add(Line(line));
                Place(new Border{Child=stack,IsHitTestVisible=false},x,y-2,w,Math.Max(h,lines.Length*12));
            }
            else Place(new Border{Child=Line(value),IsHitTestVisible=false},x,y,w,h);
        }
        void Icon(string entry,double x,double y)
        {
            try
            {
                if(!bitmaps.TryGetValue(entry,out var bm))
                {
                    var install=new DirectoryInfo(Path.GetDirectoryName(graph.SourceFile)!).Parent?.Parent?.Parent?.FullName;
                    if(install is null)return;
                    var path=Path.Combine(install,"plugins","clock.jar");if(!File.Exists(path))return;
                    using var zip=System.IO.Compression.ZipFile.OpenRead(path);var image=zip.GetEntry("com/st/microxplorer/plugins/clock/gui/"+entry);
                    if(image is null)return;
                    using var bytes=new MemoryStream();using(var stream=image.Open())stream.CopyTo(bytes);bytes.Position=0;
                    bm=new Bitmap(bytes);bitmaps[entry]=bm;
                }
                Place(new Image{Source=bm,Stretch=Stretch.Fill,IsHitTestVisible=false},x,y,bm.PixelSize.Width,bm.PixelSize.Height);
            }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException){}
        }
        foreach(var node in graph.Nodes)
        {
            var rect=NodeRect(node);
            var c=node.Kind.Equals("multiplexor",StringComparison.OrdinalIgnoreCase)?BuildMux(node,rect):BuildField(node);
            Place(c,rect.X,rect.Y,rect.Width,rect.Height);
            if(node.Kind.Equals("variedsource",StringComparison.OrdinalIgnoreCase))
            {
                var (name,p,_)=Binding(node);if(p is null)continue;
                var key=p.Label.Split(' ',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??"";
                bool inside=InternalSource(node);
                bool crystal=name.Equals("HSE_VALUE",StringComparison.OrdinalIgnoreCase)||name.Equals("LSE_VALUE",StringComparison.OrdinalIgnoreCase);
                string caption=inside?key:crystal?"Input frequency":p.Label;
                Caption(caption,rect.X,rect.Y-19,115,25,Ink);
                string unit=p.Unit,range=unit;
                if(Number(p.Minimum,out var low)&&Number(p.Maximum,out var high)&&high>low)
                    range=Format(low/Scale(p))+"–"+Format(high/Scale(p))+" "+unit;
                Caption(range,rect.X+2,rect.Y+25,95,20,SourceFill);
                var stateKey=key+"State";var state=Raw(stateKey)??FindParameter(stateKey)?.DefaultValue;
                if(!inside&&state is not null)
                {
                    var nameLabel=new TextBlock {Text=key,FontSize=12,Foreground=Ink,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                    var stateBox=new Border {Child=nameLabel,BorderThickness=new Thickness(1),BorderBrush=Edge,
                        Background=state.EndsWith("_OFF",StringComparison.OrdinalIgnoreCase)?Brush.Parse("#E5E6E8"):Brushes.White};
                    AutomationProperties.SetAutomationId(stateBox,Id(node)+"-source"); ToolTip.SetTip(stateBox,state);
                    Place(stateBox,rect.X+95,rect.Y,50,25);
                    if(state.EndsWith("_ON",StringComparison.OrdinalIgnoreCase)||state.Contains("BYPASS",StringComparison.OrdinalIgnoreCase))
                    {
                        Icon("inputPin.png",rect.X+55,rect.Y+1);
                        if(state.EndsWith("_ON",StringComparison.OrdinalIgnoreCase)) Icon("outputPin.png",rect.X+55,rect.Y+15);
                    }
                }
            }
        }
        foreach(var label in graph.Labels??[])
        {
            if(string.IsNullOrWhiteSpace(label.Text))continue;
            var labelInk=!IsAvailable(label.Enable)?Edge:label.Kind.Contains("constraint",StringComparison.OrdinalIgnoreCase)?SourceFill:Ink;
            string caption=label.Text.Replace("AHB bus, core, memory and DMA (MHz)","AHB bus, core,\nmemory and DMA (MHz)",StringComparison.Ordinal);
            Caption(caption,label.X-188,label.Y-(FourPixelVariant?144:140),Math.Max(45,caption.Length*6.0+4),20,labelInk,
                label.Kind.Contains("muxLabel",StringComparison.OrdinalIgnoreCase)||label.Kind.Contains("SpecialInfo",StringComparison.OrdinalIgnoreCase));
        }
        foreach(var button in graph.Buttons??[])
        {
            var parameter=FindParameter(button.Parameter);
            var current=Raw(button.Parameter)??parameter?.DefaultValue;
            var check=new CheckBox {Content=button.Text,FontSize=11,Padding=new Thickness(0),MinHeight=0,MinWidth=0,IsChecked=Truth(current)};
            AutomationProperties.SetAutomationId(check,"stm32-clock-check-"+button.Id);
            var yes=parameter?.Choices.FirstOrDefault(c=>Truth(c.Value))?.Value;
            var no=parameter?.Choices.FirstOrDefault(c=>IsFalse(c.Value))?.Value;
            bool boolean=Truth(current)||IsFalse(current)||parameter?.Type.Equals("boolean",StringComparison.OrdinalIgnoreCase)==true;
            bool securityLock=graph.Nodes.Any(n=>n.LockParameter.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                .Contains(button.Parameter,StringComparer.OrdinalIgnoreCase));
            check.IsEnabled=!securityLock&&parameter is not null&&(boolean||(yes is not null&&no is not null));
            if(securityLock)ToolTip.SetTip(check,"原厂安全锁字段不通过普通时钟配置修改。");
            check.Click += (_,_)=> { if(parameter is not null){var edited=check.IsChecked;check.IsChecked=Truth(current);Apply(parameter.Name,edited==true?(yes??"true"):(no??"false"),"stm32-clock-check-"+button.Id);} };
            if(check.IsEnabled)TrackEditable(check);
            Place(check,button.X-190,button.Y-137,Math.Max(80,button.Text.Length*7+24),21);
        }
        if(!hasBase)
        {
            var info=new TextBlock {Text=graph.MissingReason??"未找到本机该型号的官方底图。下方仅显示 XML 控件，不补画推测连线。",Foreground=Ui.Muted};
            Place(info,4,Math.Max(4,height+8),600,22);
        }
        canvas.Width=Math.Max(1,width); canvas.Height=Math.Max(1,height);
    }

    private static bool Truth(string? value)=>value is not null && (value=="1"||value.Equals("true",StringComparison.OrdinalIgnoreCase)||value.Equals("ENABLE",StringComparison.OrdinalIgnoreCase));
    private static bool IsFalse(string? value)=>value is not null && (value=="0"||value.Equals("false",StringComparison.OrdinalIgnoreCase)||value.Equals("DISABLE",StringComparison.OrdinalIgnoreCase));
    private void Apply(string parameter,string value,string? focusId)=>commit(new(Stm32OfficialActionKind.IpParameter,"RCC",parameter,value),focusId);
    private string? Raw(string key)=>Stm32ClockReadback.Raw(values,key);
    private Stm32OfficialParameter? FindParameter(string name)=>parameters.TryGetValue(name,out var p)?p:null;
    private (string Name,Stm32OfficialParameter? Parameter,string? Raw) Binding(Stm32OfficialClockNode node)
    {
        // Some MP2 graphs reference a true composite of multiple RCC parameters rather than one
        // numeric numerator. Without a verified raw binding, do not display a guessed quotient
        // or write one half of that expression as if it were the complete editor.
        var names=node.Parameter.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Where(SingleRawReference).Select(n=>n.Split('/')[0].Trim()).ToArray();
        foreach(var n in names) if(FindParameter(n) is {} known && Raw(n) is {} raw)return(n,known,raw);
        foreach(var n in names) if(Raw(n) is {} raw)return(n,null,raw);
        bool derived=node.Kind.Equals("output",StringComparison.OrdinalIgnoreCase)||
            node.Kind.Equals("activeoutput",StringComparison.OrdinalIgnoreCase);
        foreach(var n in names) if(FindParameter(n) is {} known)
            return(n,known,derived?null:known.DefaultValue);
        return(names.FirstOrDefault()??"",null,null);
    }
    private static bool SingleRawReference(string value)
    {
        var parts=value.Split('/');
        return parts.Length==1||parts.Length==2&&Number(parts[1],out var denominator)&&denominator>0;
    }
    private static double Scale(Stm32OfficialParameter? p)
    {
        if(p is null)return 1;
        string expression=(p.Display??"").Replace(" ","",StringComparison.Ordinal);
        if(expression.StartsWith("value/",StringComparison.OrdinalIgnoreCase)&&
           double.TryParse(expression[6..],NumberStyles.Float,CultureInfo.InvariantCulture,out var divisor)&&divisor>0)return divisor;
        return 1;
    }
    private bool ConfirmedCondition(string expression)
    {
        // Prefer an active official profile variant only when the IOC establishes
        // its condition. Device capability by itself never means an oscillator is on.
        var key=expression.Trim().Trim('(',')');
        string? exact=Raw(key);
        if(exact is not null)return Truth(exact);
        foreach(var osc in new[]{"HSE","LSE"})
        {
            var state=Raw(osc+"State");
            if(state is null)continue;
            if(key.Equals(osc+"Bypass",StringComparison.OrdinalIgnoreCase))return state.Contains("BYPASS",StringComparison.OrdinalIgnoreCase);
            if(key.Equals(osc+"Oscillator",StringComparison.OrdinalIgnoreCase))return state.Equals("RCC_"+osc+"_ON",StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }
    private bool IsAvailable(string enable)
    {
        var names=enable.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        return names.Length==0||names.Any(n=>!IsFalse(Raw(n)??FindParameter(n)?.DefaultValue));
    }
    private static bool Number(string? text,out double value)=>double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out value)&&double.IsFinite(value);
    private static string Format(double v)=>v.ToString("0.#########",CultureInfo.InvariantCulture);
    private static string CurrentText(Stm32OfficialParameter? p,string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return "—";
        var choice=p?.Choices.FirstOrDefault(c=>string.Equals(c.Value,raw,StringComparison.OrdinalIgnoreCase));
        if(choice is not null&&!string.IsNullOrWhiteSpace(choice.Label))return choice.Label;
        return Number(raw,out var n)?Format(n/Scale(p)):raw;
    }
    private static string Id(Stm32OfficialClockNode n)=>"stm32-clock-"+n.Id;

    private Control BuildField(Stm32OfficialClockNode node)
    {
        var (name,p,raw)=Binding(node);
        string kind=node.Kind.ToLowerInvariant(), displayed=CurrentText(p,raw);
        bool available=IsAvailable(node.Enable);
        bool locked=Stm32ClockReadback.IsEditLocked(node,values,parameterDefinitions,confirmedSnapshot,out var lockReason)||
            (kind=="activeoutput"&&Stm32ClockReadback.IsTargetLocked(graph,node,values,parameterDefinitions,confirmedSnapshot,out lockReason));
        var unresolved=Unresolved(node);
        if(unresolved){
            locked=true;lockReason="本地尚未独立算出此节点，当前只读。"+(raw==null?"":" 导入文件保存值："+raw+"（未重新计算）");
            displayed="—";available=false;
        }
        bool editable=!locked&&!Stm32ClockReadback.HasUnverifiedCompositeWrite(node,name)&&available&&p is not null&&kind!="fixedsource"&&kind!="output"&&!(Number(p.Minimum,out var mn)&&Number(p.Maximum,out var mx)&&mn==mx);
        bool numeric=p is not null && (p.Type.Contains("int",StringComparison.OrdinalIgnoreCase)||p.Type.Equals("float",StringComparison.OrdinalIgnoreCase)||
            p.Type.Equals("double",StringComparison.OrdinalIgnoreCase)||Number(raw,out _));
        var tooltip=node.Id+(p is null?"":" · "+p.Label)+"\nRCC."+name+
            (p is not null&&!string.IsNullOrWhiteSpace(p.Unit)?" ("+p.Unit+")":"")+
            (editable?"\n点击修改并按回车；在可调输出框中输入目标频率会逆向匹配时钟源和分频。Esc 取消。":"\n固定值或派生结果。")+(raw is null?"\n未读取到此值，不显示推测频率。":Raw(name) is null?"\n官方参数默认值（不是当前派生快照）。":"\n当前工程保存的时钟值。");
        if(locked)tooltip+="\n"+lockReason;
        var reference=node.Parameter.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(r=>r.StartsWith(name+"/",StringComparison.OrdinalIgnoreCase));
        if(reference is not null&&Number(reference.Split('/').LastOrDefault(),out var denominator)&&denominator>0&&raw is not null)
            tooltip+="\n原厂分数引用："+raw+" / "+Format(denominator);
        if(Stm32ClockReadback.HasUnverifiedCompositeWrite(node,name))
            tooltip+="\n此特殊复合/宽分数字段只读原厂分子，完整写入规则未经验证。";
        if(name.Length==0&&node.Parameter.Length>0)
            tooltip+="\n原厂复合参数绑定尚未确认，仅只读显示，不猜测或部分写入。";
        Control field;
        if(editable && p!.Choices.Count>0)
        {
            var menu = new ContextMenu();
            var options = new List<MenuItem>();
            foreach(var choice in p.Choices.DistinctBy(c=>c.Value))
            {
                var captured=choice;
                var item = new MenuItem { Header=string.IsNullOrWhiteSpace(choice.Label)?choice.Value:choice.Label,
                    ToggleType=MenuItemToggleType.Radio, IsChecked=string.Equals(raw,choice.Value,StringComparison.OrdinalIgnoreCase) };
                AutomationProperties.SetAutomationId(item,Id(node)+"-choice-"+choice.Value);
                item.Click+=(_,_)=>{if(!string.Equals(captured.Value,raw,StringComparison.OrdinalIgnoreCase))
                    {
                        if((kind=="devisor"||kind=="multiplicator")&&Number(captured.Label,out var divisor))
                            commit(new(Stm32OfficialActionKind.Clock,name,name,Format(divisor),captured.Value),Id(node));
                        else Apply(name,captured.Value,Id(node));
                    }};
                options.Add(item);
            }
            menu.ItemsSource=options;
            var button=new Button { Content=displayed, MinWidth=0,MinHeight=0,Padding=new Thickness(0),
                HorizontalContentAlignment=HorizontalAlignment.Center, CornerRadius=new CornerRadius(0),
                BorderThickness=new Thickness(1),BorderBrush=Edge, Background=Brushes.White, Foreground=Ink,FontSize=13,
                ContextMenu=menu };
            button.Click+=(_,_)=>menu.Open(button); field=button;TrackEditable(button);
        }
        else
        {
            var box=new TextBox { Text=displayed, IsReadOnly=!editable||!numeric, MinWidth=0,MinHeight=0,
                Padding=new Thickness(1,0), CornerRadius=new CornerRadius(0),BorderThickness=new Thickness(1),
                BorderBrush=Edge, FontSize=14, Foreground=Ink, FontFamily=new("Arial, Microsoft YaHei UI"),
                VerticalContentAlignment=VerticalAlignment.Center, HorizontalContentAlignment=HorizontalAlignment.Center,
                TextAlignment=TextAlignment.Center, Background=!available?Brush.Parse("#E3E4E5"):kind.Contains("source",StringComparison.OrdinalIgnoreCase)?SourceFill:Brushes.White };
            if(!box.IsReadOnly&&p is not null)
            {
                TrackEditable(box);bool consumed=false;
                void Accept(bool restoreFocus)
                {
                    if(released||consumed)return;
                    var txt=(box.Text??"").Trim();
                    if(txt==displayed)return;
                    if(!Number(txt,out var entered)&&(!double.TryParse(txt,NumberStyles.Float,CultureInfo.CurrentCulture,out entered)||!double.IsFinite(entered)))
                    {status(node.Id+"：请输入有效数字。");box.Text=displayed;return;}
                    double actual; string encoded;
                    if(p.Type.Contains("int",StringComparison.OrdinalIgnoreCase))
                    {
                        if(!Stm32RccIntegerInput.TryIntegerRaw(txt,p.Display,CultureInfo.CurrentCulture,out var exact))
                        {status(node.Id+"：数值不在官方 RCC 参数允许的范围内。");box.Text=displayed;return;}
                        actual=(double)exact; encoded=exact.ToString("0",CultureInfo.InvariantCulture);
                    }
                    else {actual=entered*Scale(p); encoded=Format(actual);}
                    if(!double.IsFinite(actual)||(kind=="activeoutput"&&actual<=0)||
                        (Number(p.Minimum,out var min)&&actual<min)||(Number(p.Maximum,out var max)&&actual>max))
                    {status(node.Id+"：数值不在官方 RCC 参数允许的范围内。");box.Text=displayed;return;}
                    if(Number(raw,out var old)&&actual.Equals(old)){box.Text=displayed;return;}
                    consumed=true;
                    box.Text=displayed; // old confirmed value stays visible until a new complete snapshot arrives
                    string? focusId=restoreFocus?Id(node):null;
                    if(kind=="activeoutput")resolve(node,name,actual,focusId);
                    else if(kind is "devisor" or "multiplicator" or "multiplicatorfrac" or "fractional")
                        commit(new(Stm32OfficialActionKind.Clock,name,name,encoded,encoded),focusId);
                    else Apply(name,encoded,focusId);
                }
                box.GotFocus+=(_,_)=>box.SelectAll();
                box.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){Accept(true);e.Handled=true;}else if(e.Key==Key.Escape){box.Text=displayed;box.SelectAll();e.Handled=true;}};
                box.LostFocus+=(_,_)=>Accept(false);
            }
            field=box;
        }
        if(!available&&!locked)
        {
            var osc=name.Equals("HSE_VALUE",StringComparison.OrdinalIgnoreCase)?"HSE":name.Equals("LSE_VALUE",StringComparison.OrdinalIgnoreCase)?"LSE":null;
            string hint=osc is null?"需先满足本机 CubeMX 条件："+node.Enable+"。可在「引脚与配置」启用对应外设。":
                $"当前 RCC 的 {osc} 未启用。点此框选择外部晶振或外部时钟源，校验通过后再改频率。";
            tooltip+="\n"+hint;
            var supported=osc is null?Array.Empty<string>():new[]{osc+"-External-Oscillator",osc+"-External-Clock-Source"}.Where(rccModes.Contains).ToArray();
            ContextMenu? menu=null;
            if(supported.Length>0)
            {
                menu=new ContextMenu();
                menu.ItemsSource=supported.Select(mode=>
                {
                    var item=new MenuItem {Header=mode.EndsWith("Oscillator",StringComparison.Ordinal)?"启用 "+osc+" 外部晶体/陶瓷谐振器":"启用 "+osc+" 外部时钟旁路（有源输入）"};
                    AutomationProperties.SetAutomationId(item,Id(node)+"-enable-"+mode);
                    item.Click+=(_,_)=>commit(new(Stm32OfficialActionKind.Mode,"RCC",mode),Id(node));return item;
                }).ToArray();
                field.ContextMenu=menu;TrackEditable(field);
            }
            field.AddHandler(PointerPressedEvent,(_,e)=>
            {
                if(!e.GetCurrentPoint(field).Properties.IsLeftButtonPressed)return;
                status(hint);
                if(menu is not null){menu.Open(field);e.Handled=true;}
            },Avalonia.Interactivity.RoutingStrategies.Tunnel,handledEventsToo:true);
            AutomationProperties.SetHelpText(field,hint);
        }
        field.Tag=node.Id; AutomationProperties.SetAutomationId(field,Id(node));
        AutomationProperties.SetName(field,"STM32CubeMX 时钟节点 "+node.Id);ToolTip.SetTip(field,tooltip+(available?"":"\n启用此分支所需的 RCC 条件："+node.Enable));
        return field;
    }

    private Control BuildMux(Stm32OfficialClockNode node,Rect rect)
    {
        var host=new Canvas {Background=Brushes.Transparent,Tag=node.Id};AutomationProperties.SetAutomationId(host,Id(node));
        var (name,p,raw)=Binding(node); var inputs=node.Inputs.Where(i=>!string.IsNullOrWhiteSpace(i.From)).ToArray();
        bool locked=Stm32ClockReadback.IsEditLocked(node,values,parameterDefinitions,confirmedSnapshot,out var lockReason);
        if(Unresolved(node)){locked=true;lockReason="本地未能确认此选择器的当前路径，只读。";raw=null;}
        for(int i=0;i<inputs.Length;i++)
        {
            var input=inputs[i];var match=p?.Choices.FirstOrDefault(c=>string.Equals(c.Label,input.Signal,StringComparison.OrdinalIgnoreCase));
            string mapped=string.IsNullOrEmpty(input.RefValue)?match?.Value??"":input.RefValue;
            int inputIndex=i;
            bool chosen=mapped.Length>0&&string.Equals(mapped,raw,StringComparison.OrdinalIgnoreCase);
            var ring=new Ellipse {Width=11,Height=11,Stroke=Edge,StrokeThickness=1.2,Fill=chosen?Ink:Brushes.White,IsHitTestVisible=false};
            var b=new Button { MinWidth=0,MinHeight=0,Width=17,Height=17,Padding=new Thickness(0),BorderThickness=new Thickness(0),
                Background=Brushes.Transparent,CornerRadius=new CornerRadius(0),HorizontalContentAlignment=HorizontalAlignment.Center,
                VerticalContentAlignment=VerticalAlignment.Center,Content=ring,IsEnabled=!locked&&inputs.Length>1 };
            AutomationProperties.SetAutomationId(b,Id(node)+"-"+input.Signal);AutomationProperties.SetName(b,node.Id+" / "+input.Signal);
            ToolTip.SetTip(b,input.Signal+" ← "+input.From+(locked?"\n"+lockReason:""));
            b.Click+=(_,_)=>{ if(!locked&&!chosen)commit(new(Stm32OfficialActionKind.Clock,node.Id,name,inputIndex.ToString(CultureInfo.InvariantCulture),mapped),Id(node)+"-"+input.Signal); };
            Canvas.SetTop(b,inputs.Length<=1?(rect.Height-17)/2:(rect.Height-17)*i/(inputs.Length-1));
            host.Children.Add(b);if(b.IsEnabled)TrackEditable(b);
        }
        return host;
    }

    private bool InternalSource(Stm32OfficialClockNode node)=>Truth(Raw(node.Id+"isInternal")??FindParameter(node.Id+"isInternal")?.DefaultValue);
    private Rect NodeRect(Stm32OfficialClockNode node)
    {
        int count=node.Inputs.Count(i=>!string.IsNullOrWhiteSpace(i.From));
        if(node.Id.Equals("CortexPrescaler",StringComparison.OrdinalIgnoreCase))return new(node.X-190,node.Y-136,55,20);
        var bounds=node.Kind.ToLowerInvariant() switch
        {
            "multiplexor"=>new(node.X-(count>=4?192:count==3?189:190),node.Y-(count==2?135:count is 3 or 4 or 6?138:137),17,
                count switch{<=1=>17,2=>50,3 or 4=>90,5=>120,6=>140,7=>170,8=>190,9=>213,_=>24*count}),
            "fixedsource"=>new(node.X-190,node.Y-136,55,25),
            "variedsource"=>new Rect(node.X-190+(InternalSource(node)?95:0),node.Y-135,55,27),
            "devisor" or "multiplicator" or "multiplicatorfrac"=>new(node.X-190,node.Y-136,34,24),
            "distinctvalssource" or "pixelclocksource"=>new(node.X-190,node.Y-136,70,25),
            "xbar"=>new(node.X-190,node.Y-136,140,25),
            "fractional"=>new Rect(node.X-190,node.Y-135,node.Parameter.Split('/').LastOrDefault() is {} div && int.TryParse(div,out var den)&&den>9999?60:30,25),
            _=>new Rect(node.X-190,node.Y-136,60,24)
        };
        return FourPixelVariant&&!node.Kind.Equals("multiplexor",StringComparison.OrdinalIgnoreCase)?
            new Rect(bounds.X,bounds.Y-4,bounds.Width,bounds.Height):bounds;
    }
}
