using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

/// <summary>One searchable catalog, with distinct entry types and distinct authoring capabilities.
/// HAL2 entries can never reach the HAL1 CreateProject callback.</summary>
internal sealed class Stm32CatalogPicker : UserControl
{
    private static T Id<T>(T c,string id) where T:Control {AutomationProperties.SetAutomationId(c,id);return c;}
    internal static TextBlock Message(string text,bool title=false)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,
        Foreground=title?Ui.Ink:Ui.Muted,FontSize=title?16:12,FontWeight=title?FontWeight.SemiBold:FontWeight.Normal};
    internal static Border Card(Control child)=>new(){Background=Ui.Panel,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new(6),Padding=new Thickness(9),Child=child};
    internal static Stm32OfficialDevice DiagramDevice(Stm32Hal2DeviceEntry e,Stm32Hal2Pinout pinout)=>
        new(new(e.Id,e.ReferenceName,"HAL2_READ_ONLY","",e.Family,e.Line,pinout.PackageName),"",pinout.ToOfficialPins(),[],new Dictionary<string,string>());
    internal static string Source(object entry)=>entry is Stm32Hal2DeviceEntry?"HAL2 / CubeMX2":"HAL1 / CubeMX";
    private static string Family(object entry)=>entry is Stm32Hal2DeviceEntry h?h.Family:((Stm32DeviceEntry)entry).Family;
    private static string DeviceName(object entry)=>entry is Stm32Hal2DeviceEntry h?h.ReferenceName:((Stm32DeviceEntry)entry).ReferenceName;
    private static string Package(object entry)=>entry is Stm32Hal2DeviceEntry h?h.Package:((Stm32DeviceEntry)entry).Package;

    public Stm32CatalogPicker(Stm32OfficialDatabase? legacy,Stm32Hal2Catalog? hal2,
        Func<Stm32DeviceEntry,Task> createLegacy,Func<Stm32Hal2Catalog,Stm32Hal2DeviceEntry,Task> showHal2,string? hal2Error=null,Action<Stm32Hal2Catalog>? catalogChanged=null)
    {
        object[] ReadEntries()=>(legacy?.Entries.Cast<object>()??[]).Concat(hal2?.Entries.Cast<object>()??[])
            .OrderBy(DeviceName,StringComparer.OrdinalIgnoreCase).ThenBy(Source,StringComparer.Ordinal).ToArray();
        var all=ReadEntries();
        string[] Families()=>["全部系列",..all.Select(Family).Where(x=>x.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x)];
        var family=Id(new ComboBox{ItemsSource=Families(),SelectedIndex=0,MinWidth=165},"Stm32CatalogFamily");
        var search=Id(new TextBox{Watermark="搜索型号 / 封装 / 系列 / 订货号",MinWidth=220},"Stm32CatalogSearch");
        ListBox list=Id(new ListBox{ItemTemplate=new FuncDataTemplate<object>((item,_)=>new TextBlock{Text=item is null?"":$"{DeviceName(item)} · {Package(item)} · {Family(item)}",
                FontSize=12.5,Foreground=Ui.Ink,TextTrimming=TextTrimming.CharacterEllipsis})},"Stm32CatalogResults");
        var preview=Id(new ContentControl{Content=Message("选择精确型号后显示实际封装和能力。")},"Stm32CatalogPreview");
        var count=Id(Message(""),"Stm32CatalogCount");
        var action=Id(new Button{Content="使用该型号",IsEnabled=false,Background=Ui.Accent,Foreground=Brushes.White,
            Padding=new Thickness(16,8),HorizontalAlignment=HorizontalAlignment.Right},"Stm32CatalogOpen");
        bool opening=false;int generation=0;
        bool Matches(object e,string q)=>q.Length==0||
            new[]{DeviceName(e),Package(e),Family(e),Source(e)}.Concat(e is Stm32Hal2DeviceEntry h?
                h.OrderCodes.Concat([h.Id,h.DieName,h.Line,h.PackName,h.PackVersion]):[((Stm32DeviceEntry)e).Id,((Stm32DeviceEntry)e).DescriptorName,((Stm32DeviceEntry)e).Rpn,((Stm32DeviceEntry)e).Line])
            .Any(t=>t.Contains(q,StringComparison.OrdinalIgnoreCase));
        void Filter()
        {
            string q=search.Text?.Trim()??"",f=family.SelectedItem?.ToString()??"全部系列";
            var matches=all.Where(e=>(f=="全部系列"||Family(e).Equals(f,StringComparison.OrdinalIgnoreCase))&&Matches(e,q)).ToArray();
            list.ItemsSource=matches;count.Text=$"当前 {matches.Length} / {all.Length} 个型号记录";action.IsEnabled=false;action.Content="使用该型号";
            preview.Content=Message(matches.Length==0?"没有符合条件的型号记录。":"选择型号后查看实际封装。");
        }
        family.SelectionChanged+=(_,_)=>Filter();search.TextChanged+=(_,_)=>Filter();
        list.SelectionChanged+=async(_,_)=>{
            int request=++generation;object? selected=list.SelectedItem;
            action.IsEnabled=selected is not null&&!opening;
            action.Content="使用该型号";
            if(selected is null)return;
            preview.Content=Message("读取器件描述符…");
            try
            {
                Stm32OfficialDevice? d=await Task.Run(()=>{
                    if(selected is Stm32DeviceEntry old)return legacy!.LoadDevice(old);
                    var h=(Stm32Hal2DeviceEntry)selected;string? p=hal2!.ResolveDescriptor(h,"pinout");
                    return p is null?null:DiagramDevice(h,Stm32Hal2Metadata.LoadPinout(p));
                });
                if(request!=generation||!ReferenceEquals(selected,list.SelectedItem))return;
                var content=new Grid{RowDefinitions=new("Auto,*"),RowSpacing=8};
                content.Children.Add(Message($"{DeviceName(selected)} · {Package(selected)}"+"\n选择型号后可查看支持的引脚、外设和时钟。",true));
                Control view=d is null?Message("没有经过匹配的封装描述，不能绘制引脚。"):
                    new Stm32OfficialPackageView(d,new Dictionary<string,string>(),null,_=>{});
                Grid.SetRow(view,1);content.Children.Add(view);preview.Content=content;
            }
            catch(Exception ex){if(request==generation)preview.Content=Message("未能读取对应封装描述："+ex.Message);}
        };
        action.Click+=async(_,_)=>{
            if(opening||list.SelectedItem is not {} entry)return;opening=true;action.IsEnabled=false;
            try{if(entry is Stm32Hal2DeviceEntry h)await showHal2(hal2!,h);else await createLegacy((Stm32DeviceEntry)entry);}
            catch(Exception ex){preview.Content=Message("无法打开此型号："+ex.Message);}
            finally{opening=false;action.IsEnabled=list.SelectedItem is not null;}
        };
        Filter();
        var header=new StackPanel{Spacing=5};header.Children.Add(Message("选择精确的 STM32 型号",true));
        var overview=Message($"共 {all.Length} 个型号记录，按芯片型号、封装或订货号搜索。");
        header.Children.Add(overview);
        if(hal2 is null)header.Children.Add(Message("未发现内置芯片资料"+(string.IsNullOrWhiteSpace(hal2Error)?"。":("："+hal2Error))));
        var filters=new WrapPanel{Children={family,search}};foreach(Control c in filters.Children)c.Margin=new Thickness(0,0,7,4);
        header.Children.Add(filters);header.Children.Add(count);
        var body=new Grid{ColumnDefinitions=new("*,8,390")};body.Children.Add(Card(list));var side=Card(preview);Grid.SetColumn(side,2);body.Children.Add(side);
        var panel=new Grid{Margin=new Thickness(12),RowDefinitions=new("Auto,*,Auto"),RowSpacing=8};
        var footer=new Grid{ColumnDefinitions=new("*,Auto")};
        var manage=Id(new Button{Content="芯片包管理",HorizontalAlignment=HorizontalAlignment.Left},"SupportPacksFromPicker");
        manage.Click+=async(_,_)=>{
            if(TopLevel.GetTopLevel(this) is not Window owner)return;
            try{
                manage.IsEnabled=false;await new Stm32SupportPackageWindow().ShowDialog(owner);
                // Firmware packs alone do not imply new chips. Ask the same device catalog provider again.
                var available=await Task.Run(Stm32Hal2Catalog.Discover);
                if(available!=null){
                    ++generation;var selectedFamily=family.SelectedItem as string;
                    var previous=list.SelectedItem;hal2=available;catalogChanged?.Invoke(available);all=ReadEntries();family.ItemsSource=Families();
                    family.SelectedItem=(selectedFamily!=null&&Families().Contains(selectedFamily))?selectedFamily:"全部系列";
                    Filter();overview.Text=$"共 {all.Length} 个型号记录，按芯片型号、封装或订货号搜索。";
                    if(previous!=null)list.SelectedItem=list.Items.OfType<object>().FirstOrDefault(x=>Source(x)==Source(previous)&&DeviceName(x)==DeviceName(previous)&&Package(x)==Package(previous));
                }
            }
            catch(Exception ex){preview.Content=Message("无法打开芯片包管理或刷新型号："+ex.Message);}
            finally{manage.IsEnabled=true;}
        };
        footer.Children.Add(manage);Grid.SetColumn(action,1);footer.Children.Add(action);
        panel.Children.Add(header);Grid.SetRow(body,1);panel.Children.Add(body);Grid.SetRow(footer,2);panel.Children.Add(footer);
        Content=panel;
    }
}

