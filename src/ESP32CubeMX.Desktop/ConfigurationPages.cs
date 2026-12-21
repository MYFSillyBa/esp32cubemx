using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

// The configuration forms use the workspace palette and a compact two-column hierarchy.
// UI Moments Leaf Tabs informs the selected-page treatment; controls remain native Avalonia controls.
public sealed partial class MainWindow
{
    private readonly StackPanel powerSettings=new(){Spacing=16}, componentSettings=new(){Spacing=16}, wirelessSettings=new(){Spacing=16}, sdkSettings=new(){Spacing=12}, hardwareDetails=new(){Spacing=12}, resourceSettings=new(){Spacing=12};

    private void DrawHardwareDetails()
    {
        hardwareDetails.Children.Clear();var soc=HardwareDatabase.Get(project.Target);var device=PackageCatalog.ForProject(project);
        hardwareDetails.Children.Add(Heading($"{device.Name} 硬件数据库"));
        hardwareDetails.Children.Add(Sub($"SoC 数据 ESP-IDF {soc.Source} · {soc.Pins.Length} GPIO · {soc.Matrix.Count} Matrix 信号 · {soc.IoMux.Count} IO MUX 定义"));
        hardwareDetails.Children.Add(Sub($"当前封装 {device.PackageType} · {device.Pins.Count} 焊盘 · {device.Source}"));
        hardwareDetails.Children.Add(Button("查阅官方资料",()=>{Ui.OpenUrl(device.Documentation.Length>0?device.Documentation:ChipCatalog.Get(project.Target).Documentation);return Task.CompletedTask;}));
        var sources=new StackPanel{Spacing=6,Children={Heading("资料来源与校验值"),Sub(device.HasVerifiedPinout?"封装数据库具有可用引脚映射。":"封装引脚仍待核实。")}};
        foreach(var source in DatabaseProvenance.Describe(project))
        {
            var link=QuietButton(source.Name+" ↗",()=>{Ui.OpenUrl(source.Url);return Task.CompletedTask;});
            var row=new StackPanel{Spacing=3,Children={link,Sub(source.Revision+(source.Sha256.Length>0?" · SHA-256 "+source.Sha256:""))}};
            sources.Children.Add(row);
        }
        hardwareDetails.Children.Add(new Expander{Header="展开资料来源",Content=Card(sources),IsExpanded=false});
        var kind=Choice(["外设实例","硬件能力 (SOC)","GPIO Matrix","IO MUX","ADC 通道","触摸通道"],"外设实例",240);
        var query=new TextBox{Watermark="能力 / 信号名称",Width=320};
        var list=new ListBox{Height=440};var hint=Sub("");
        void Render()
        {
            IEnumerable<string> values=kind.SelectedIndex switch
            {
                1=>soc.Caps.OrderBy(p=>p.Key).Select(p=>$"{p.Key} = {p.Value}"),
                2=>soc.Matrix.OrderBy(p=>p.Value).Select(p=>$"{p.Key} = {p.Value}"),
                3=>soc.IoMux.OrderBy(p=>p.Key).Select(p=>$"{p.Key} = {p.Value}"),
                4=>soc.Adc.Select(p=>$"ADC{p.Unit} CH{p.Channel} · GPIO{p.Gpio}"),
                5=>soc.Touch.Select(p=>$"Touch CH{p.Channel} · GPIO{p.Gpio}"),
                _=>PeripheralCatalog.Instances(project.Target).Select(p=>$"{p.Key} · {p.Value} 个实例 · {(IdfVersionSupport.TryResolve(project,out var sdk,out _)&&PeripheralCatalog.CanGenerate(project.Target,p.Key,sdk)?"支持生成":"资料 / SDK 适配待完善")}")
            };
            var filtered=values.Where(s=>s.Contains(query.Text??"",StringComparison.OrdinalIgnoreCase)).ToArray();list.ItemsSource=filtered;hint.Text=$"{filtered.Length} 项";
        }
        kind.SelectionChanged+=(_,_)=>Render();query.TextChanged+=(_,_)=>Render();
        hardwareDetails.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Spacing=10,Children={kind,query}});hardwareDetails.Children.Add(hint);hardwareDetails.Children.Add(list);Render();
    }

    private static TextBox Field(string value,double width=200)=>new(){Text=value,Width=width};
    private static ComboBox Choice(IEnumerable<string> values,string selected,double width=200)=>new(){ItemsSource=values.ToArray(),SelectedItem=selected,Width=width};

    private void DrawResources()
    {
        resourceSettings.Children.Clear();
        var soc=HardwareDatabase.Get(project.Target);
        int groups=soc.Count("GDMA_NUM_GROUPS_MAX"),pairs=soc.Count("GDMA_PAIRS_PER_GROUP_MAX");
        resourceSettings.Children.Add(Heading("DMA 与中断资源"));
        var summary=new StackPanel{Spacing=8,Children={Heading("芯片硬件"),Sub(groups>0&&pairs>0?$"GDMA 硬件最多 {groups} 组，每组最多 {pairs} 通道对。":"当前资料未给出统一 GDMA 通道对数量。"),Sub("驱动在初始化时分配 DMA 通道和 CPU 中断。下表列出当前工程的配置需求。")}};
        var demand=ResourceAllocation.GdmaDemand(project);
        if(demand.MaximumPairs>0)
        {
            summary.Children.Add(Sub($"已知通用 DMA 需求估算 · TX {demand.Tx} / RX {demand.Rx}，最多 {demand.MaximumPairs} 对"));
            foreach(var (label,value) in new[]{("TX",demand.Tx),("RX",demand.Rx)})
            {
                var bar=new ProgressBar{Minimum=0,Maximum=demand.MaximumPairs,Value=Math.Min(value,demand.MaximumPairs),Height=7,Foreground=value>demand.MaximumPairs?Brush.Parse("#D26358"):Accent};
                summary.Children.Add(new Grid{ColumnDefinitions=new("30,*"),ColumnSpacing=8,Children={Sub(label),bar}});Grid.SetColumn(bar,1);
            }
        }
        var priority=new ComboBox{ItemsSource=new[]{0,1,2,3},SelectedItem=project.GpioInterruptPriority,Width=130};
        summary.Children.Add(Labeled("GPIO ISR 优先级 (0 自动)",priority));
        summary.Children.Add(Button("应用中断配置",()=>{project.GpioInterruptPriority=priority.SelectedItem is int n?n:0;MarkChanged();Validate();return Task.CompletedTask;}));
        var resourceGrid=new Grid{ColumnDefinitions=new("*,*"),ColumnSpacing=14};
        resourceGrid.Children.Add(Card(summary));
        var w=project.Watchdog;
        var enabled=new CheckBox{Content="覆盖 SDK 默认看门狗配置",IsChecked=w.Configure};
        var interrupt=new CheckBox{Content="中断看门狗",IsChecked=w.InterruptEnabled};
        var task=new CheckBox{Content="任务看门狗（启动时初始化）",IsChecked=w.TaskEnabled};
        var panic=new CheckBox{Content="任务超时时触发 Panic",IsChecked=w.TaskPanic};
        var interruptMs=new NumericUpDown{Value=w.InterruptTimeoutMs,Minimum=10,Maximum=10000,Increment=10,Width=140};
        var taskSeconds=new NumericUpDown{Value=w.TaskTimeoutSeconds,Minimum=1,Maximum=60,Width=140};
        void WatchdogFields(){bool e=enabled.IsChecked==true;interrupt.IsEnabled=task.IsEnabled=e;interruptMs.IsEnabled=e&&interrupt.IsChecked==true;taskSeconds.IsEnabled=panic.IsEnabled=e&&task.IsChecked==true;}
        enabled.IsCheckedChanged+=(_,_)=>WatchdogFields();interrupt.IsCheckedChanged+=(_,_)=>WatchdogFields();task.IsCheckedChanged+=(_,_)=>WatchdogFields();WatchdogFields();
        var watchdogCard=Card(new StackPanel{Spacing=9,Children={Heading("看门狗"),enabled,new WrapPanel{Children={new StackPanel{Spacing=5,Margin=new Thickness(0,0,16,0),Children={interrupt,Labeled("中断超时 (ms)",interruptMs)}},new StackPanel{Spacing=5,Children={task,Labeled("任务超时 (s)",taskSeconds)}}}},panic,Button("应用看门狗配置",()=>{w.Configure=enabled.IsChecked==true;w.InterruptEnabled=interrupt.IsChecked==true;w.InterruptTimeoutMs=(int)(interruptMs.Value??300);w.TaskEnabled=task.IsChecked==true;w.TaskTimeoutSeconds=(int)(taskSeconds.Value??5);w.TaskPanic=panic.IsChecked==true;MarkChanged();Validate();return Task.CompletedTask;})}});
        Grid.SetColumn(watchdogCard,1);resourceGrid.Children.Add(watchdogCard);resourceSettings.Children.Add(resourceGrid);
        var entries=ResourceAllocation.Describe(project);
        if(entries.Count==0){resourceSettings.Children.Add(Sub("请先配置外设或 GPIO 中断。"));return;}
        Grid Row(string a,string b,string c,string d,bool header=false)
        {
            var grid=new Grid{ColumnDefinitions=new("140,170,150,*"),ColumnSpacing=12};
            foreach(var (value,index) in new[]{a,b,c,d}.Select((value,index)=>(value,index)))
            {
                var cell=new TextBlock{Text=value,Foreground=header?Muted:Ink,FontWeight=header?FontWeight.SemiBold:FontWeight.Normal,TextWrapping=TextWrapping.Wrap};
                Grid.SetColumn(cell,index);grid.Children.Add(cell);
            }
            return grid;
        }
        resourceSettings.Children.Add(Card(Row("外设实例","DMA 需求","中断优先级","缓冲与资源",true)));
        foreach(var entry in entries)resourceSettings.Children.Add(Card(Row(entry.Instance,entry.Dma,entry.Interrupt,entry.Detail)));
    }

    private void DrawPower()
    {
        powerSettings.Children.Clear();
        var p=project.Power;
        powerSettings.Children.Add(Heading("电源管理与低功耗"));
        var dynamic=new CheckBox{Content="启用动态 CPU 频率调整 (DFS)",IsChecked=p.DynamicFrequency};
        var automatic=new CheckBox{Content="允许自动 Light Sleep / Tickless Idle",IsChecked=p.AutomaticLightSleep};
        var chip=ChipCatalog.Get(project.Target);
        var minFreq=new ComboBox{ItemsSource=chip.CpuFrequenciesMHz.Where(n=>n<=project.CpuFrequencyMHz).ToArray(),SelectedItem=chip.CpuFrequenciesMHz.Contains(p.MinimumMHz)?p.MinimumMHz:chip.CpuFrequenciesMHz.Min(),Width=180};
        var sleepMode=Choice(["None","Light","Deep"],p.SleepMode);
        var wakeTime=Field(p.WakeupMicroseconds.ToString());
        var wakeGpio=new ComboBox{ItemsSource=new[]{-1}.Concat(SystemConfiguration.WakePins(project,p.SleepMode)).ToArray(),SelectedItem=p.WakeupGpio,Width=180};
        var level=Choice(["Low","High"],p.WakeOnHigh?"High":"Low");
        var general=new StackPanel{Spacing=12,Children={Heading("运行模式"),dynamic,Labeled("最低 CPU 频率 (MHz)",minFreq),automatic,Heading("应用主动休眠"),Labeled("休眠类型",sleepMode),Labeled("定时唤醒 (μs，0 禁用)",wakeTime),Labeled("唤醒 GPIO (-1 禁用)",wakeGpio),Labeled("GPIO 唤醒电平",level),Sub("生成的 esp32mx_enter_sleep() 由应用程序在允许休眠时调用。")}};
        var ldo=new ComboBox{ItemsSource=new[]{-1,1,2,3,4},SelectedItem=p.MipiLdoChannel,Width=160};var voltage=new NumericUpDown{Value=p.MipiLdoVoltageMv,Minimum=1800,Maximum=3300,Increment=100,Width=160};
        if(chip.Target=="esp32p4")
        {
            general.Children.Add(Heading("MIPI DPHY 电源"));general.Children.Add(Labeled("内部 LDO 通道 (-1 外部供电)",ldo));general.Children.Add(Labeled("输出电压 (mV，按开发板原理图)",voltage));
        }
        void Update(){minFreq.IsEnabled=dynamic.IsChecked==true;automatic.IsEnabled=dynamic.IsChecked==true;wakeTime.IsEnabled=sleepMode.SelectedIndex>0;wakeGpio.IsEnabled=sleepMode.SelectedIndex>0;level.IsEnabled=wakeGpio.IsEnabled&&wakeGpio.SelectedItem is int n&&n>=0;}
        dynamic.IsCheckedChanged+=(_,_)=>Update();sleepMode.SelectionChanged+=(_,_)=>{int previous=wakeGpio.SelectedItem is int n?n:-1;var options=new[]{-1}.Concat(SystemConfiguration.WakePins(project,sleepMode.SelectedItem?.ToString()??"None")).ToArray();wakeGpio.ItemsSource=options;wakeGpio.SelectedItem=options.Contains(previous)?previous:-1;Update();};wakeGpio.SelectionChanged+=(_,_)=>Update();Update();
        general.Children.Add(Button("应用电源配置",()=>
        {
            if(!long.TryParse(wakeTime.Text,out long time)||minFreq.SelectedItem is not int frequency){SetStatus("电源参数格式无效。");return Task.CompletedTask;}
            p.DynamicFrequency=dynamic.IsChecked==true;p.AutomaticLightSleep=p.DynamicFrequency&&automatic.IsChecked==true;p.MinimumMHz=frequency;
            p.SleepMode=sleepMode.SelectedItem?.ToString()??"None";p.WakeupMicroseconds=time;p.WakeupGpio=wakeGpio.IsEnabled&&wakeGpio.SelectedItem is int n?n:-1;p.WakeOnHigh=level.SelectedIndex==1;
            if(chip.Target=="esp32p4"){p.MipiLdoChannel=ldo.SelectedItem is int l?l:-1;p.MipiLdoVoltageMv=(int)(voltage.Value??2500);}
            MarkChanged();Validate();return Task.CompletedTask;
        }));
        var active=Field(p.ActiveMa.ToString());var sleep=Field(p.SleepMa.ToString());var duty=Field(p.DutyPercent.ToString());var capacity=Field(p.BatteryMah.ToString());
        var avgText=new TextBlock{FontSize=26,FontWeight=FontWeight.SemiBold,Foreground=Accent};
        var timeText=Sub("");
        void Calculate(){double avg=(p.ActiveMa*p.DutyPercent+p.SleepMa*(100-p.DutyPercent))/100;avgText.Text=$"{avg:F3} mA";timeText.Text=avg>0?$"理想续航约 {p.BatteryMah/avg:F1} 小时 / {p.BatteryMah/avg/24:F1} 天":"平均电流为零";}
        Calculate();
        var estimate=new StackPanel{Spacing=12,Children={Heading("功耗计算"),Sub("按具体供电及实测电流估算。"),Labeled("运行电流 (mA)",active),Labeled("休眠电流 (mA)",sleep),Labeled("运行占比 (%)",duty),Labeled("电池容量 (mAh)",capacity),new Border{Background=Subtle,Padding=new Thickness(18),CornerRadius=new CornerRadius(6),Child=new StackPanel{Spacing=5,Children={Sub("平均电流"),avgText,timeText}}}}};
        estimate.Children.Add(Button("计算并保存",()=>
        {
            if(!double.TryParse(active.Text,out var a)||!double.TryParse(sleep.Text,out var s)||!double.TryParse(duty.Text,out var d)||!double.TryParse(capacity.Text,out var c)||!double.IsFinite(a+s+d+c)||a<0||s<0||d is <0 or >100||c<=0){SetStatus("功耗输入无效。");return Task.CompletedTask;}
            p.ActiveMa=a;p.SleepMa=s;p.DutyPercent=d;p.BatteryMah=c;Calculate();MarkChanged();Validate();return Task.CompletedTask;
        }));
        var grid=new Grid{ColumnDefinitions=new("*,*"),ColumnSpacing=16};grid.Children.Add(Card(general));var right=Card(estimate);Grid.SetColumn(right,1);grid.Children.Add(right);powerSettings.Children.Add(grid);
    }

    private void DrawComponents()
    {
        componentSettings.Children.Clear();componentSettings.Children.Add(Heading("ESP Component Registry"));
        componentSettings.Children.Add(Sub("按命名空间/组件名添加依赖，生成 idf_component.yml，由 ESP-IDF Component Manager 解析和下载。"));
        var name=Field("",320);name.Watermark="espressif/组件名称";var version=Field("*",160);
        var query=Field("",300);query.Watermark="搜索组件名称或功能";
        var status=Sub($"离线精选 · 当前芯片 {project.Target}");
        var results=new ListBox{Height=190};
        // Avalonia clears the selection box while replacing ItemsSource and may render a null item.
        var versions=new ComboBox{Width=180,ItemTemplate=new FuncDataTemplate<RegistryComponent>((item,_)=>new TextBlock{Text=item?.Version??""})};
        AutomationProperties.SetName(results,"组件搜索结果");
        AutomationProperties.SetName(versions,"组件可选版本");
        AutomationProperties.SetName(query,"搜索组件名称或功能");
        AutomationProperties.SetName(name,"组件名称");
        AutomationProperties.SetName(version,"版本约束");
        var detail=Sub("");var searchTarget=project.Target;
        void ShowResults(IReadOnlyList<RegistryComponent> items){results.ItemsSource=items;results.SelectedIndex=items.Count>0?0:-1;}
        void DisplayVersion(RegistryComponent item)
        {
            name.Text=item.Name;version.Text=item.Version;
            detail.Text=$"{item.Name} · {(item.Targets.Length==0?"Registry 未限定芯片":string.Join(" / ",item.Targets))} · ESP-IDF {(item.IdfConstraint.Length==0?"由构建时解析":item.IdfConstraint)}";
        }
        void SelectComponent()
        {
            if(results.SelectedItem is not RegistryComponent item){versions.ItemsSource=null;detail.Text="";return;}
            versions.ItemsSource=new[]{item};versions.SelectedIndex=0;DisplayVersion(item);
        }
        results.SelectionChanged+=(_,_)=>SelectComponent();
        versions.SelectionChanged+=(_,_)=>{if(versions.SelectedItem is RegistryComponent selected)DisplayVersion(selected);};
        var offline=QuietButton("离线搜索",()=>{ShowResults(ComponentRegistry.SearchOffline(query.Text??"",searchTarget));status.Text="离线精选 · 版本由构建工具解析";return Task.CompletedTask;});
        var online=Button("在线搜索",async ()=>{status.Text="正在查询 Espressif 组件库…";try{var found=await ComponentRegistry.SearchAsync(query.Text??"",searchTarget);ShowResults(found);status.Text=$"在线结果 · {found.Count} 项，已按组件声明过滤目标芯片";}catch(Exception e){status.Text="在线查询失败 · "+e.Message;}});
        var fetch=QuietButton("读取可选版本",async ()=>{if(results.SelectedItem is not RegistryComponent selected)return;status.Text="正在读取版本…";try{var available=await ComponentRegistry.VersionsAsync(selected.Name,searchTarget);if(!ReferenceEquals(results.SelectedItem,selected))return;versions.ItemsSource=available;versions.SelectedIndex=available.Count>0?0:-1;status.Text=$"可选版本 · {available.Count} 项";}catch(Exception e){status.Text="读取版本失败 · "+e.Message;}});
        var browse=QuietButton("组件详情 ↗",()=>{if(results.SelectedItem is RegistryComponent selected)Ui.OpenUrl(selected.Url);return Task.CompletedTask;});
        componentSettings.Children.Add(Card(new StackPanel{Spacing=8,Children={new WrapPanel{Children={query,offline,online}},status,results,new WrapPanel{Children={fetch,versions,browse}},detail}}));
        ShowResults(ComponentRegistry.SearchOffline("",searchTarget));
        var add=new StackPanel{Orientation=Orientation.Horizontal,Spacing=12,Children={Labeled("组件名称",name),Labeled("版本约束",version)}};
        add.Children.Add(Button("添加依赖",()=>{if(string.IsNullOrWhiteSpace(name.Text)||project.Components.Any(c=>c.Name==name.Text)){SetStatus("请输入唯一的组件名称。");return Task.CompletedTask;}project.Components.Add(new(){Name=name.Text.Trim(),Version=version.Text??"*"});MarkChanged();DrawComponents();Validate();return Task.CompletedTask;}));
        add.Children.Add(Button("浏览组件库",()=>{Ui.OpenUrl("https://components.espressif.com/");return Task.CompletedTask;}));componentSettings.Children.Add(add);
        var presets=new Dictionary<string,string[]>{["MQTT"]=["espressif/mqtt"],["LittleFS"]=["joltwallet/littlefs"],["LVGL"]=["lvgl/lvgl"],["TinyUSB"]=["espressif/esp_tinyusb"],["Zigbee"]=["espressif/esp-zigbee-lib","espressif/esp-zboss-lib"]};
        var preset=Choice(presets.Keys,"MQTT",240);
        componentSettings.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Spacing=12,Children={preset,QuietButton("添加中间件依赖",()=>{if(preset.SelectedItem is string key&&presets.TryGetValue(key,out var dependencies)){foreach(string dependency in dependencies.Where(d=>project.Components.All(c=>c.Name!=d)))project.Components.Add(new(){Name=dependency,Version=key=="Zigbee"?"~1.6.0":key=="TinyUSB"?"^2.0.0":"*"});MarkChanged();DrawComponents();Validate();}return Task.CompletedTask;})}});
        var nvs=new CheckBox{Content="初始化 NVS 非易失性存储",IsChecked=project.EnableNvs};nvs.IsCheckedChanged+=(_,_)=>{project.EnableNvs=nvs.IsChecked==true;MarkChanged();Validate();};componentSettings.Children.Add(nvs);
        foreach(var component in project.Components.ToArray())
        {
            var v=Field(component.Version,180);
            var row=new Grid{ColumnDefinitions=new("*,200,Auto,Auto"),ColumnSpacing=12};
            row.Children.Add(new TextBlock{Text=component.Name,VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeight.SemiBold});
            Grid.SetColumn(v,1);row.Children.Add(v);
            var apply=Button("应用",()=>{component.Version=v.Text??"*";MarkChanged();Validate();return Task.CompletedTask;});Grid.SetColumn(apply,2);row.Children.Add(apply);
            var remove=QuietButton("移除",()=>{project.Components.Remove(component);MarkChanged();DrawComponents();Validate();return Task.CompletedTask;});Grid.SetColumn(remove,3);row.Children.Add(remove);componentSettings.Children.Add(Card(row));
        }
        if(project.Components.Count==0)componentSettings.Children.Add(Sub("当前工程没有额外的组件依赖。"));
    }

    private void DrawWireless()
    {
        wirelessSettings.Children.Clear();wirelessSettings.Children.Add(Heading("无线通信配置"));
        var chip=ChipCatalog.Get(project.Target);var w=project.Wireless;
        var wifi=new CheckBox{Content="启用 Wi-Fi",IsChecked=project.EnableWifi,IsEnabled=chip.Wifi};
        var mode=Choice(["STA","AP","APSTA"],w.WifiMode);
        var ssid=Field(w.StaSsid,320);var password=Field(w.StaPassword,320);password.PasswordChar='●';
        var ap=Field(w.ApSsid,320);var apPassword=Field(w.ApPassword,320);apPassword.PasswordChar='●';
        var channel=new ComboBox{ItemsSource=Enumerable.Range(1,13).ToArray(),SelectedItem=w.ApChannel,Width=100};
        var maxClients=new ComboBox{ItemsSource=Enumerable.Range(1,8).ToArray(),SelectedItem=w.ApConnections,Width=100};
        var staForm=new StackPanel{Spacing=12,Children={Heading("STA 网络"),Labeled("SSID",ssid),Labeled("密码",password)}};
        var apForm=new StackPanel{Spacing=12,Children={Heading("AP 热点"),Labeled("SSID",ap),Labeled("密码（留空为开放热点）",apPassword),Labeled("信道",channel),Labeled("最大连接数",maxClients)}};
        var wifiBlock=new StackPanel{Spacing=12,Children={wifi,Labeled("工作模式",mode),staForm,apForm}};
        void Update(){mode.IsEnabled=wifi.IsChecked==true;staForm.IsVisible=mode.IsEnabled&&mode.SelectedIndex is 0 or 2;apForm.IsVisible=mode.IsEnabled&&mode.SelectedIndex is 1 or 2;}
        wifi.IsCheckedChanged+=(_,_)=>Update();mode.SelectionChanged+=(_,_)=>Update();Update();
        var ble=new CheckBox{Content="启用 Bluetooth",IsChecked=project.EnableBluetooth,IsEnabled=chip.Bluetooth};
        var btMode=Choice(HardwareDatabase.Get(project.Target).Supports("BT_CLASSIC")?new[]{"BLE","Classic"}:new[]{"BLE"},w.BluetoothMode);
        var btName=Field(w.BluetoothName,320);var advertise=new CheckBox{Content="启用 BLE 广播",IsChecked=w.BleAdvertise};var gatt=new CheckBox{Content="生成自定义 GATT 读写服务",IsChecked=w.BleGattService};
        var serviceUuid=Field(w.BleServiceUuid,360);var characteristicUuid=Field(w.BleCharacteristicUuid,360);
        var bleForm=new StackPanel{Spacing=10,Children={Labeled("协议栈",btMode),Labeled("设备名称",btName),advertise,gatt,Labeled("服务 UUID",serviceUuid),Labeled("特征 UUID",characteristicUuid)}};
        void UpdateBluetooth(){bleForm.IsVisible=ble.IsChecked==true;bool isBle=btMode.SelectedIndex==0;advertise.IsEnabled=gatt.IsEnabled=isBle;serviceUuid.IsEnabled=characteristicUuid.IsEnabled=isBle&&gatt.IsChecked==true;}
        ble.IsCheckedChanged+=(_,_)=>UpdateBluetooth();btMode.SelectionChanged+=(_,_)=>UpdateBluetooth();gatt.IsCheckedChanged+=(_,_)=>UpdateBluetooth();UpdateBluetooth();
        wifiBlock.Children.Add(ble);wifiBlock.Children.Add(bleForm);wifiBlock.Children.Add(Button("应用无线配置",()=>
        {
            project.EnableWifi=wifi.IsChecked==true;project.EnableBluetooth=ble.IsChecked==true;w.WifiMode=mode.SelectedItem?.ToString()??"STA";w.StaSsid=ssid.Text??"";w.StaPassword=password.Text??"";w.ApSsid=ap.Text??"";w.ApPassword=apPassword.Text??"";w.ApChannel=channel.SelectedItem is int ch?ch:1;w.ApConnections=maxClients.SelectedItem is int n?n:4;
            w.BluetoothMode=btMode.SelectedItem?.ToString()??"BLE";w.BluetoothName=btName.Text??"";w.BleAdvertise=advertise.IsChecked==true;w.BleGattService=gatt.IsChecked==true;w.BleServiceUuid=serviceUuid.Text??"";w.BleCharacteristicUuid=characteristicUuid.Text??"";
            MarkChanged();DrawSystem();Validate();return Task.CompletedTask;
        }));
        wirelessSettings.Children.Add(Card(wifiBlock));
        if(HardwareDatabase.Get(project.Target).Supports("IEEE802154"))wirelessSettings.Children.Add(Sub("通过引脚与配置中的无线外设菜单选择 IEEE 802.15.4、Thread 或 Zigbee，具体协议栈取决于芯片及 SDK 版本。"));
    }

    private void DrawRtosObjects()
    {
        tasks.Children.Add(Heading("FreeRTOS 对象"));
        tasks.Children.Add(Button("新增对象",()=>{int i=0;while(project.RtosObjects.Any(r=>r.Name=="object"+i))i++;project.RtosObjects.Add(new(){Name="object"+i});MarkChanged();DrawTasks();Validate();return Task.CompletedTask;}));
        foreach(var item in project.RtosObjects.ToArray())
        {
            var name=Field(item.Name,180);var kind=Choice(SystemConfiguration.RtosKinds,item.Kind,180);var length=Field(item.Length.ToString(),120);var size=Field(item.ItemSize.ToString(),120);var initial=Field(item.InitialCount.ToString(),120);
            var period=new NumericUpDown{Value=item.PeriodMs,Minimum=10,Maximum=100000000,Increment=10,Width=160};
            var reload=new CheckBox{Content="周期自动重载",IsChecked=item.AutoReload};var start=new CheckBox{Content="初始化时启动",IsChecked=item.StartImmediately};
            var queueFields=new StackPanel{Spacing=8,Children={Labeled("数量 / 最大计数",length),Labeled("队列元素字节",size),Labeled("信号量初始数量",initial)}};
            var timerFields=new StackPanel{Spacing=8,Children={Labeled("定时周期 (ms)",period),reload,start}};
            var box=new StackPanel{Spacing=8,Children={Labeled("名称",name),Labeled("类型",kind),queueFields,timerFields}};
            void Update(){queueFields.IsVisible=kind.SelectedItem?.ToString()!="Timer";timerFields.IsVisible=!queueFields.IsVisible;}
            kind.SelectionChanged+=(_,_)=>Update();Update();
            box.Children.Add(Button("应用",()=>{if(!int.TryParse(length.Text,out int l)||!int.TryParse(size.Text,out int s)||!int.TryParse(initial.Text,out int i)){SetStatus("FreeRTOS 对象参数格式无效。");return Task.CompletedTask;}item.Name=name.Text??"";item.Kind=kind.SelectedItem?.ToString()??"Queue";item.Length=l;item.ItemSize=s;item.InitialCount=i;item.PeriodMs=(int)(period.Value??1000);item.AutoReload=reload.IsChecked==true;item.StartImmediately=start.IsChecked==true;MarkChanged();Validate();return Task.CompletedTask;}));
            box.Children.Add(QuietButton("删除",()=>{project.RtosObjects.Remove(item);MarkChanged();DrawTasks();Validate();return Task.CompletedTask;}));tasks.Children.Add(Card(box));
        }
    }

    private void DrawBusDevices(PeripheralConfig bus,StackPanel parent)
    {
        parent.Children.Add(Heading("总线附加设备"));
        parent.Children.Add(QuietButton("添加设备",()=>
        {
            var stored=project.Peripherals.FirstOrDefault(p=>p.Instance==bus.Instance);
            if(stored is null){stored=bus;project.Peripherals.Add(stored);}
            int i=1;while(stored.Devices.Any(d=>d.Name=="device"+i))i++;
            var device=new BusDeviceConfig{Name="device"+i};
            if(bus.Kind=="SPI")
            {
                int max=Math.Min(4,HardwareDatabase.Get(project.Target).Count("SPI_MAX_CS_NUM"));
                int cs=Enumerable.Range(1,Math.Max(0,max-1)).FirstOrDefault(n=>stored.Devices.All(d=>d.ChipSelect!=n));
                if(cs==0){SetStatus("没有可用的额外 SPI 片选资源。");return Task.CompletedTask;}
                if(!PinAllocator.TryAssign(project,[bus.Instance+"_CS"+cs],out string reason)){SetStatus(reason);return Task.CompletedTask;}
                device.ChipSelect=cs;device.SpeedHz=1000000;
            }
            else
            {
                device.Address=Enumerable.Range(8,112).FirstOrDefault(a=>a!=ConfigValidator.Number(bus,"DeviceAddress",80)&&stored.Devices.All(d=>d.Address!=a));
                if(device.Address==0){SetStatus("没有可用的 I2C 地址。");return Task.CompletedTask;}
            }
            stored.Devices.Add(device);MarkChanged();DrawPins();DrawPeripherals();Validate();return Task.CompletedTask;
        }));
        foreach(var device in bus.Devices.ToArray())
        {
            var name=Field(device.Name,180);var speed=Field(device.SpeedHz.ToString(),180);var address=Field(device.Address.ToString(),180);var tenBit=new CheckBox{Content="10 位地址",IsChecked=device.TenBitAddress};var mode=Choice(["0","1","2","3"],device.Mode.ToString(),180);
            var box=new StackPanel{Spacing=8,Children={Labeled("名称",name),Labeled("时钟频率 (Hz)",speed)}};
            if(bus.Kind=="I2C"){box.Children.Add(Labeled("设备地址（十进制）",address));box.Children.Add(tenBit);}else{box.Children.Add(Sub("片选信号：CS"+device.ChipSelect));box.Children.Add(Labeled("SPI 模式",mode));}
            box.Children.Add(Button("应用设备参数",()=>{if(!int.TryParse(speed.Text,out int hz)||!int.TryParse(address.Text,out int addr)){SetStatus("设备参数无效。");return Task.CompletedTask;}device.Name=name.Text??"";device.SpeedHz=hz;device.Address=addr;device.TenBitAddress=tenBit.IsChecked==true;device.Mode=mode.SelectedIndex;MarkChanged();Validate();return Task.CompletedTask;}));
            box.Children.Add(QuietButton("移除设备",()=>{if(bus.Kind=="SPI"&&project.Pins.Any(p=>p.Function==bus.Instance+"_CS"+device.ChipSelect&&p.Locked)){SetStatus("请先解除片选引脚锁定。");return Task.CompletedTask;}bus.Devices.Remove(device);if(bus.Kind=="SPI")project.Pins.RemoveAll(p=>p.Function==bus.Instance+"_CS"+device.ChipSelect);MarkChanged();DrawPins();DrawPeripherals();Validate();return Task.CompletedTask;}));
            parent.Children.Add(Card(box));
        }
    }

    private void DrawSdkSettings()
    {
        sdkSettings.Children.Clear();sdkSettings.Children.Add(Heading("SDK 参数浏览器"));
        sdkSettings.Children.Add(Sub("载入本机 ESP-IDF 的 Kconfig 定义。显示选项来源与条件，最终取值由官方构建系统解析。"));
        var filter=new TextBox{Watermark="搜索 CONFIG_ 名称或参数描述",Width=420};
        var list=new ListBox{Height=340};
        var options=Array.Empty<KconfigOption>();var filtered=Array.Empty<KconfigOption>();
        var detail=Sub("选择参数查看详情。");var count=Sub("");var value=new TextBox{Watermark="y / n / 数值 / 引号字符串",Width=320};
        void Filter(){string query=filter.Text??"";filtered=options.Where(o=>o.Name.Contains(query,StringComparison.OrdinalIgnoreCase)||o.Prompt.Contains(query,StringComparison.OrdinalIgnoreCase)).Take(400).ToArray();list.ItemsSource=filtered.Select(o=>$"{o.Name}  ·  {o.Prompt}").ToArray();count.Text=$"已载入 {options.Length} 项，显示 {filtered.Length} 项";}
        filter.TextChanged+=(_,_)=>Filter();
        KconfigOption? Selected()=>list.SelectedIndex>=0&&list.SelectedIndex<filtered.Length?filtered[list.SelectedIndex]:null;
        list.SelectionChanged+=(_,_)=>{if(Selected() is not {} selected)return;detail.Text=$"{selected.Name}\n{selected.Prompt}\n类型 {selected.Type} · 默认 {selected.Default}\n依赖 {selected.Dependencies}\n{selected.Source}";value.Text=project.Kconfig.GetValueOrDefault(selected.Name,"");};
        var load=Button("载入 SDK 配置",async()=>{var current=project;var sdk=current.SdkPath;var target=current.Target;count.Text="正在读取 SDK 配置…";options=(await Task.Run(()=>KconfigCatalog.Read(sdk,target))).ToArray();if(!ReferenceEquals(current,project))return;Filter();});
        sdkSettings.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Spacing=12,Children={filter,load}});sdkSettings.Children.Add(count);sdkSettings.Children.Add(list);sdkSettings.Children.Add(detail);sdkSettings.Children.Add(Labeled("覆盖值",value));
        sdkSettings.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Spacing=10,Children={Button("应用参数",()=>{if(Selected() is {} selected){project.Kconfig[selected.Name]=value.Text??"";MarkChanged();Validate();DrawSystem();}return Task.CompletedTask;}),QuietButton("恢复 SDK 默认",()=>{if(Selected() is {} selected){project.Kconfig.Remove(selected.Name);MarkChanged();Validate();DrawSystem();value.Text="";}return Task.CompletedTask;})}});
    }
}
