using Avalonia.Controls;
using Avalonia.Threading;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    // Tests exercise the real controls and inject a deterministic official-snapshot transaction.
    // Production uses only the C# RCC evaluator; never starts the vendor executable.
    private Func<Stm32OfficialProject,Stm32OfficialAction,Action<string>?,CancellationToken,Task<Stm32ClockChange>>? _clockChangeOverride = null;
    private Stm32OfficialProject? _clockNoticeProject;
    private string _clockNotice="";
    private string? _clockRestoreFocusId;
    private TextBlock? _clockNote;
    private Stm32OfficialClockView? _clockView;
    private Button? _clockValidateButton,_clockResolveButton;

    private void PauseClockEditors()
    {
        if(activePage!="clock")return;
        _clockView?.SetEditingEnabled(false);
        if(_clockValidateButton is not null)_clockValidateButton.IsEnabled=false;
        if(_clockResolveButton is not null)_clockResolveButton.IsEnabled=false;
    }

    private string ClockNoteText()
    {
        string state=IsVerified
            ?"本地 C# 时钟树。修改输入或在可调输出中输入目标频率，按回车后自动计算。"
            :"有待校验修改；现在显示上次保存的快照，未求得的频率不推测。";
        return ReferenceEquals(_clockNoticeProject,project)&&_clockNotice.Length>0?_clockNotice+"\n"+state:state;
    }

    private void ClockStatus(string message)
    {
        _clockNoticeProject=project;_clockNotice=message;
        if(activePage=="clock"&&_clockNote is not null)_clockNote.Text=ClockNoteText();
        SetStatus(message);
    }

    private static Stm32ClockChange NativeClockResult(Stm32OfficialProject snapshot,string ioc)
    {
        snapshot.ValidationSource="Native";snapshot.InitialIoc=snapshot.VerifiedIoc=ioc;snapshot.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(snapshot);
        return new(true,snapshot,"SECubemx 本地 C# RCC 计算。",[]);
    }
    private Task<Stm32ClockChange> RunClockChangeAsync(Stm32OfficialProject snapshot,Stm32OfficialAction action,Action<string>? progress,CancellationToken token)
    {
        if(_clockChangeOverride is {} run)return run(snapshot,action,progress,token);
        var d=device??throw new InvalidOperationException("请先选择器件。");
        return Task.Run(()=>{
            token.ThrowIfCancellationRequested();
            if(snapshot.Actions.Count!=0)throw new InvalidDataException("请先在本地校验待应用配置，再进行时钟计算。");
            var ioc=string.IsNullOrEmpty(snapshot.VerifiedIoc)?snapshot.InitialIoc:snapshot.VerifiedIoc;
            var result=Stm32NativeClock.ApplyAction(database,d,ioc,action);token.ThrowIfCancellationRequested();
            return NativeClockResult(snapshot,result);
        },token);
    }
    private bool ClockSourceUnchanged(Stm32OfficialProject source,string fingerprint,IReadOnlyList<string> locks) =>
        ReferenceEquals(project,source)&&Stm32OfficialProjectStore.Fingerprint(source)==fingerprint&&
        (source.PinEditLocks??[]).SequenceEqual(locks,StringComparer.OrdinalIgnoreCase);

    private bool AdoptClockResult(Stm32OfficialProject source,Stm32ClockChange result, out string error)
    {
        lastLog=result.Log;lastErrors=result.Errors;
        if(!result.Succeeded||result.Project is not {} verified)
        {
            error=result.Errors.Count>0?string.Join("；",result.Errors):"本地时钟引擎未接受此设置。";
            return false;
        }
        if(string.IsNullOrWhiteSpace(verified.VerifiedIoc)||verified.VerifiedFingerprint!=Stm32OfficialProjectStore.Fingerprint(verified))
        {
            error="未收到完整的本地时钟快照。";
            return false;
        }
        if(!string.Equals(verified.DeviceId,source.DeviceId,StringComparison.OrdinalIgnoreCase))
        {error="时钟计算返回的器件不一致。";return false;}
        undo.Push(Stm32OfficialProjectStore.Clone(source));redo.Clear();
        project=verified;dirty=true;
        error="";
        return true;
    }

    // Shared by diagram inputs, mux/enum/checkbox controls, clock resolve, and RCC system configuration.
    private async Task ApplyClockChangeAsync(Stm32OfficialAction action,string? focusId=null)
    {
        if(project is null||device is null||busy||HoldForTrustZoneChoice())return;
        if(action.Kind==Stm32OfficialActionKind.Mode && action.Target=="RCC"){
            var ip=device.Peripherals.FirstOrDefault(p=>p.Instance=="RCC");
            if(ip!=null)await ApplyPeripheralModeAsync(ip,action.Name);
            return;
        }
        var source=project;
        var snapshot=Stm32OfficialProjectStore.Clone(source);
        var before=Stm32OfficialProjectStore.Fingerprint(source);
        var locks=(source.PinEditLocks??[]).ToArray();
        using var cts=new CancellationTokenSource();operation=cts;
        string label=action.Kind==Stm32OfficialActionKind.ClockResolve?"解析时钟":
            action.Name.Length>0?action.Name:action.Target;
        string message="";
        selectedClock=action.Target;
        SetBusy(true,true);
        PauseClockEditors();
        ClockStatus($"正在本地计算 {label} 及关联时钟，请等待；当前仍显示上一次计算结果。");
        try
        {
            Action<string> progress=line=>SetStatus(Trim(line));
            var result=await RunClockChangeAsync(snapshot,action,progress,cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if(!ClockSourceUnchanged(source,before,locks))
                message="工程已变化，未应用先前的时钟结果。";
            else if(!AdoptClockResult(source,result,out var error))
                message="时钟配置未更改："+error;
            else
                message=$"{label} 已通过本地校验，关联时钟全部重新绑定。";
        }
        catch(OperationCanceledException){message="已取消时钟计算，工程未更改。";}
        catch(Exception ex){lastErrors=[ex.Message];lastLog=ex.ToString();message="时钟计算失败，工程未更改："+ex.Message;}
        finally
        {
            operation=null;SetBusy(false);
            _clockNoticeProject=project;_clockNotice=message;_clockRestoreFocusId=focusId;
            RefreshWorkspace();
            ClockStatus(message);
        }
    }
}
