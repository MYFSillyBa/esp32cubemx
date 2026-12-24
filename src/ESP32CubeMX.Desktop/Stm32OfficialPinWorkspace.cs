using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    private const string GpioIpName = "GPIO";
    private const string NoPin = "未分配";
    private readonly Stm32PackageCamera _packageCamera = new();
    private string _resourceQuery = "", _padQuery = "";
    private int _inspectorIndex;
    private string? _inspectorDeviceId, _selectedPosition;

    private static T PinId<T>(T control,string id) where T:Control
    {
        Avalonia.Automation.AutomationProperties.SetAutomationId(control,id);
        return control;
    }

    private Control BuildPinConfiguration()
    {
        if (project is null || device is null) return Card(Text("尚未加载芯片。"));
        if (_inspectorDeviceId!=device.Entry.Id)
        {
            _inspectorDeviceId=device.Entry.Id; _resourceQuery=""; _padQuery=""; _selectedPosition=null; _inspectorIndex=0;
        }
        var map=PinAssignments;
        var pins=device.Pins;
        Stm32OfficialPin? FindSelected()=> pins.FirstOrDefault(p=>p.Name==selectedPin&&p.Position==_selectedPosition)
            ?? pins.FirstOrDefault(p=>p.Name==selectedPin);
        if(FindSelected() is null)
        {
            var first=pins.FirstOrDefault(p=>p.IsIo&&map.ContainsKey(p.Name))??pins.FirstOrDefault(p=>p.IsIo);
            selectedPin=first?.Name; _selectedPosition=first?.Position;
        }
        var root=new Grid{ColumnDefinitions=new("224,5,320,5,*"),Margin=new Thickness(0,3,0,0)};
        var left=new Grid{RowDefinitions=new("Auto,*,Auto"),RowSpacing=9};
        var resourceSearch=PinId(new TextBox{Watermark="搜索外设资源或实例",Text=_resourceQuery},"Stm32ResourceSearch");
        var stats=Text($"{map.Count} 已分配 / {pins.Count(p=>p.IsIo&&!p.IsVirtual)} 引出 GPIO");
        left.Children.Add(Stack(Text("目标设备"),Text(device.Entry.ReferenceName,true),
            Text($"{device.Entry.Family} · {device.Entry.Package}"),resourceSearch));
        var resources=new StackPanel{Spacing=2}; var resourceScroll=Scroll(resources); Grid.SetRow(resourceScroll,1);left.Children.Add(resourceScroll);
        var statusBox=new Border{Background=Ui.Subtle,Padding=new Thickness(8),Child=stats}; Grid.SetRow(statusBox,2);left.Children.Add(statusBox);
        root.Children.Add(Card(left));
        void Split(int col)
        {
            var splitter=new GridSplitter{ResizeDirection=GridResizeDirection.Columns, Background=Ui.Page,HorizontalAlignment=HorizontalAlignment.Stretch};
            Grid.SetColumn(splitter,col);root.Children.Add(splitter);
        }
        Split(1);Split(3);

        var pinHost=new ContentControl();
        var ipHost=new ContentControl();
        var inspector=PinId(new TabControl(),"Stm32PinInspector");
        var pinTab=new TabItem{Header="引脚属性",Content=Scroll(pinHost)};
        var ipTab=new TabItem{Header="外设配置",Content=Scroll(ipHost)};
        inspector.Items.Add(pinTab);inspector.Items.Add(ipTab);
        var rtos=device.Peripherals.FirstOrDefault(ip=>ip.Name.Contains("FREERTOS",StringComparison.OrdinalIgnoreCase));
        if(rtos is not null)inspector.Items.Add(new TabItem{Header="FreeRTOS",Content=Scroll(BuildIpEditor(rtos.Instance))});
        inspector.SelectedIndex=Math.Clamp(_inspectorIndex,0,inspector.Items.Count-1);
        inspector.SelectionChanged+=(_,_)=>{if(inspector.SelectedIndex>=0)_inspectorIndex=inspector.SelectedIndex;};
        var inspectorCard=Card(inspector);Grid.SetColumn(inspectorCard,2);root.Children.Add(inspectorCard);

        var preview=new Grid{RowDefinitions=new("Auto,Auto,*,Auto"),RowSpacing=4};
        var head=new Grid{ColumnDefinitions=new("*,195"),ColumnSpacing=8};
        head.Children.Add(Stack(Text(device.Entry.Package,true),Text("物理封装 · 点焊盘设置功能")));
        var search=PinId(new TextBox{Watermark="搜索引脚、信号或标签",Text=_padQuery,VerticalAlignment=VerticalAlignment.Center},"Stm32PinSearch");
        Grid.SetColumn(search,1);head.Children.Add(search);preview.Children.Add(head);
        var hits=PinId(new ListBox{MaxHeight=125,IsVisible=false},"Stm32PinSearchResults");
        Grid.SetRow(hits,1);preview.Children.Add(hits);
        Stm32OfficialPackageView? package=null;
        package=new Stm32OfficialPackageView(device,map,selectedPin,SelectPhysical,camera:_packageCamera,context:OpenQuickMenu,selectedPosition:_selectedPosition);
        Grid.SetRow(package,2);preview.Children.Add(package);
        var help=Text("单击焊盘选中 · 右击选择功能 · 按住左键或右键拖动 · 滚轮缩放");
        Grid.SetRow(help,3);preview.Children.Add(help);
        var packageCard=Card(preview); packageCard.ClipToBounds=true;Grid.SetColumn(packageCard,4);root.Children.Add(packageCard);

        void SelectPhysical(Stm32OfficialPin pin)
        {
            selectedPin=pin.Name; _selectedPosition=pin.Position; inspector.SelectedIndex=0;
            pinHost.Content=BuildPinEditor(pin);
            if(map.TryGetValue(pin.Name,out var signal))
            {
                var related=device.Peripherals.FirstOrDefault(ip=>signal.StartsWith(ip.Instance+"_",StringComparison.OrdinalIgnoreCase))
                    ?? (signal.StartsWith("GPXTI",StringComparison.OrdinalIgnoreCase)||signal=="EVENTOUT"?device.Peripherals.FirstOrDefault(ip=>ip.Name=="GPIO"):null);
                if(related is not null)
                {
                    selectedIp=related.Instance;ipHost.Content=BuildIpEditor(related.Instance);FillResources();
                }
            }

            package?.UpdatePins(map,selectedPin,_selectedPosition);
        }
        void OpenQuickMenu(Stm32OfficialPin pin,Control anchor)
        {
            selectedPin=pin.Name; _selectedPosition=pin.Position; inspector.SelectedIndex=0;
            pinHost.Content=BuildPinEditor(pin);
            // Keep the pressed visual alive while the context menu is open.
            if ((!pin.IsIo && pin.Signals.Count==0)||!Stm32OfficialPinAliases.Addressable(device,pin.Name))
            {package?.UpdatePins(map,selectedPin,_selectedPosition);SetStatus("此焊盘只读；可在引脚属性中查看官方名称和说明。");return;}
            if(Stm32OfficialPinEditing.Locked(project,pin.Name)){SetStatus("该引脚已锁定，请在引脚属性中取消锁定。");return;}
            var current=map.GetValueOrDefault(pin.Name)??"";
            var choices=Stm32OfficialPinEditing.Choices(pin,current);
            var menu=new ContextMenu();
            void Append(ItemsControl owner,Stm32PinChoice choice)
            {
                var entry=new MenuItem{Header=choice.Value.Length==0?"取消分配":choice.Caption,IsEnabled=Stm32OfficialPinAliases.Addressable(device,pin.Name,choice.Value)&&Stm32OfficialPinEditing.OwnerOf(map,pin.Name,choice) is null};
                entry.Click+=(_,_)=>{if(!Stm32OfficialPinEditing.Same(current,choice.Value))
                    CommitPin(pin,choice,Stm32OfficialPinEditing.Parameter(project,pin.Name,"GPIO_Label"),false,[]);
                    else package?.UpdatePins(map,selectedPin,_selectedPosition);};
                owner.Items.Add(entry);
            }
            Append(menu,choices[0]);
            foreach(var family in choices.Skip(1).GroupBy(c=>c.Family))
            {
                var branch=new MenuItem{Header=family.Key};foreach(var item in family)Append(branch,item);menu.Items.Add(branch);
            }
            menu.Closed+=(_,_)=>package?.UpdatePins(PinAssignments,selectedPin,_selectedPosition);
            menu.Open(anchor);
        }

        void ShowPeripheral(Stm32OfficialIp ip)
        {
            selectedIp=ip.Instance;
            // Keep the peripheral tab bound to the highlighted resource even when another tab opens.
            ipHost.Content=BuildIpEditor(ip.Instance);
            if(ip==rtos) inspector.SelectedIndex=2;
            else if(string.Equals(ip.Name,"GPIO",StringComparison.OrdinalIgnoreCase))inspector.SelectedIndex=0;
            else inspector.SelectedIndex=1;
            FillResources();
        }
        void FillResources()
        {
            resources.Children.Clear();resources.Children.Add(Text("外设资源",true));
            foreach(var ip in device.Peripherals.Where(i=>i.Name.Contains(_resourceQuery,StringComparison.OrdinalIgnoreCase)||i.Instance.Contains(_resourceQuery,StringComparison.OrdinalIgnoreCase))
                .OrderBy(i=>i.Name=="GPIO"?0:1).ThenBy(i=>i.Instance,StringComparer.OrdinalIgnoreCase))
            {
                bool enabled=map.Values.Any(v=>v.StartsWith(ip.Instance+"_",StringComparison.OrdinalIgnoreCase))||
                    project.Actions.Any(a=>a.Kind==Stm32OfficialActionKind.Mode&&Stm32OfficialPinEditing.Same(a.Target,ip.Instance));
                var row=new Grid{ColumnDefinitions=new("*,Auto")};
                row.Children.Add(new TextBlock{Text=ip.Name==ip.Instance?ip.Instance:$"{ip.Instance} · {ip.Name}",TextTrimming=TextTrimming.CharacterEllipsis});
                var mark=Text(enabled?"●":"○");Grid.SetColumn(mark,1);row.Children.Add(mark);
                var b=new Button{Content=row,HorizontalAlignment=HorizontalAlignment.Stretch, HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    Background=ip.Instance==selectedIp?Brush.Parse("#DDEEF3"):enabled?Brush.Parse("#E9F5F0"):Brushes.Transparent,
                    BorderThickness=new Thickness(0),Padding=new Thickness(7,3),MinHeight=25};
                PinId(b,"Stm32Resource-"+ip.Instance);
                b.Click+=(_,_)=>ShowPeripheral(ip);resources.Children.Add(b);
            }
        }
        var padHits=new List<Stm32OfficialPin>();
        void MatchPads()
        {
            padHits.Clear();var q=_padQuery.Trim();
            if(q.Length==0){hits.ItemsSource=null;hits.IsVisible=false;return;}
            var byPin=PinAssignments;
            // Parse the IOC once per search, not once per pad on large BGA packages.
            var labels=Stm32OfficialPinEditing.Labels(project);
            padHits.AddRange(pins.Where(p=>p.Name.Contains(q,StringComparison.OrdinalIgnoreCase)||p.Position.Equals(q,StringComparison.OrdinalIgnoreCase)||
                p.Signals.Any(sig=>sig.Name.Contains(q,StringComparison.OrdinalIgnoreCase))||
                (byPin.GetValueOrDefault(p.Name)??"").Contains(q,StringComparison.OrdinalIgnoreCase)||
                (labels.GetValueOrDefault(p.Name)??"").Contains(q,StringComparison.OrdinalIgnoreCase))
                .OrderBy(p=>p.Name.Equals(q,StringComparison.OrdinalIgnoreCase)?0:p.Name.StartsWith(q,StringComparison.OrdinalIgnoreCase)?1:2));
            hits.ItemsSource=padHits.Select(p=>p.DisplayLabel+(byPin.TryGetValue(p.Name,out var f)?" · "+f:"")).ToArray();hits.IsVisible=padHits.Count>0;
        }
        search.TextChanged+=(_,_)=>{_padQuery=search.Text??"";MatchPads();};
        search.KeyDown+=(_,e)=>{if(e.Key==Avalonia.Input.Key.Enter&&padHits.Count>0){SelectPhysical(padHits[0]);hits.IsVisible=false;e.Handled=true;}
            else if(e.Key==Avalonia.Input.Key.Escape){search.Text="";e.Handled=true;}};
        hits.SelectionChanged+=(_,_)=>{if(hits.SelectedIndex>=0&&hits.SelectedIndex<padHits.Count){SelectPhysical(padHits[hits.SelectedIndex]);hits.IsVisible=false;}};
        resourceSearch.TextChanged+=(_,_)=>{_resourceQuery=resourceSearch.Text??"";FillResources();};
        FillResources();
        if(!string.IsNullOrWhiteSpace(selectedIp))ipHost.Content=BuildIpEditor(selectedIp);
        else ipHost.Content=Text("选择左侧的外设实例以配置模式、参数、DMA 或 NVIC。");
        pinHost.Content=FindSelected() is {} selected?BuildPinEditor(selected):Text("点击封装图上的焊盘查看属性。");
        return root;
    }
}