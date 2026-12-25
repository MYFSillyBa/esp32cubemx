using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    // Test seam for the transaction boundary; the production path always uses CubeMX.
    private Func<Stm32OfficialProject,string,string?,Action<string>?,CancellationToken,Task<Stm32PeripheralModeChange>>? _modeChangeOverride = null;
    private Stm32OfficialProject? _modeNoticeProject;
    private string? _modeNoticeInstance;
    private string _modeNotice = "";

    private Stm32OfficialProject? _modeViewProject;
    private readonly Dictionary<string,IReadOnlyList<string>> _modeViewCache=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,string[]> _sharedSignalCache=new(StringComparer.OrdinalIgnoreCase);
    private static string[] SharedSignals(IReadOnlyDictionary<string,string> values,string signal)
    {
        string key="SH."+signal+".";
        if(!int.TryParse(values.GetValueOrDefault(key+"ConfNb"),out int count)||count is <1 or >16)return [];
        return Enumerable.Range(0,count).Select(i=>values.GetValueOrDefault(key+i,"").Split(',')[0]).Where(s=>s.Length>0).Distinct().ToArray();
    }

    // Resource search and editor switches within one view should not reparse the same
    // IOC repeatedly. Every project replacement or workspace rebuild invalidates the cache.
    private void ResetModeViewCache()
    {
        _modeViewProject=project;_modeViewCache.Clear();_sharedSignalCache.Clear();
        if(project is not null&&device is not null){
            var ioc=Stm32IocDocument.Parse(string.IsNullOrEmpty(project.VerifiedIoc)?project.InitialIoc:project.VerifiedIoc);
            foreach(var group in ioc.Keys.Where(k=>k.StartsWith("SH.",StringComparison.Ordinal)&&k.EndsWith(".ConfNb",StringComparison.Ordinal)).Select(k=>k[3..^7]))
                _sharedSignalCache[group]=SharedSignals(ioc,group);
            foreach(var (instance,modes) in Stm32OfficialPeripheralEditing.ActiveModeMap(project,device.Peripherals.Select(i=>i.Instance)))
                _modeViewCache[instance]=modes;
        }
    }
    private IReadOnlyList<string> ConfirmedModes(string instance)
    {
        if(project is null)return [];
        if(!ReferenceEquals(_modeViewProject,project))ResetModeViewCache();
        if(!_modeViewCache.TryGetValue(instance,out var modes))
            _modeViewCache[instance]=modes=Stm32OfficialPeripheralEditing.ActiveModes(project,instance);
        return modes;
    }

    // CubeMX can encode peripheral pins as a shared signal S_TIMx_... rather than
    // TIMx_..., and it can add virtual VP_ entries. Only actual I/O pads count here.
    private bool IsPeripheralSignal(string instance,string signal,Stm32OfficialProject? snapshot=null)
    {
        if(signal.StartsWith(instance+"_",StringComparison.OrdinalIgnoreCase)||signal.StartsWith("S_"+instance+"_",StringComparison.OrdinalIgnoreCase))return true;
        if(!signal.StartsWith("ADCx_IN",StringComparison.Ordinal))return false;
        string[] group;
        if(snapshot!=null&&!ReferenceEquals(snapshot,project)){
            var values=Stm32IocDocument.Parse(string.IsNullOrEmpty(snapshot.VerifiedIoc)?snapshot.InitialIoc:snapshot.VerifiedIoc);
            group=SharedSignals(values,signal);
        }else{
            if(!ReferenceEquals(_modeViewProject,project))ResetModeViewCache();
            group=_sharedSignalCache.GetValueOrDefault(signal)??[];
        }
        return group.Any(x=>x.StartsWith(instance+"_",StringComparison.OrdinalIgnoreCase));
    }
    private string ViewSignal(string signal)
    {
        if(!signal.StartsWith("ADCx_IN",StringComparison.Ordinal))return signal;
        if(!ReferenceEquals(_modeViewProject,project))ResetModeViewCache();
        return _sharedSignalCache.TryGetValue(signal,out var actual)&&actual.Length>0?string.Join(" / ",actual):signal;
    }
    private bool IsPhysicalIo(string pin) => device?.Pins.Any(p=>p.IsIo&&!p.IsVirtual&&
        Stm32OfficialPinEditing.Same(p.Name,pin))==true;
    private int AssignedPeripheralPinCount(string instance,IReadOnlyDictionary<string,string> map) =>
        map.Count(p=>IsPeripheralSignal(instance,p.Value)&&IsPhysicalIo(p.Key));

    private string ModeSummary(Stm32OfficialIp ip, IReadOnlyList<string> modes)
    {
        int assigned=AssignedPeripheralPinCount(ip.Instance,PinAssignments);
        string state=modes.Count>0?string.Join(" / ",modes.Select(m=>Stm32ChineseUi.WithToken(Stm32ChineseUi.Mode(m),m))):assigned>0?"有引脚，模式待确认":"未启用";
        return state + $" · {assigned} 个引脚"+(PendingMode(ip.Instance) is {} pending?$"\n待处理：{pending}（未生效）":"");
    }

    private ComboBox MakeModePicker(Stm32OfficialIp ip,IReadOnlyList<string> choices,
        IReadOnlyList<string> active,string id)
    {
        var queued=PendingMode(ip.Instance);
        var combo=PinId(new ComboBox
        {
            ItemsSource=choices, PlaceholderText="选择工作模式",
            HorizontalAlignment=HorizontalAlignment.Stretch,
            IsEnabled=choices.Count>0&&!busy,
            SelectedItem=queued is not null?choices.FirstOrDefault(m=>Stm32OfficialPinEditing.Same(m,queued)):active.Count==1?choices.FirstOrDefault(m=>Stm32OfficialPinEditing.Same(m,active[0])):null
        },id);
        ToolTip.SetTip(combo,Queueing(ip)?"批量模式：选择只登记待处理，统一应用前不会分配引脚。":"选择模式后即由本地器件规则分配并校验引脚；冲突不会覆盖现有设置。");
        combo.SelectionChanged+=async (_,_) =>
        {
            if(busy||combo.SelectedItem is not string chosen)return;
            if(Queueing(ip))QueuePeripheralMode(ip,chosen,active);
            else if(!active.Contains(chosen,StringComparer.OrdinalIgnoreCase))await ApplyPeripheralModeAsync(ip,chosen);
        };
        return combo;
    }

    private Button MakeModeDisable(Stm32OfficialIp ip,IReadOnlyList<string> active,string id)
    {
        var button=PinId(MakeButton("禁用此实例",()=>ApplyPeripheralModeAsync(ip,null)),id);
        button.IsEnabled=!busy&&!Stm32OfficialPinEditing.Same(ip.Name,GpioIpName)&&(active.Count>0||AssignedPeripheralPinCount(ip.Instance,PinAssignments)>0);
        button.HorizontalAlignment=HorizontalAlignment.Stretch;button.HorizontalContentAlignment=HorizontalAlignment.Center;
        ToolTip.SetTip(button,"仅在本地校验确认能够安全移除此实例时提交；已锁定或手动配置的引脚优先保留。");
        return button;
    }

    private void ShowModeNotice(StackPanel stack,Stm32OfficialIp ip)
    {
        if(ReferenceEquals(project,_modeNoticeProject)&&Stm32OfficialPinEditing.Same(ip.Instance,_modeNoticeInstance)&&_modeNotice.Length>0)
            stack.Children.Add(PinId(new TextBlock{Text=_modeNotice,Foreground=Ui.Ink,TextWrapping=TextWrapping.Wrap,
                Margin=new Thickness(0,3,0,3)},"Stm32PeripheralModeNotice"));
    }

    private async Task ApplyPeripheralModeAsync(Stm32OfficialIp ip,string? mode,string? group=null,string? resetOnlyMode=null)
    {
        if(busy||project is null||device is null||HoldForTrustZoneChoice())return;
        if(GuardPendingModes("单项配置或禁用外设")){RefreshBatchQueue();return;}
        var source=project;
        var active=ConfirmedModes(ip.Instance);
        if(mode is not null&&active.Contains(mode,StringComparer.OrdinalIgnoreCase))return;
        if(mode is not null&&!Stm32OfficialPeripheralEditing.Modes(database,ip).Contains(mode,StringComparer.OrdinalIgnoreCase))
        {SetStatus("此模式不在当前设备的公开官方模式中。");return;}
        var snapshot=Stm32OfficialProjectStore.Clone(source);
        string fingerprint=Stm32OfficialProjectStore.Fingerprint(source);
        var before=Stm32OfficialPinEditing.Assignments(source);
        var cts=new CancellationTokenSource(); operation=cts;
        string verb=mode is null?"禁用":mode;
        string notice="";
        selectedIp=ip.Instance;_inspectorIndex=1;
        SetBusy(true,true);
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        string phase="准备本地配置";
        void UpdateProgress()=>statusText.Text=$"{ip.Instance} · {verb} · {phase}（{(int)elapsed.Elapsed.TotalSeconds}秒，可查看/缩放图或取消）";
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        timer.Tick+=(_,_)=>UpdateProgress();UpdateProgress();timer.Start();
        try
        {
            Action<string> progress=line=>Dispatcher.UIThread.Post(()=>
            {
                if(line.StartsWith("config load",StringComparison.OrdinalIgnoreCase)||line.StartsWith("load ",StringComparison.OrdinalIgnoreCase))phase="加载工程";
                else if(line.StartsWith("set mode",StringComparison.OrdinalIgnoreCase)||line.StartsWith("reset mode",StringComparison.OrdinalIgnoreCase))phase="配置模式与引脚";
                else if(line.StartsWith("get mode active",StringComparison.OrdinalIgnoreCase))phase="核对实际活动模式";
                else if(line.StartsWith("config saveext",StringComparison.OrdinalIgnoreCase))phase="读取本地配置结果";
                if(busy)UpdateProgress();
            });
            Stm32PeripheralModeChange change;
            if(group is not null)
                change=_systemModeChangeOverride is {} mock ? await mock(snapshot,ip.Instance,group,mode,resetOnlyMode,progress,cts.Token):
                    resetOnlyMode is not null?await engine.ResetPeripheralGroupOptionAsync(snapshot,ip.Instance,group,resetOnlyMode,progress,cts.Token):
                    await engine.ChangePeripheralGroupAsync(snapshot,ip.Instance,group,mode,progress,cts.Token);
            else change=_modeChangeOverride is {} run ? await run(snapshot,ip.Instance,mode,progress,cts.Token)
                : await engine.ChangePeripheralModeAsync(snapshot,ip.Instance,mode,progress,cts.Token);
            lastLog=change.Log;lastErrors=change.Errors;
            cts.Token.ThrowIfCancellationRequested();
            if(!ReferenceEquals(project,source)||fingerprint!=Stm32OfficialProjectStore.Fingerprint(source)||
               !(source.PinEditLocks??[]).SequenceEqual(snapshot.PinEditLocks??[],StringComparer.OrdinalIgnoreCase))
                notice="工程在运行期间已变更，本地结果未应用。";
            else if(!change.Succeeded||change.Project is not {} verified)
                notice="未更改工程："+(change.Errors.Count>0?string.Join("；",change.Errors.Select(e=>e.Trim().Equals("KO",StringComparison.OrdinalIgnoreCase)?"本地引擎未接受此模式，可能缺少可用引脚或存在模式冲突（KO）":e)):"本地引擎无法完成此配置，请检查冲突或已锁定引脚。");
            else if(string.IsNullOrWhiteSpace(verified.VerifiedIoc)||verified.VerifiedFingerprint!=Stm32OfficialProjectStore.Fingerprint(verified))
                notice="未返回当前配置的有效校验结果，工程未更改。";
            else
            {
                undo.Push(Stm32OfficialProjectStore.Clone(source));redo.Clear();
                project=verified;dirty=true;
                var after=Stm32OfficialPinEditing.Assignments(verified);
                var newPins=after.Where(x=>IsPeripheralSignal(ip.Instance,x.Value)&&IsPhysicalIo(x.Key)&&
                    (!before.TryGetValue(x.Key,out var old)||!Stm32OfficialPinEditing.Same(old,x.Value))).Select(x=>x.Key).ToArray();
                var removed=before.Where(x=>IsPeripheralSignal(ip.Instance,x.Value,source)&&IsPhysicalIo(x.Key)&&
                    (!after.TryGetValue(x.Key,out var current)||!Stm32OfficialPinEditing.Same(current,x.Value))).Select(x=>x.Key).ToArray();
                var currentModes=ConfirmedModes(ip.Instance);
                notice=$"{ip.Instance} 已通过本地校验："+(currentModes.Count==0?"当前无已确认模式":string.Join(" / ",currentModes));
                if(newPins.Length>0)notice+="；自动分配 "+string.Join("、",newPins);
                if(removed.Length>0)notice+="；移除 "+string.Join("、",removed);
                notice+="。";
            }
        }
        catch(OperationCanceledException){notice="已取消，工程未更改。";}
        catch(Exception ex){lastErrors=[ex.Message];lastLog=ex.ToString();notice="未更改工程："+ex.Message;}
        finally
        {
            timer.Stop();operation=null;cts.Dispose();SetBusy(false);
            _modeNoticeProject=project;_modeNoticeInstance=ip.Instance;_modeNotice=notice;
            // Rebuild from the confirmed snapshot after both success and refusal. The existing
            // package camera and the selected pad are retained; the mode picker restores actual state.
            RefreshWorkspace();
            SetStatus(notice);
        }
    }
}
