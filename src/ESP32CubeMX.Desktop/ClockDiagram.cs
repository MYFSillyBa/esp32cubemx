using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ESP32CubeMX.Core;
using System.Globalization;

namespace ESP32CubeMX.Desktop;

internal sealed class ClockDiagram : Control
{
    private readonly ProjectConfig project;
    public ClockDiagram(ProjectConfig project)
    {
        this.project=project;
        MinHeight=360;
        ClipToBounds=true;
    }

    public override void Render(DrawingContext dc)
    {
        var soc=HardwareDatabase.Get(project.Target);
        var sources=soc.ClockSources.Where(s=>s.StartsWith("XTAL")||s.StartsWith("RC_")||s.Contains("PLL")).ToArray();
        var others=soc.ClockSources.Except(sources).Where(s=>s is not ("INVALID" or "MAX")).ToArray();
        var active=ConfigValidator.EffectivePeripherals(project).Where(p=>p.Kind is "UART" or "SPI" or "I2C" or "I2S" or "LEDC" or "GPTimer" or "MCPWM" or "RMTTX" or "RMTRX").Take(8).ToArray();
        double width=Bounds.Width;
        if(width<100)return;
        dc.DrawRectangle(Ui.Subtle,null,new Rect(Bounds.Size),6,6);
        double col=(width-64)/3, nodeWidth=col-30;
        double x0=16,x1=x0+col+8,x2=x1+col+8;
        Text("时钟源",x0,15,Ui.Muted,12);Text("系统与总线",x1,15,Ui.Muted,12);Text("外设时钟",x2,15,Ui.Muted,12);
        Rect Node(string title,string description,double x,double y,double h=48,bool active=false)
        {
            var rect=new Rect(x,y,nodeWidth,h);
            dc.DrawRectangle(Ui.Panel,new Pen(active?Ui.Accent:Ui.Edge,active?1.5:1),rect,5,5);
            Text(title,x+10,y+7,active?Ui.Accent:Ui.Ink,13,true);
            Text(description,x+10,y+25,Ui.Muted,11);
            return rect;
        }
        void Link(Rect a,Rect b)
        {
            var pen=new Pen(Ui.Edge,1.25);
            var p=new Point(a.Right,a.Center.Y);var q=new Point(b.Left,b.Center.Y);double middle=(p.X+q.X)/2;
            dc.DrawLine(pen,p,new Point(middle,p.Y));dc.DrawLine(pen,new Point(middle,p.Y),new Point(middle,q.Y));dc.DrawLine(pen,new Point(middle,q.Y),q);
        }
        var cpu=Node("CPU",$"{project.CpuFrequencyMHz} MHz",x1,44,56,true);
        var system=Node("模块时钟管理","ESP-IDF 驱动自动选择",x1,120,56);
        var rtc=Node("RTC / LP","休眠和低速时钟",x1,198,56);
        // The database identifies the available source names. The SDK selects actual PLL paths and rates.
        double y=44;
        foreach(string source in sources.Take(5))
        {
            string label=source.Replace('_',' ');
            var node=Node(label,"硬件支持的时钟源",x0,y);
            if(source.Contains("32K")||source.Contains("SLOW"))Link(node,rtc);else Link(node,system);
            y+=54;
        }
        Node("其他时钟源",string.Join(" / ",others.Take(3)),x0,y,48);
        y=44;
        if(active.Length==0)Node("尚未启用外设","启用外设后显示参数",x2,y,56);
        foreach(var peripheral in active)
        {
            string rate=peripheral.Kind switch
            {
                "UART"=>$"{ConfigValidator.Number(peripheral,"BaudRate",115200)} baud",
                "I2C"=>$"{ConfigValidator.Number(peripheral,"SpeedHz",100000)} Hz",
                "SPI"=>$"{ConfigValidator.Number(peripheral,"ClockHz",1000000)} Hz",
                "I2S"=>$"{ConfigValidator.Number(peripheral,"SampleRate",44100)} Hz 采样",
                "LEDC" or "MCPWM"=>$"{ConfigValidator.Number(peripheral,"FrequencyHz",1000)} Hz PWM",
                _=>$"{ConfigValidator.Number(peripheral,"ResolutionHz",1000000)} Hz 计数"
            };
            Link(system,Node(peripheral.Instance,rate+(peripheral.ClockSource.Length>0?" · "+peripheral.ClockSource:""),x2,y));y+=54;
        }

        void Text(string text,double x,double y,IBrush color,double size,bool bold=false)
        {
            if(text.Length>43)text=text[..40]+"…";
            var formatted=new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI",weight:bold?FontWeight.SemiBold:FontWeight.Normal),size,color);
            dc.DrawText(formatted,new Point(x,y));
        }
    }
}
