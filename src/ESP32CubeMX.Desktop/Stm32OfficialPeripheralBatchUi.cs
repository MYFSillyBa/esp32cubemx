using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    // The queue is a UI-only draft, never part of the .stmx action log or confirmed pinout.
    private bool _batchModeEnabled;
    private readonly Dictionary<string,Stm32PeripheralModeRequest> _pendingModes=new(StringComparer.OrdinalIgnoreCase);
    private const int MaxQueuedModes=32;
    private string _batchNotice="";
    private TextBlock? _batchNoticeText;
    private Action? _refreshBatchQueueView;
    private Func<Stm32OfficialProject,IReadOnlyList<Stm32PeripheralModeRequest>,Action<string>?,CancellationToken,Task<Stm32PeripheralModeChange>>? _batchModeChangeOverride=null;

    private static bool CanQueueMode(Stm32OfficialIp ip) =>
        Stm32CubeMxEngine.CanBatchMode(ip)&&!IsSystemIp(ip)&&ResourceCategory(ip).Order!=5&&!Stm32OfficialPinEditing.Same(ip.Name,GpioIpName);
    private bool Queueing(Stm32OfficialIp ip)=>_batchModeEnabled&&CanQueueMode(ip);
    private string? PendingMode(string instance)=>_pendingModes.TryGetValue(instance,out var item)?item.Mode:null;
    private bool HasPendingModes=>_pendingModes.Count>0;
    private string BatchTitleSuffix=>HasPendingModes?$" · {_pendingModes.Count} 项待处理":"";

    private void ResetBatchModeState()
    {
        _batchModeEnabled=false;_pendingModes.Clear();_batchNotice="";
        _batchNoticeText=null;_refreshBatchQueueView=null;
    }
    private void BatchNotice(string message)
    {
        _batchNotice=message;
        if(_batchNoticeText is {} text)text.Text=message;
        SetStatus(message);
    }
    private bool GuardPendingModes(string operationName)
    {
        if(!HasPendingModes)return false;
        BatchNotice($"仍有 {_pendingModes.Count} 项批量模式待处理；请先应用或清空队列，再{operationName}。");
        return true;
    }
    private void RefreshBatchQueue()
    {
        if(project is null)return;
        Title=$"SECubemx — {project.Name}{(dirty?" *":"")}"+BatchTitleSuffix;
        if(activePage=="pins"&&_refreshBatchQueueView is {} refresh)refresh();
        else RefreshWorkspace();
    }

    private void QueuePeripheralMode(Stm32OfficialIp ip,string mode,IReadOnlyList<string> active)
    {
        if(busy||project is null||device is null||!Queueing(ip))return;
        if(!Stm32OfficialPeripheralEditing.Modes(database,ip).Contains(mode,StringComparer.OrdinalIgnoreCase))return;
        if(active.Contains(mode,StringComparer.OrdinalIgnoreCase))
        {
            if(_pendingModes.Remove(ip.Instance))
            {
                BatchNotice($"{ip.Instance} 已恢复当前活动模式，移除了待处理项。");
                RefreshBatchQueue();
            }
            return;
        }
        if(!_pendingModes.ContainsKey(ip.Instance)&&_pendingModes.Count>=MaxQueuedModes)
        {
            BatchNotice($"最多同时登记 {MaxQueuedModes} 项，请先应用或移除部分队列。");
            RefreshBatchQueue();return;
        }
        _pendingModes[ip.Instance]=new(ip.Instance,mode);
        BatchNotice($"{ip.Instance} → {mode} 已加入待处理队列，尚未分配或校验引脚。");
        RefreshBatchQueue();
    }

    private Control BuildBatchModePanel()
    {
        var panel=new StackPanel{Spacing=5};
        var toggle=PinId(new CheckBox{Content="批量配置外设",IsChecked=_batchModeEnabled,FontSize=12,
            IsEnabled=!busy},"Stm32BatchModeToggle");
        ToolTip.SetTip(toggle,"连续选择多个普通外设模式，然后一次执行原生引脚分配。默认单项即时校验。");
        toggle.Click+=(_,_) =>
        {
            if(busy)return;
            if(toggle.IsChecked!=true&&GuardPendingModes("关闭批量模式")){toggle.IsChecked=true;return;}
            _batchModeEnabled=toggle.IsChecked==true;
            BatchNotice(_batchModeEnabled?"批量开启：依次选择多个普通外设模式，最后统一应用。":"普通模式：选择一项立即本地校验。");
            RefreshBatchQueue();
        };
        panel.Children.Add(toggle);
        if(!_batchModeEnabled&&!HasPendingModes)return panel;

        panel.Children.Add(PinId(Text($"待处理 {_pendingModes.Count} / {MaxQueuedModes}（未生效）"),"Stm32BatchModeCount"));
        if(HasPendingModes)
        {
            var list=new StackPanel{Spacing=3};
            foreach(var entry in _pendingModes.Values)
            {
                var row=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=5};
                var caption=new TextBlock{Text=entry.Instance+" · "+entry.Mode,FontSize=12,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
                row.Children.Add(caption);
                var remove=PinId(MakeButton("移除",()=>
                {
                    if(!busy&&_pendingModes.Remove(entry.Instance))
                    {BatchNotice($"已移除 {entry.Instance} 待处理项。");RefreshBatchQueue();}
                    return Task.CompletedTask;
                }),"Stm32BatchRemove-"+entry.Instance);
                remove.Padding=new Thickness(5,3);remove.FontSize=12;remove.IsEnabled=!busy;
                Grid.SetColumn(remove,1);row.Children.Add(remove);list.Children.Add(row);
            }
            var scroll=Scroll(list);scroll.MaxHeight=125;panel.Children.Add(scroll);
        }
        else panel.Children.Add(Text("选模式只登记待处理，不会立即启动引擎。"));

        var actions=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=4};
        var apply=PinId(MakeButton("统一应用",ApplyBatchPeripheralModesAsync,true),"Stm32BatchModeApply");
        apply.HorizontalAlignment=HorizontalAlignment.Stretch;apply.HorizontalContentAlignment=HorizontalAlignment.Center;
        apply.IsEnabled=HasPendingModes&&!busy;apply.Padding=new Thickness(5,5);
        actions.Children.Add(apply);
        var clear=PinId(MakeButton("清空",()=>
        {
            if(!busy&&HasPendingModes)
            {_pendingModes.Clear();BatchNotice("已清空待处理队列，现有工程未更改。");RefreshBatchQueue();}
            return Task.CompletedTask;
        }),"Stm32BatchModeClear");
        clear.IsEnabled=HasPendingModes&&!busy;clear.Padding=new Thickness(7,5);Grid.SetColumn(clear,1);actions.Children.Add(clear);
        panel.Children.Add(actions);
        _batchNoticeText=PinId(new TextBlock{Text=_batchNotice,FontSize=11.5,Foreground=Ui.Muted,TextWrapping=TextWrapping.Wrap},"Stm32BatchModeNotice");
        var noticeScroll=Scroll(_batchNoticeText);noticeScroll.MaxHeight=74;panel.Children.Add(noticeScroll);
        return new Border{Background=Ui.Subtle,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(5),
            Padding=new Thickness(7),Child=panel};
    }

    private async Task ApplyBatchPeripheralModesAsync()
    {
        if(busy||project is null||device is null||!HasPendingModes||HoldForTrustZoneChoice())return;
        var source=project;
        var requests=_pendingModes.Values.ToArray();
        var snapshot=Stm32OfficialProjectStore.Clone(source);
        var fingerprint=Stm32OfficialProjectStore.Fingerprint(source);
        var locks=(source.PinEditLocks??[]).ToArray();
        using var cts=new CancellationTokenSource();operation=cts;
        string notice="",phase="准备本地配置";
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        SetBusy(true,true);
        void Progress()=>BatchNotice($"正在统一验证 {requests.Length} 项 · {phase}（{(int)elapsed.Elapsed.TotalSeconds}秒）。确认前只显示现有引脚。");
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        timer.Tick+=(_,_)=>Progress();Progress();timer.Start();
        try
        {
            Action<string> progress=line=>Dispatcher.UIThread.Post(()=>
            {
                if(line.StartsWith("config load",StringComparison.OrdinalIgnoreCase)||line.StartsWith("load ",StringComparison.OrdinalIgnoreCase))phase="加载工程";
                else if(line.StartsWith("set mode",StringComparison.OrdinalIgnoreCase))phase="逐项配置模式";
                else if(line.StartsWith("get mode active",StringComparison.OrdinalIgnoreCase))phase="核对活动模式";
                else if(line.StartsWith("config saveext",StringComparison.OrdinalIgnoreCase))phase="回读全部配置";
                if(busy&&operation==cts)Progress();
            });
            var change=_batchModeChangeOverride is {} run ? await run(snapshot,requests,progress,cts.Token)
                : await engine.ChangePeripheralModesAsync(snapshot,requests,progress,cts.Token);
            lastLog=change.Log;lastErrors=change.Errors;
            cts.Token.ThrowIfCancellationRequested();
            if(!ReferenceEquals(project,source)||fingerprint!=Stm32OfficialProjectStore.Fingerprint(source)||
               !(source.PinEditLocks??[]).SequenceEqual(locks,StringComparer.OrdinalIgnoreCase))
                notice="工程在运行期间已变化；整批结果未应用，队列保留。";
            else if(!change.Succeeded||change.Project is not {} verified)
                notice="统一应用失败，工程未更改；队列保留："+(change.Errors.Count>0?string.Join("；",change.Errors):"本地配置不支持此模式或引脚冲突。");
            else if(!Stm32OfficialPinEditing.Same(verified.DeviceId,source.DeviceId)||string.IsNullOrWhiteSpace(verified.VerifiedIoc)||
                    verified.VerifiedFingerprint!=Stm32OfficialProjectStore.Fingerprint(verified)||
                    requests.Any(r=>!Stm32OfficialPeripheralEditing.ActiveModes(verified,r.Instance).Contains(r.Mode,StringComparer.OrdinalIgnoreCase)))
                notice="统一应用未得到完整原生结果，工程未更改；队列保留。";
            else
            {
                undo.Push(Stm32OfficialProjectStore.Clone(source));redo.Clear();
                project=verified;dirty=true;
                _pendingModes.Clear();
                notice=$"已统一校验 {requests.Length} 项外设，显示实际引脚和活动模式；可继续登记下一批。";
            }
        }
        catch(OperationCanceledException){notice="已取消统一应用；原工程未更改，待处理队列保留。";}
        catch(Exception ex){lastErrors=[ex.Message];lastLog=ex.ToString();notice="统一应用失败，队列保留："+ex.Message;}
        finally
        {
            timer.Stop();operation=null;SetBusy(false);
            _batchNotice=notice;RefreshWorkspace();BatchNotice(notice);
        }
    }
}
