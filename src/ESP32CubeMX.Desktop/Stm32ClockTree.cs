using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

/// <summary>
/// The interactive STM32F407 clock tree. Every frequency/divider is an input field
/// and every clock path is visible at once, following the STM32CubeMX clock-tree layout.
/// </summary>
internal sealed class Stm32ClockTree : UserControl
{
    private const double W=1200,H=636;
    private readonly Stm32ProjectConfig project;
    private readonly Action<Stm32ClockConfig> commit;
    private readonly TextBlock localError = new(){Text="",Foreground=Brush.Parse("#A32B3C"),FontSize=12,TextWrapping=TextWrapping.Wrap};

    public Stm32ClockTree(Stm32ProjectConfig project,Action<Stm32ClockConfig> commit)
    {
        this.project=project;this.commit=commit;
        var cfg=project.Clock;var clock=Stm32Clock.Calculate(cfg);
        var canvas=new Canvas{Width=W,Height=H,Background=Brush.Parse("#F7FAFC")};
        canvas.Children.Add(new Stm32ClockConnections(cfg,clock));
        string F(double v)=>v.ToString("0.###",CultureInfo.InvariantCulture);
        TextBox Box(double value,double width=48)=>new(){Text=F(value),Width=width,MinHeight=26,FontSize=12,Padding=new Thickness(4,2),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center};
        var hse=Box(cfg.HseMHz,56);var m=Box(cfg.PllM);var n=Box(cfg.PllN);var p=Box(cfg.PllP);var q=Box(cfg.PllQ);
        var ahb=Box(cfg.AhbDiv);var apb1=Box(cfg.Apb1Div);var apb2=Box(cfg.Apb2Div);var adc=Box(cfg.AdcPrescaler);var rtcDiv=Box(cfg.RtcHseDivider);
        var pllHsi=new RadioButton{Content="HSI",GroupName="stm32pllsource",IsChecked=cfg.PllSource=="HSI",FontSize=12};
        var pllHse=new RadioButton{Content="HSE",GroupName="stm32pllsource",IsChecked=cfg.PllSource!="HSI",FontSize=12};
        var sysHsi=new RadioButton{Content="HSI",GroupName="stm32systemclock",IsChecked=cfg.Source=="HSI",FontSize=12};
        var sysHse=new RadioButton{Content="HSE",GroupName="stm32systemclock",IsChecked=cfg.Source=="HSE",FontSize=12};
        var sysPll=new RadioButton{Content="PLLCLK",GroupName="stm32systemclock",IsChecked=cfg.Source is not ("HSI" or "HSE"),FontSize=12};
        var rtcNone=new RadioButton{Content="关闭",GroupName="stm32rtcsource",IsChecked=cfg.RtcSource is not ("LSI" or "LSE" or "HSE"),FontSize=12};
        var rtcLsi=new RadioButton{Content="LSI",GroupName="stm32rtcsource",IsChecked=cfg.RtcSource=="LSI",FontSize=12};
        var rtcLse=new RadioButton{Content="LSE",GroupName="stm32rtcsource",IsChecked=cfg.RtcSource=="LSE",FontSize=12};
        var rtcHse=new RadioButton{Content="HSE÷",GroupName="stm32rtcsource",IsChecked=cfg.RtcSource=="HSE",FontSize=12};

        TextBlock Label(string text,double size=12,bool bold=false,IBrush? color=null)=>new(){Text=text,FontSize=size,FontWeight=bold?FontWeight.SemiBold:FontWeight.Normal,Foreground=color??Ui.Ink,VerticalAlignment=VerticalAlignment.Center};
        TextBlock Hint(string text)=>new(){Text=text,FontSize=10.5,Foreground=Ui.Muted,TextWrapping=TextWrapping.Wrap};
        StackPanel Row(params Control[] kids){var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4};foreach(var kid in kids)row.Children.Add(kid);return row;}
        StackPanel Line(string label,Control input,string suffix="")=>Row(Label(label),input,suffix.Length>0?Label(suffix,12,false,Ui.Muted):new Border());
        Border Card(double x,double y,double width,double? height,string? title,params Control[] content)
        {
            var stack=new StackPanel{Spacing=3};
            if(title is not null)stack.Children.Add(Label(title,12.5,true,Ui.Accent));
            foreach(var c in content)stack.Children.Add(c);
            var card=new Border{Width=width,Height=height??double.NaN,Background=Brush.Parse("#ECF6FB"),BorderBrush=Brush.Parse("#9FBFCE"),BorderThickness=new Thickness(1.2),CornerRadius=new CornerRadius(5),Padding=new Thickness(9,6),Child=stack};
            Canvas.SetLeft(card,x);Canvas.SetTop(card,y);canvas.Children.Add(card);return card;
        }
        string Rate(double hz)=>clock.Rate(hz);
        string RtcRate()=>Stm32Clock.RtcHz(cfg) is double r?clock.Rate(r):"未选择";
        double adcHz=clock.Apb2Hz/Math.Max(1,cfg.AdcPrescaler);

        // ----- high-speed oscillators -----
        Card(12,26,194,54,"HSI RC",Label("16 MHz",19,true,Ui.Ink),Hint("内部 RC 振荡器 · 固定频率"));
        Card(12,94,194,96,"HSE 外部晶振",Line("输入",hse,"MHz"),Hint("4–26 MHz · 填 8 或 25 等数值"));
        Card(12,422,194,58,"LSE 外部晶振",Label("32.768 kHz",17,true),Hint("低速外部晶振 · RTC 可用"));
        Card(12,492,194,58,"LSI RC",Label("32 kHz",17,true),Hint("低功耗内部 RC · IWDG 可用"));

        // ----- PLL input and PLL -----
        Card(246,26,245,82,"PLL Source Mux",Row(Label("输入源",12,false,Ui.Muted),pllHsi,pllHse),Hint("PLL 输入必须为 1–2 MHz（由 PLLM 分频后得到）"));
        var pllCard=Card(246,122,245,218,"PLL",Row(Label("PLLM ÷"),m,Label("PLLN ×"),n),Row(Label("PLLP ÷"),p,Label("PLLQ ÷"),q),
            Label($"VCO 输入 {(clock.PllInputHz>0?Rate(clock.PllInputHz):"—")}  ·  VCO 输出 {(clock.VcoHz>0?Rate(clock.VcoHz):"—")}",11.5,true),
            Hint($"PLLCLK {Rate(clock.PllOutputHz)} → SYSCLK MUX"),Hint($"PLLQCLK {Rate(clock.PllQHz)} → PLL48CLK / USB / SDIO / RNG"));
        Card(246,352,245,58,"IWDG 独立看门狗",Label("32 kHz · 直接来自 LSI",14,true));

        // ----- SYSCLK and high-speed outputs -----
        Card(530,26,214,128,"System Clock Mux",Row(sysHsi,sysHse,sysPll),Label($"SYSCLK  {Rate(clock.SysClkHz)}",19,true),Hint("来源："+clock.SourceLabel));
        Card(530,170,214,76,"PLL48CLK",Label(Rate(clock.PllQHz),17,true),Hint("USB OTG FS / SDIO / RNG · VCO ÷ PLLQ"));
        var ahbCard=Card(784,26,190,112,"AHB Prescaler",Line("÷",ahb),Label($"HCLK / FCLK  {Rate(clock.HclkHz)}",15,true),Hint("Cortex-M4 内核、存储器、DMA · 最高 168 MHz"));
        // A small "core clock summary" block keeps the AHB output readable like CubeMX's output pins.
        Card(784,160,190,66,"内核 / 总线时钟",Label($"CPU {Rate(clock.HclkHz)}",13,true),Hint($"AHB ÷{cfg.AhbDiv} · Flash 等待 {clock.FlashWaitStates} 周期"));
        Card(530,262,214,92,"Flash 等待周期",Label($"{clock.FlashWaitStates} WS",18,true),Hint(clock.SysClkHz<=30_000_000?"≤30 MHz":"按 SYSCLK 自动选择 0–5 个等待周期"));
        // APB and peripheral branches
        Card(1004,22,185,116,"APB1 Prescaler",Line("÷",apb1),Label($"PCLK1  {Rate(clock.Apb1Hz)}",15,true),Hint($"TIMxCLK {Rate(clock.Apb1TimerHz)} · TIM2–7 / 12–14 · PCLK1 ≤42 MHz"));
        Card(1004,148,185,116,"APB2 Prescaler",Line("÷",apb2),Label($"PCLK2  {Rate(clock.Apb2Hz)}",15,true),Hint($"TIMxCLK {Rate(clock.Apb2TimerHz)} · TIM1 / 8–11 · PCLK2 ≤84 MHz"));
        Card(1004,274,185,96,"ADC 时钟",Line("÷",adc),Label($"ADCCLK {Rate(adcHz)}",15,true),Hint("ADC1/2/3 · 最多 36 MHz"));
        var rtcCard=Card(1004,382,185,178,"RTC 时钟源",new WrapPanel{Width=166,Children={rtcNone,rtcLsi,rtcLse,rtcHse}},
            Row(Label("HSE 分频 ÷"),rtcDiv,Label("(2–31)",11,false,Ui.Muted)),Label($"RTCCLK  {RtcRate()}",14,true),Hint("低速域：LSE 32.768 kHz / LSI 32 kHz / HSE÷2–31"));
        // Decorative input/output labels
        var note=new TextBlock{Text="可直接修改输入数值；改完后点击下方“应用时钟设置”。HSI/HSE/LSE/LSI 与各 PLL/总线/外设时钟的路径与分频关系均显示在同一张图上。",FontSize=11,Foreground=Ui.Muted,TextWrapping=TextWrapping.Wrap};
        Canvas.SetLeft(note,12);Canvas.SetTop(note,H-18);note.Width=W-24;canvas.Children.Add(note);

        void Apply()
        {
            localError.Text="";
            bool TryDouble(TextBox box,string label,out double value)
            {
                if(double.TryParse((box.Text??"").Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out value)||double.TryParse((box.Text??"").Trim(),NumberStyles.Float,CultureInfo.CurrentCulture,out value))return true;
                localError.Text=label+" 必须是数字。";return false;
            }
            bool TryInt(TextBox box,string label,out int value)
            {
                if(int.TryParse((box.Text??"").Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out value))return true;
                localError.Text=label+" 必须填写整数。";return false;
            }
            if(!TryDouble(hse,"HSE 输入频率",out double hseValue)||!TryInt(m,"PLLM",out int im)||!TryInt(n,"PLLN",out int inn)||!TryInt(p,"PLLP",out int ip)||!TryInt(q,"PLLQ",out int iq)||
               !TryInt(ahb,"AHB 预分频",out int ia)||!TryInt(apb1,"APB1 预分频",out int i1)||!TryInt(apb2,"APB2 预分频",out int i2)||!TryInt(adc,"ADC 预分频",out int iadc)||!TryInt(rtcDiv,"RTC HSE 分频",out int ird))
                return;
            var next=new Stm32ClockConfig
            {
                HseMHz=hseValue,Source=sysHsi.IsChecked==true?"HSI":sysHse.IsChecked==true?"HSE":"PLL",
                PllSource=pllHsi.IsChecked==true?"HSI":"HSE",PllM=im,PllN=inn,PllP=ip,PllQ=iq,
                AhbDiv=ia,Apb1Div=i1,Apb2Div=i2,AdcPrescaler=iadc,
                RtcSource=rtcLsi.IsChecked==true?"LSI":rtcLse.IsChecked==true?"LSE":rtcHse.IsChecked==true?"HSE":"None",RtcHseDivider=ird
            };
            commit(next);
        }
        var apply=ActionButton("应用时钟设置（回车）",Apply);var defaults=ActionButton("填入 F407 常用 168 MHz 配置",()=>commit(Stm32Clock.Preset("HSE",8,168)));
        var buttons=new WrapPanel{Margin=new Thickness(0,8,0,0)};buttons.Children.Add(apply);buttons.Children.Add(defaults);
        var root=new StackPanel{Spacing=4};
        root.Children.Add(new ScrollViewer{Content=canvas,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled});
        root.Children.Add(buttons);root.Children.Add(localError);
        Content=root;
        foreach(var box in new[]{hse,m,n,p,q,ahb,apb1,apb2,adc,rtcDiv})
            box.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){Apply();e.Handled=true;}};
    }

    private Button ActionButton(string label,Action action)
    {
        var button=new Button{Content=label,Padding=new Thickness(11,6),CornerRadius=new CornerRadius(7),Background=Ui.Panel,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),Foreground=Ui.Ink,FontSize=12.5,Margin=new Thickness(0,0,7,0)};
        button.Click+=(_,_)=>action();return button;
    }
}

/// <summary>Draws the clock-path connections behind the editable STM32 clock-tree nodes.</summary>
internal sealed class Stm32ClockConnections : Control
{
    private readonly Stm32ClockConfig cfg;
    private readonly Stm32ClockResult clock;
    public Stm32ClockConnections(Stm32ClockConfig cfg,Stm32ClockResult clock){this.cfg=cfg;this.clock=clock;}

    public override void Render(DrawingContext dc)
    {
        base.Render(dc);
        var pen=new Pen(Brush.Parse("#80ABBD"),1.2);var penDim=new Pen(Brush.Parse("#C2D2DA"),1.1);
        void Seg(params Point[] pts){for(int i=1;i<pts.Length;i++)dc.DrawLine(pen,pts[i-1],pts[i]);}
        void Dot(double x,double y){dc.DrawEllipse(Brush.Parse("#6D9EB2"),null,new Point(x,y),2,2);}
        // Oscillators into the PLL source selector.
        Seg(new Point(206,55),new Point(227,55),new Point(227,67),new Point(246,67));Dot(206,55);
        Seg(new Point(206,140),new Point(227,140),new Point(227,67),new Point(246,67));
        // PLL source selector -> PLL block.
        Seg(new Point(368,108),new Point(368,122));Dot(368,122);
        // PLLCLK -> SYSCLK mux; PLLQ -> PLL48CLK.
        Seg(new Point(491,200),new Point(510,200),new Point(510,75),new Point(530,75));Dot(530,75);
        // SYSCLK mux -> AHB prescaler.
        Seg(new Point(744,80),new Point(784,80));Dot(784,80);
        // HCLK distribution to APB1 / APB2 and the core.
        Seg(new Point(974,76),new Point(990,76),new Point(990,58),new Point(1004,58));Dot(1004,58);
        Seg(new Point(990,76),new Point(990,190),new Point(1004,190));Dot(1004,190);
        // PLLQ -> PLL48CLK.
        Seg(new Point(491,267),new Point(511,267),new Point(511,208),new Point(530,208));
        // LSI -> IWDG; LSE/LSI -> RTC source selector (schematic low-speed wires).
        Seg(new Point(206,521),new Point(235,521),new Point(235,380),new Point(246,380));
        Seg(new Point(206,451),new Point(232,451),new Point(232,560),new Point(1196,560),new Point(1196,490),new Point(1189,490));
        Seg(new Point(206,521),new Point(232,521),new Point(232,560));
        Seg(new Point(1004,400),new Point(994,400),new Point(994,578),new Point(206,578));
        Seg(new Point(1004,430),new Point(994,430));
    }
}
