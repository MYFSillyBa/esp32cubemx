using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

/// <summary>ESP32 clock tree: source → PLL / divider → CPU, buses and RTC clocks.</summary>
internal sealed class ClockDiagram : Control
{
    private const double NodeHeight=58, RowGap=14, PadX=14, PadTop=14, PadBottom=12;
    private static readonly string[] BaseSources=["XTAL","RC_FAST","RC_SLOW","XTAL32K","RC32K"];
    private static readonly string[] MainOutputs=["CPU","APB","AHB","SYS","MEM","RTC_SLOW","RTC_FAST"];
    private readonly ClockTreeModel model;

    public ClockDiagram(ClockTreeModel model)
    {
        this.model=model;
        MinHeight=250;
        ClipToBounds=true;
    }

    /// <summary>Height needed by the tallest column, so the diagram can live in a normal page scroll view.</summary>
    public static double SuggestedHeight(ClockTreeModel model)
    {
        var lanes=BuildLanes(model).Lanes;
        int rows=lanes.Count==0?1:lanes.Max(lane=>lane.Count);
        return Math.Max(270,PadTop+PadBottom+rows*NodeHeight+Math.Max(0,rows-1)*RowGap);
    }

    public override void Render(DrawingContext dc)
    {
        base.Render(dc);
        double width=Bounds.Width,height=Bounds.Height;
        if(width<1||height<1)return;
        dc.DrawRectangle(Brush.Parse("#F7FAFC"),null,new Rect(Bounds.Size),8,8);

        var layout=BuildLanes(model);
        if(layout.Nodes.Count==0)
        {
            DrawText(dc,"当前芯片没有可显示的时钟源资料。",new Point(18,20),width-36,Ui.Muted,13);
            return;
        }
        int lanes=layout.Lanes.Count;
        double gap=Math.Clamp(width*.032,24,46);
        double nodeWidth=Math.Max(104,(width-PadX*2-gap*Math.Max(0,lanes-1))/lanes);
        double startX=Math.Max(PadX,(width-PadX*2-(nodeWidth*lanes+gap*Math.Max(0,lanes-1)))/2);
        var boxes=new Dictionary<string,Rect>(StringComparer.Ordinal);
        for(int lane=0;lane<lanes;lane++)
        {
            var column=layout.Lanes[lane];
            if(column.Count==0)continue;
            double total=column.Count*NodeHeight+(column.Count-1)*RowGap;
            double y=Math.Max(PadTop,(height-PadBottom-total)/2);
            foreach(var node in column)
            {
                boxes[node.Name]=new Rect(startX+lane*(nodeWidth+gap),y,nodeWidth,NodeHeight);
                y+=NodeHeight+RowGap;
            }
        }

        // Links first so every node card sits cleanly above its incoming edge.
        foreach(var node in layout.Nodes)
        {
            if(string.IsNullOrEmpty(node.Parent)||!boxes.TryGetValue(node.Parent,out var from)||!boxes.TryGetValue(node.Name,out var to))continue;
            bool toOutput=MainOutputs.Contains(node.Name,StringComparer.Ordinal);
            var pen=new Pen(toOutput?Brush.Parse("#6D9EB2"):Brush.Parse("#A9B8CA"),toOutput?1.6:1.25);
            var a=new Point(from.Right,from.Center.Y);
            var b=new Point(to.Left,to.Center.Y);
            double middle=(a.X+b.X)/2;
            dc.DrawLine(pen,a,new Point(middle,a.Y));
            dc.DrawLine(pen,new Point(middle,a.Y),new Point(middle,b.Y));
            dc.DrawLine(pen,new Point(middle,b.Y),b);
            dc.DrawEllipse(toOutput?Ui.Accent:Brush.Parse("#92A8B9"),null,b,2.6,2.6);
        }

        foreach(var node in layout.Nodes)
        {
            var rect=boxes[node.Name];
            bool output=MainOutputs.Contains(node.Name,StringComparer.Ordinal);
            bool baseNode=string.IsNullOrEmpty(node.Parent);
            var fill=output?Brush.Parse("#E2F1F7"):baseNode?Brush.Parse("#F0F8FA"):Brush.Parse("#F4F1FA");
            var border=output?Brush.Parse("#77AFC4"):baseNode?Brush.Parse("#A8C7D4"):Brush.Parse("#C7B9DF");
            dc.DrawRectangle(fill,new Pen(border,node.Name=="CPU"?2.1:1.1),rect,7,7);
            if(node.Name=="CPU")dc.DrawRectangle(Ui.Accent,null,new Rect(rect.X+1,rect.Y+11,3,rect.Height-22),1.5,1.5);
            DrawText(dc,DisplayName(node.Name),new Point(rect.X+12,rect.Y+8),rect.Width-20,output?Ui.Accent:Ui.Ink,12.5,true);
            string relation=string.IsNullOrEmpty(node.Parent)?node.Relation:$"{node.Parent} {node.Relation}".Trim();
            string subtitle=(node.Rate+(relation.Length>0?"  ·  "+relation:"")).Trim();
            DrawText(dc,subtitle,new Point(rect.X+12,rect.Y+31),rect.Width-20,Ui.Muted,10.5);
        }
    }

    private static string DisplayName(string name)=>name switch
    {
        "CPU"=>"CPU 时钟","APB"=>"APB 总线","AHB"=>"AHB 总线","SYS"=>"SYS 总线","MEM"=>"MEM 时钟",
        "RTC_SLOW"=>"RTC 低速时钟","RTC_FAST"=>"RTC 快速时钟","PLL"=>"PLL 锁相环","XTAL"=>"XTAL 主晶振",
        "XTAL32K"=>"XTAL32K 副晶振","RC_FAST"=>"RC_FAST 内部高速","RC_SLOW"=>"RC_SLOW 内部低速",
        _=>name
    };

    private static (List<ClockNode> Nodes,Dictionary<string,int> Ranks,List<List<ClockNode>> Lanes) BuildLanes(ClockTreeModel model)
    {
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(string name in BaseSources.Concat(MainOutputs))
            if(model.Sources.ContainsKey(name))names.Add(name);
        foreach(var branch in model.Branches.Where(b=>b.Enabled&&b.SourceHz.HasValue))
            if(model.Sources.ContainsKey(branch.Source))names.Add(branch.Source);

        // Only follow parent links for clocks that are actually shown; this keeps unused PLL variants out of the main tree.
        var pending=new Queue<string>(names);
        while(pending.Count>0)
        {
            string name=pending.Dequeue();
            if(model.Sources.TryGetValue(name,out var node)&&!string.IsNullOrEmpty(node.Parent)
                &&model.Sources.ContainsKey(node.Parent)&&names.Add(node.Parent))
                pending.Enqueue(node.Parent);
        }
        var nodes=names.Select(n=>model.Sources[n]).ToArray();
        var map=nodes.ToDictionary(n=>n.Name,StringComparer.Ordinal);
        var ranks=new Dictionary<string,int>(StringComparer.Ordinal);
        int Rank(string name,int depth)
        {
            if(ranks.TryGetValue(name,out int known))return known;
            if(depth>16||!map.TryGetValue(name,out var node)||string.IsNullOrEmpty(node.Parent)||!map.ContainsKey(node.Parent))return ranks[name]=0;
            return ranks[name]=Rank(node.Parent,depth+1)+1;
        }
        foreach(var node in nodes)Rank(node.Name,0);
        int count=ranks.Values.DefaultIfEmpty(0).Max()+1;
        var lanes=Enumerable.Range(0,count).Select(_=>new List<ClockNode>()).ToArray();
        var baseOrder=BaseSources.Select((name,index)=>(name,index)).ToDictionary(x=>x.name,x=>x.index,StringComparer.Ordinal);
        foreach(int rank in Enumerable.Range(0,count).Order())
        {
            var lane=nodes.Where(n=>ranks[n.Name]==rank).ToList();
            if(rank==0)
                lane=lane.OrderBy(n=>baseOrder.GetValueOrDefault(n.Name,99)).ThenBy(n=>n.Name,StringComparer.Ordinal).ToList();
            else
            {
                var parentOrder=lanes[rank-1].Select((n,i)=>(n.Name,i)).ToDictionary(x=>x.Name,x=>x.i,StringComparer.Ordinal);
                lane=lane.OrderBy(n=>parentOrder.GetValueOrDefault(n.Parent,999)).ThenBy(n=>n.Name,StringComparer.Ordinal).ToList();
            }
            lanes[rank].AddRange(lane);
        }
        return (nodes.ToList(),ranks,lanes.ToList());
    }

    private static void DrawText(DrawingContext dc,string text,Point origin,double maxWidth,IBrush color,double size,bool bold=false)
    {
        if(maxWidth<4||text.Length==0)return;
        var typeface=new Typeface("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI",weight:bold?FontWeight.SemiBold:FontWeight.Normal);
        FormattedText Format(string value)=>new(value,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,typeface,size,color);
        var formatted=Format(text);
        if(formatted.Width>maxWidth)
        {
            for(int length=text.Length-1;length>0;length--)
            {
                var candidate=Format(text[..length]+"…");
                if(candidate.Width<=maxWidth){formatted=candidate;break;}
            }
        }
        dc.DrawText(formatted,origin);
    }
}
