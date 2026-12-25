using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    private const string GpioIpName = "GPIO";
    private const string NoPin = "未分配";
    private readonly Stm32PackageCamera _packageCamera = new();
    private string _resourceQuery = "", _padQuery = "";
    private int _inspectorIndex;
    private readonly HashSet<int> _collapsedPeripheralCategories=[];
    private string? _inspectorDeviceId, _selectedPosition;

    // Keep the same physical package/search/list controls for ordinary edits in this workspace.
    // On a page, device or project-context change explicitly drop the view.
    private Control? _pinWorkspaceRoot;
    private Stm32OfficialDevice? _pinWorkspaceDevice;
    private string? _pinWorkspaceContext;
    private Action? _refreshPinWorkspace;
    private string PinViewContext()=>string.Join("|",projectFile??"",previewOriginalFile??"",project?.Name??"",project?.TrustZoneMode?.ToString()??"",project?.ContextProjectName??"");
    private void ReleasePinWorkspace()
    {
        _inspectAssignedPad=null;_refreshPinWorkspace=null;_refreshBatchQueueView=null;_pinWorkspaceRoot=null;_pinWorkspaceDevice=null;_pinWorkspaceContext=null;
    }
    private bool TryReusePinWorkspace()
    {
        if(busy||activePage!="pins"||!ReferenceEquals(pageHost.Content,_pinWorkspaceRoot)||!ReferenceEquals(device,_pinWorkspaceDevice)||
            _pinWorkspaceContext!=PinViewContext()||_refreshPinWorkspace is null)return false;
        _refreshPinWorkspace();return true;
    }

    private static (int Order,string Label) ResourceCategory(Stm32OfficialIp ip)
    {
        string name=ip.Name.ToUpperInvariant();
        bool Starts(params string[] values)=>values.Any(v=>name.StartsWith(v,StringComparison.Ordinal));
        if(Starts("FREERTOS","THREADX","AZURE","USB_DEVICE","USB_HOST","USBX","FATFS","FILEX","LWIP","NETX","TOUCHGFX","MBEDTLS","OPENAMP","PDM2PCM","X-CUBE"))
            return (5,"中间件");
        if(Starts("DMA2D","MDIOS"))return (4,"多媒体 / 存储");
        if(Starts("GPIO","SYS","RCC","PWR","NVIC","DMA","BDMA","MDMA","GPDMA","LPDMA","CORTEX","EXTI","DBG","DEBUG","CACHE","ICACHE","DCACHE","GTZC","SAU","MPU","FLASH","HSEM","BSEC"))
            return (0,"系统核心 / GPIO");
        if(Starts("ADC","DAC","COMP","OPAMP","VREFBUF","DFSDM","DTS","TSC"))return (1,"模拟");
        if(Starts("TIM","LPTIM","HRTIM","RTC","IWDG","WWDG"))return (2,"定时器");
        if(Starts("USART","UART","LPUART","SPI","I2C","I3C","CAN","FDCAN","ETH","USB","UCPD","CEC","IPCC"))return (3,"通信");
        if(Starts("I2S","SAI","LTDC","DSI","DCMI","DMA2D","JPEG","LCD","SDMMC","SDIO","FMC","FSMC","OCTOSPI","QUADSPI","XSPI","OSPI","SPDIF","PSSI","MDIOS"))
            return (4,"多媒体 / 存储");

        return (6,"其他");
    }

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
            _inspectorDeviceId=device.Entry.Id; _globalGpioQuery=""; _resourceQuery=""; _padQuery=""; _selectedPosition=null; _inspectorIndex=0;_collapsedPeripheralCategories.Clear();_parameterSearch.Clear();_configTabs.Clear();_dmaRequestSelection.Clear();_nvicQuery.Clear();_nvicPage.Clear();
        }
        ResetModeViewCache();
        var map=PinAssignments;
        bool verifiedView=IsVerified;
        var physicalNames=device.Pins.Where(p=>p.IsIo&&!p.IsVirtual).Select(p=>p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var physicalSignals=map.Where(k=>physicalNames.Contains(k.Key)).Select(k=>k.Value).ToArray();
        var pins=device.Pins;
        string? drawnPin=selectedPin,drawnPosition=_selectedPosition,lastResourceState=null;
        IReadOnlyDictionary<string,string>? drawnMap=null;
        IReadOnlyDictionary<string,string> DrawingMap()=>map.Values.Any(x=>x.StartsWith("ADCx_IN",StringComparison.Ordinal))?map.ToDictionary(k=>k.Key,k=>ViewSignal(k.Value),StringComparer.OrdinalIgnoreCase):map;
        Stm32OfficialPin? FindSelected()=> pins.FirstOrDefault(p=>p.Name==selectedPin&&p.Position==_selectedPosition)
            ?? pins.FirstOrDefault(p=>p.Name==selectedPin);
        if(FindSelected() is null)
        {
            var first=pins.FirstOrDefault(p=>p.IsIo&&map.ContainsKey(p.Name))??pins.FirstOrDefault(p=>p.IsIo);
            selectedPin=first?.Name; _selectedPosition=first?.Position;
        }
        var root=new Grid{ColumnDefinitions=new("0.85*,5,1.65*,5,2.5*"),Margin=new Thickness(0,3,0,0)};
        var resourceViews=new Dictionary<string,(Button Button,IBrush Base)>(StringComparer.OrdinalIgnoreCase);
        var left=new Grid{RowDefinitions=new("Auto,*,Auto"),RowSpacing=9};
        var resourceSearch=PinId(new TextBox{Watermark="搜索外设资源或实例",Text=_resourceQuery},"Stm32ResourceSearch");
        var stats=PinId(Text($"{physicalSignals.Length} 已分配 / {pins.Count(p=>p.IsIo&&!p.IsVirtual)} 引出 GPIO"),"Stm32ResourceStats");
        var batchHost=new ContentControl{Content=BuildBatchModePanel()};
        left.Children.Add(Stack(Text("目标设备"),Text(device.Entry.ReferenceName,true),
            Text($"{device.Entry.Family} · {device.Entry.Package}"),resourceSearch,batchHost));
        var resources=new StackPanel{Spacing=2}; var resourceScroll=PinId(Scroll(resources),"Stm32ResourceScroll"); Grid.SetRow(resourceScroll,1);left.Children.Add(resourceScroll);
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
        var pinTab=SmallTab("引脚属性");pinTab.Content=Scroll(pinHost);
        var ipTab=SmallTab("外设配置");var ipScroll=Scroll(ipHost);ipTab.Content=ipScroll;
        inspector.Items.Add(pinTab);inspector.Items.Add(ipTab);
        // Middleware follows the same left resource -> central panel route; do not build an unrelated FreeRTOS editor on every load.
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
        bool SameMap(IReadOnlyDictionary<string,string>? a,IReadOnlyDictionary<string,string> b)=>a is not null&&a.Count==b.Count&&a.All(k=>b.TryGetValue(k.Key,out var v)&&k.Value==v);
        void RefreshDrawing()
        {
            var visual=DrawingMap();if(drawnPin==selectedPin&&drawnPosition==_selectedPosition&&SameMap(drawnMap,visual))return;
            package?.UpdatePins(visual,selectedPin,_selectedPosition);drawnMap=visual;drawnPin=selectedPin;drawnPosition=_selectedPosition;
        }
        package=new Stm32OfficialPackageView(device,DrawingMap(),selectedPin,SelectPhysical,camera:_packageCamera,context:OpenQuickMenu,selectedPosition:_selectedPosition);
        Grid.SetRow(package,2);preview.Children.Add(package);drawnMap=DrawingMap();drawnPin=selectedPin;drawnPosition=_selectedPosition;
        var help=Text("单击焊盘选中 · 右击选择功能 · 按住左键或右键拖动 · 滚轮缩放");
        Grid.SetRow(help,3);preview.Children.Add(help);
        var packageCard=Card(preview); packageCard.ClipToBounds=true;Grid.SetColumn(packageCard,4);root.Children.Add(packageCard);

        void SelectPhysical(Stm32OfficialPin pin)=>InspectPin(pin,true);
        // The table already identifies the peripheral: do not rebuild it just to inspect a pad.
        _inspectAssignedPad=pin=>InspectPin(pin,false);
        void InspectPin(Stm32OfficialPin pin,bool followOwner)
        {
            if(busy)return; // hover and package camera remain available until confirmation
            selectedPin=pin.Name; _selectedPosition=pin.Position; inspector.SelectedIndex=0;
            pinHost.Content=BuildPinEditor(pin);
            if(followOwner&&map.TryGetValue(pin.Name,out var signal))
            {
                var related=device.Peripherals.FirstOrDefault(ip=>IsPeripheralSignal(ip.Instance,signal))
                    ?? (signal.StartsWith("GPXTI",StringComparison.OrdinalIgnoreCase)||signal=="EVENTOUT"?device.Peripherals.FirstOrDefault(ip=>ip.Name=="GPIO"):null);
                if(related is not null)
                {
                    if(selectedIp!=related.Instance){selectedIp=related.Instance;ipHost.Content=BuildIpEditor(related.Instance);FillResources();}
                }
            }

            RefreshDrawing();
        }
        void OpenQuickMenu(Stm32OfficialPin pin,Control anchor)
        {
            if(busy)return;
            selectedPin=pin.Name; _selectedPosition=pin.Position; inspector.SelectedIndex=0;
            pinHost.Content=BuildPinEditor(pin);
            // Keep the pressed visual alive while the context menu is open.
            if ((!pin.IsIo && pin.Signals.Count==0)||!Stm32OfficialPinAliases.Addressable(device,pin.Name))
            {RefreshDrawing();SetStatus("此焊盘只读；可在引脚属性中查看官方名称和说明。");return;}
            if(Stm32OfficialPinEditing.Locked(project,pin.Name)){SetStatus("该引脚已锁定，请在引脚属性中取消锁定。");return;}
            var current=map.GetValueOrDefault(pin.Name)??"";
            var choices=Stm32OfficialPinEditing.Choices(pin,current);
            var menu=new ContextMenu();
            void Append(ItemsControl owner,Stm32PinChoice choice)
            {
                var entry=new MenuItem{Header=choice.Value.Length==0?"取消分配":Stm32ChineseUi.Pin(choice),IsEnabled=Stm32OfficialPinAliases.Addressable(device,pin.Name,choice.Value)&&Stm32OfficialPinEditing.OwnerOf(map,pin.Name,choice) is null};
                entry.Click+=(_,_)=>{if(!Stm32OfficialPinEditing.Same(current,choice.Value))
                    CommitPin(pin,choice,Stm32OfficialPinEditing.Parameter(project,pin.Name,"GPIO_Label"),false,[]);
                    else RefreshDrawing();};
                owner.Items.Add(entry);
            }
            Append(menu,choices[0]);
            foreach(var family in choices.Skip(1).GroupBy(c=>c.Family))
            {
                var branch=new MenuItem{Header=family.Key};foreach(var item in family)Append(branch,item);menu.Items.Add(branch);
            }
            menu.Closed+=(_,_)=>{map=PinAssignments;RefreshDrawing();};
            menu.Open(anchor);
        }

        void ShowPeripheral(Stm32OfficialIp ip)
        {
            if(selectedIp is {} previous && resourceViews.TryGetValue(previous,out var oldRow))oldRow.Button.Background=oldRow.Base;
            selectedIp=ip.Instance;
            if(resourceViews.TryGetValue(selectedIp,out var selectedRow))selectedRow.Button.Background=Brush.Parse("#DDEEF3");
            // Keep the peripheral tab bound to the highlighted resource even when another tab opens.
            ipHost.Content=BuildIpEditor(ip.Instance);
            inspector.SelectedIndex=1;
            ipScroll.Offset=default;lastResourceState=ResourceState();
        }
        string ResourceState()=>string.Join(";",device!.Peripherals.Select(ip=>ip.Instance+"="+string.Join(",",ConfirmedModes(ip.Instance))+"|"+
            (physicalSignals.Any(sig=>IsPeripheralSignal(ip.Instance,sig))?"1":"0")+"|"+PendingMode(ip.Instance)))+"#"+selectedIp+"#"+verifiedView;
        void FillResources()
        {
            lastResourceState=ResourceState();
            resourceViews.Clear();resources.Children.Clear();resources.Children.Add(Text("外设资源",true));
            Button? selectedResource=null;
            // Categories are navigation aids based on official IP names, not routing rules.
            var groups=device.Peripherals.Where(i=>i.Name.Contains(_resourceQuery,StringComparison.OrdinalIgnoreCase)||i.Instance.Contains(_resourceQuery,StringComparison.OrdinalIgnoreCase))
                .GroupBy(ResourceCategory).OrderBy(g=>g.Key.Order);
            foreach(var group in groups)
            {
                bool collapsed=_collapsedPeripheralCategories.Contains(group.Key.Order)&&string.IsNullOrWhiteSpace(_resourceQuery);
                var category=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5};
                category.Children.Add(new TextBlock{Text=collapsed?"▸":"▾",FontSize=12,Foreground=Ui.Muted});
                category.Children.Add(new TextBlock{Text=group.Key.Label,FontSize=12,FontWeight=FontWeight.SemiBold,Foreground=Ui.Muted});
                var toggle=PinId(new Button{Content=category,HorizontalAlignment=HorizontalAlignment.Stretch,
                    HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(4,3),MinHeight=25,
                    Margin=new Thickness(0,4,0,0),Background=Ui.Subtle,BorderThickness=new Thickness(0)},"Stm32Category-"+group.Key.Order);
                toggle.Click+=(_,_)=>{if(!string.IsNullOrWhiteSpace(_resourceQuery))return;
                    if(!_collapsedPeripheralCategories.Add(group.Key.Order))_collapsedPeripheralCategories.Remove(group.Key.Order);FillResources();};
                resources.Children.Add(toggle);
                if(collapsed)continue;
                foreach(var ip in group.OrderBy(i=>i.Name=="GPIO"?0:1).ThenBy(i=>System.Text.RegularExpressions.Regex.Replace(i.Instance,@"\d+",m=>m.Value.PadLeft(5,'0')),StringComparer.OrdinalIgnoreCase))
                {
                var active=ConfirmedModes(ip.Instance);
                bool assigned=physicalSignals.Any(sig=>IsPeripheralSignal(ip.Instance,sig));
                bool enabled=active.Count>0;
                bool selected=Stm32OfficialPinEditing.Same(ip.Instance,selectedIp);
                var pending=PendingMode(ip.Instance);
                var row=new Grid{ColumnDefinitions=new("*,Auto")};
                row.Children.Add(new TextBlock{Text=ip.Name==ip.Instance?ip.Instance:$"{ip.Instance} · {ip.Name}",TextTrimming=TextTrimming.CharacterEllipsis});
                var mark=Text(pending is not null?"待":enabled?"●":assigned?"◐":"○");
                var existing=enabled?(verifiedView?"本地已确认 ":"当前 IOC 记录（待校验） ")+string.Join(" / ",active):assigned?"有已分配引脚，模式待确认":"未启用";
                if(pending is not null)
                {
                    PinId(mark,"Stm32ResourcePending-"+ip.Instance);mark.Foreground=Brush.Parse("#8A6416");
                    ToolTip.SetTip(mark,"待处理："+pending+"（未生效）；现状："+existing);
                }
                else ToolTip.SetTip(mark,existing);
                Grid.SetColumn(mark,1);row.Children.Add(mark);
                var b=new Button{Content=row,HorizontalAlignment=HorizontalAlignment.Stretch, HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    Background=pending is not null?Brush.Parse("#FFF2D5"):selected?Brush.Parse("#DDEEF3"):enabled?Brush.Parse("#E9F5F0"):Brushes.Transparent,
                    BorderThickness=new Thickness(0),Padding=new Thickness(7,3),MinHeight=25};
                PinId(b,"Stm32Resource-"+ip.Instance);
                resourceViews[ip.Instance]=(b,pending is not null?Brush.Parse("#FFF2D5"):enabled?Brush.Parse("#E9F5F0"):Brushes.Transparent);
                b.Click+=(_,_)=>ShowPeripheral(ip);resources.Children.Add(b);
                if(selected)selectedResource=b;

                }
            }
            // Preserve the selected resource in view when the official transaction rebuilds the page.
            if(selectedResource is {} selectedButton)
                Dispatcher.UIThread.Post(()=>{if(TopLevel.GetTopLevel(selectedButton) is not null)selectedButton.BringIntoView();},DispatcherPriority.Loaded);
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
                Stm32ChineseUi.Signal(byPin.GetValueOrDefault(p.Name)??"").Contains(q,StringComparison.OrdinalIgnoreCase)&&byPin.ContainsKey(p.Name)||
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
        else ipHost.Content=Text("在左侧选择外设实例及工作模式；本地校验后立即显示分配引脚，或在这里配置参数、DMA 和 NVIC。");
        pinHost.Content=FindSelected() is {} selected?BuildPinEditor(selected):Text("点击封装图上的焊盘查看属性。");
        // Queuing changes only the resource editor and queue; keep the physical package control
        // attached, camera, search field and user inspection state unchanged until actual readback.
        void RestoreScroll()
        {
            if(_restoreParameterScroll is {} saved&&saved.Instance==selectedIp){
                _restoreParameterScroll=null;
                Dispatcher.UIThread.Post(()=>{if(TopLevel.GetTopLevel(ipScroll)!=null)ipScroll.Offset=saved.Offset;},DispatcherPriority.Loaded);
            }
        }
        void RefreshEditors()
        {
            batchHost.Content=BuildBatchModePanel();
            if(!string.IsNullOrWhiteSpace(selectedIp))ipHost.Content=BuildIpEditor(selectedIp);
            else ipHost.Content=Text("在左侧选择外设实例及工作模式；本地校验后立即显示分配引脚，或在这里配置参数、DMA 和 NVIC。");
            pinHost.Content=FindSelected() is {} selected?BuildPinEditor(selected):Text("点击封装图上的焊盘查看属性。");
            inspector.SelectedIndex=Math.Clamp(_inspectorIndex,0,inspector.Items.Count-1);
            RestoreScroll();
        }
        void RefreshQueue()
        {
            batchHost.Content=BuildBatchModePanel();
            if(ResourceState()!=lastResourceState)FillResources();
            if(!string.IsNullOrWhiteSpace(selectedIp))ipHost.Content=BuildIpEditor(selectedIp);
        }
        _refreshBatchQueueView=RefreshQueue;
        _pinWorkspaceRoot=root;_pinWorkspaceDevice=device;_pinWorkspaceContext=PinViewContext();
        _refreshPinWorkspace=() =>
        {
            ResetModeViewCache();map=PinAssignments;verifiedView=IsVerified;
            physicalSignals=map.Where(k=>physicalNames.Contains(k.Key)).Select(k=>k.Value).ToArray();
            stats.Text=$"{physicalSignals.Length} 已分配 / {pins.Count(p=>p.IsIo&&!p.IsVirtual)} 引出 GPIO";
            _refreshBatchQueueView=RefreshQueue;
            if(ResourceState()!=lastResourceState)FillResources();
            RefreshDrawing();RefreshEditors();
            if(_padQuery.Length>0)MatchPads();
        };
        RestoreScroll();
        return root;
    }
}