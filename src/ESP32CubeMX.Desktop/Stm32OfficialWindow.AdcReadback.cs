using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    // An IOC list slot is NOT necessarily its hardware rank. Keep slot, group and
    // .Ext scope separate (a repeated rank or a missing field is not a default).
    private static readonly Regex AdcSlotKey = new(
        @"^(?<field>(?:Injected)?(?:Channel|Rank|SamplingTime))-(?<slot>[0-9]+)#Channel(?<group>Regular|Injected)Conversion(?<ext>\.Ext)?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static Control? AdcSequenceReadback(string instance, IReadOnlyDictionary<string,string> ioc)
    {
        var records = new Dictionary<(bool Injected, int Slot, bool Ext),Dictionary<string,string>>();
        string prefix=instance+".";
        foreach(var (key,value) in ioc)
        {
            if(!key.StartsWith(prefix,StringComparison.Ordinal))continue;
            var match=AdcSlotKey.Match(key[prefix.Length..]);
            if(!match.Success || !int.TryParse(match.Groups["slot"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out var slot))continue;
            bool injected=match.Groups["group"].Value=="Injected";
            string field=match.Groups["field"].Value;
            if(injected!=field.StartsWith("Injected",StringComparison.Ordinal))continue;
            var index=(injected,slot,match.Groups["ext"].Success);
            if(!records.TryGetValue(index,out var fields))records[index]=fields=new(StringComparer.Ordinal);
            fields[injected?field["Injected".Length..]:field]=value;
        }
        if(records.Count==0)return null;
        var panel=new StackPanel{Spacing=3};
        panel.Children.Add(Text("转换序列 · IOC 记录（只读）",true));
        panel.Children.Add(Text("按文件中的记录号分组。位次取自 Rank；未记录的字段不推算。"));
        var groups=records.OrderBy(x=>x.Key.Injected).ThenBy(x=>x.Key.Ext).ThenBy(x=>x.Key.Slot).ToArray();
        const int size=12;int page=0;
        var list=new StackPanel{Spacing=4};panel.Children.Add(list);
        var nav=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4,IsVisible=groups.Length>size};
        var previous=new Button{Content="上一页"};var next=new Button{Content="下一页"};var counter=Text("");
        nav.Children.Add(previous);nav.Children.Add(counter);nav.Children.Add(next);panel.Children.Add(nav);
        void Draw()
        {
            list.Children.Clear();
            foreach(var (index,values) in groups.Skip(page*size).Take(size))
            {
                var kind=index.Injected?"Injected":"Regular";
                string Field(string k)=>values.TryGetValue(k,out var v)?(v.Length==0?"（空）":v):"未记录";
                var title=Text($"{(index.Injected?"注入":"常规")} · 记录 {index.Slot}{(index.Ext?" (.Ext)":"")} · 位次 {Field("Rank")}",true);
                var channel=Text("通道："+Field("Channel"));var sampling=Text("采样时间："+Field("SamplingTime"));
                var cell=PinId(new StackPanel{Spacing=2},"Stm32AdcRecord-"+instance+"-"+kind+"-"+index.Slot+(index.Ext?"-Ext":""));
                cell.Children.Add(title);cell.Children.Add(channel);cell.Children.Add(sampling);
                list.Children.Add(new Border{Padding=new Thickness(6,4),Background=Ui.Subtle,Child=cell});
            }
            int pages=(groups.Length+size-1)/size;counter.Text=$"{page+1} / {pages}";
            previous.IsEnabled=page>0;next.IsEnabled=page+1<pages;
        }
        previous.Click+=(_,_)=>{if(page>0){page--;Draw();}};
        next.Click+=(_,_)=>{if((page+1)*size<groups.Length){page++;Draw();}};
        Draw();return panel;
    }
}
