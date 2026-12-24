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

    // Resource search and editor switches within one view should not reparse the same
    // IOC repeatedly. Every project replacement or workspace rebuild invalidates the cache.
    private void ResetModeViewCache()
    {
        _modeViewProject=project;_modeViewCache.Clear();
        if(project is not null&&device is not null)
            foreach(var (instance,modes) in Stm32OfficialPeripheralEditing.ActiveModeMap(project,device.Peripherals.Select(i=>i.Instance)))
                _modeViewCache[instance]=modes;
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
    private static bool IsPeripheralSignal(string instance,string signal) =>
        signal.StartsWith(instance+"_",StringComparison.OrdinalIgnoreCase)||
        signal.StartsWith("S_"+instance+"_",StringComparison.OrdinalIgnoreCase);
    private bool IsPhysicalIo(string pin) => device?.Pins.Any(p=>p.IsIo&&!p.IsVirtual&&
        Stm32OfficialPinEditing.Same(p.Name,pin))==true;
    private int AssignedPeripheralPinCount(string instance,IReadOnlyDictionary<string,string> map) =>
        map.Count(p=>IsPeripheralSignal(instance,p.Value)&&IsPhysicalIo(p.Key));

    private string ModeSummary(Stm32OfficialIp ip, IReadOnlyList<string> modes)
    {
        int assigned=AssignedPeripheralPinCount(ip.Instance,PinAssignments);
        string state=modes.Count>0?string.Join(" / ",modes):assigned>0?"有引脚，模式待确认":"未启用";
        return state + $" · {assigned} 个引脚";
    }

    private ComboBox MakeModePicker(Stm32OfficialIp ip,IReadOnlyList<string> choices,
        IReadOnlyList<string> active,string id)
    {
        var combo=PinId(new ComboBox
        {
            ItemsSource=choices, PlaceholderText="选择工作模式",
            HorizontalAlignment=HorizontalAlignment.Stretch,
            IsEnabled=choices.Count>0&&!busy,
            SelectedItem=active.Count==1?choices.FirstOrDefault(m=>Stm32OfficialPinEditing.Same(m,active[0])):null
        },id);
        ToolTip.SetTip(combo,"选择模式后即由 STM32CubeMX 分配并校验引脚；冲突不会覆盖现有设置。");
        combo.SelectionChanged+=async (_,_) =>
        {
            if(combo.SelectedItem is string chosen && !active.Contains(chosen,StringComparer.OrdinalIgnoreCase))
                await ApplyPeripheralModeAsync(ip,chosen);
        };
        return combo;
    }

    private Button MakeModeDisable(Stm32OfficialIp ip,IReadOnlyList<string> active,string id)
    {
        var button=PinId(MakeButton("禁用此实例",()=>ApplyPeripheralModeAsync(ip,null)),id);
        button.IsEnabled=!busy&&!Stm32OfficialPinEditing.Same(ip.Name,GpioIpName)&&(active.Count>0||AssignedPeripheralPinCount(ip.Instance,PinAssignments)>0);
        button.HorizontalAlignment=HorizontalAlignment.Stretch;button.HorizontalContentAlignment=HorizontalAlignment.Center;
        ToolTip.SetTip(button,"仅在原厂校验确认能够安全移除此实例时提交；已锁定或手动配置的引脚优先保留。");
        return button;
    }

    private Control BuildResourceModeEditor(Stm32OfficialIp ip,IReadOnlyList<string> active)
    {
        var choices=Stm32OfficialPeripheralEditing.Modes(database,ip);
        var box=new StackPanel{Spacing=5, Margin=new Thickness(8,2,4,7)};
        box.Children.Add(PinId(Text(ModeSummary(ip,active)), "Stm32ResourceModeState-"+ip.Instance));
        if(choices.Count>0)
        {
            box.Children.Add(Text("选择工作模式即开始分配"));
            box.Children.Add(MakeModePicker(ip,choices,active,"Stm32ResourceMode-"+ip.Instance));
        }
        else box.Children.Add(Text("此实例没有可直接选择的官方模式。"));
        var disable=MakeModeDisable(ip,active,"Stm32ResourceDisable-"+ip.Instance);
        if(disable.IsEnabled)box.Children.Add(disable);
        return box;
    }

    private void ShowModeNotice(StackPanel stack,Stm32OfficialIp ip)
    {
        if(ReferenceEquals(project,_modeNoticeProject)&&Stm32OfficialPinEditing.Same(ip.Instance,_modeNoticeInstance)&&_modeNotice.Length>0)
            stack.Children.Add(PinId(new TextBlock{Text=_modeNotice,Foreground=Ui.Ink,TextWrapping=TextWrapping.Wrap,
                Margin=new Thickness(0,3,0,3)},"Stm32PeripheralModeNotice"));
    }

    private async Task ApplyPeripheralModeAsync(Stm32OfficialIp ip,string? mode)
    {
        if(busy||project is null||device is null||HoldForTrustZoneChoice())return;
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
        SetBusy(true);
        SetStatus($"正在通过 STM32CubeMX 配置 {ip.Instance} · {verb}，请等待官方分配和校验…");
        try
        {
            Action<string> progress=line=>Dispatcher.UIThread.Post(()=>SetStatus(Trim(line)));
            var change=_modeChangeOverride is {} run ? await run(snapshot,ip.Instance,mode,progress,cts.Token)
                : await engine.ChangePeripheralModeAsync(snapshot,ip.Instance,mode,progress,cts.Token);
            lastLog=change.Log;lastErrors=change.Errors;
            cts.Token.ThrowIfCancellationRequested();
            if(!ReferenceEquals(project,source)||fingerprint!=Stm32OfficialProjectStore.Fingerprint(source)||
               !(source.PinEditLocks??[]).SequenceEqual(snapshot.PinEditLocks??[],StringComparer.OrdinalIgnoreCase))
                notice="工程在运行期间已变更，官方结果未应用。";
            else if(!change.Succeeded||change.Project is not {} verified)
                notice="未更改工程："+(change.Errors.Count>0?string.Join("；",change.Errors.Select(e=>e.Trim().Equals("KO",StringComparison.OrdinalIgnoreCase)?"原厂未接受此模式，可能缺少可用引脚或存在模式冲突（原厂：KO）":e)):"原厂无法完成此配置，请检查冲突或已锁定引脚。");
            else if(string.IsNullOrWhiteSpace(verified.VerifiedIoc)||verified.VerifiedFingerprint!=Stm32OfficialProjectStore.Fingerprint(verified))
                notice="原厂未返回当前配置的有效校验结果，工程未更改。";
            else
            {
                undo.Push(Stm32OfficialProjectStore.Clone(source));redo.Clear();
                project=verified;dirty=true;
                var after=Stm32OfficialPinEditing.Assignments(verified);
                var newPins=after.Where(x=>IsPeripheralSignal(ip.Instance,x.Value)&&IsPhysicalIo(x.Key)&&
                    (!before.TryGetValue(x.Key,out var old)||!Stm32OfficialPinEditing.Same(old,x.Value))).Select(x=>x.Key).ToArray();
                var removed=before.Where(x=>IsPeripheralSignal(ip.Instance,x.Value)&&IsPhysicalIo(x.Key)&&
                    (!after.TryGetValue(x.Key,out var current)||!Stm32OfficialPinEditing.Same(current,x.Value))).Select(x=>x.Key).ToArray();
                var currentModes=ConfirmedModes(ip.Instance);
                notice=$"{ip.Instance} 已通过官方校验："+(currentModes.Count==0?"当前无已确认模式":string.Join(" / ",currentModes));
                if(newPins.Length>0)notice+="；自动分配 "+string.Join("、",newPins);
                if(removed.Length>0)notice+="；移除 "+string.Join("、",removed);
                notice+="。";
            }
        }
        catch(OperationCanceledException){notice="已取消，工程未更改。";}
        catch(Exception ex){lastErrors=[ex.Message];lastLog=ex.ToString();notice="未更改工程："+ex.Message;}
        finally
        {
            operation=null;cts.Dispose();SetBusy(false);
            _modeNoticeProject=project;_modeNoticeInstance=ip.Instance;_modeNotice=notice;
            // Rebuild from the confirmed snapshot after both success and refusal. The existing
            // package camera and the selected pad are retained; the mode picker restores actual state.
            RefreshWorkspace();
            SetStatus(notice);
        }
    }
}
