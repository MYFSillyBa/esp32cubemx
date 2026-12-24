using Avalonia.Controls;
using Avalonia.Threading;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    // Tests exercise the real controls and inject a deterministic official-snapshot transaction.
    // Production always calls the local STM32CubeMX engine.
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
            ?"官方时钟快照。编辑任一数值或时钟源后自动校验并重新计算整棵树。"
            :"当前工程有未校验修改；图示最后官方快照或导入值，未确认派生频率不猜测。下一次合法编辑会一并校验。";
        return ReferenceEquals(_clockNoticeProject,project)&&_clockNotice.Length>0?_clockNotice+"\n"+state:state;
    }

    private void ClockStatus(string message)
    {
        _clockNoticeProject=project;_clockNotice=message;
        if(activePage=="clock"&&_clockNote is not null)_clockNote.Text=ClockNoteText();
        SetStatus(message);
    }

    private Task<Stm32ClockChange> RunClockChangeAsync(Stm32OfficialProject snapshot,Stm32OfficialAction action,
        Action<string>? progress,CancellationToken token) =>
        _clockChangeOverride is {} run ? run(snapshot,action,progress,token):engine.ChangeClockAsync(snapshot,action,progress,token);

    private bool ClockSourceUnchanged(Stm32OfficialProject source,string fingerprint,IReadOnlyList<string> locks) =>
        ReferenceEquals(project,source)&&Stm32OfficialProjectStore.Fingerprint(source)==fingerprint&&
        (source.PinEditLocks??[]).SequenceEqual(locks,StringComparer.OrdinalIgnoreCase);

    private bool AdoptClockResult(Stm32OfficialProject source,Stm32ClockChange result, out string error)
    {
        lastLog=result.Log;lastErrors=result.Errors;
        if(!result.Succeeded||result.Project is not {} verified)
        {
            error=result.Errors.Count>0?string.Join("；",result.Errors):"原厂未接受此时钟配置。";
            return false;
        }
        if(string.IsNullOrWhiteSpace(verified.VerifiedIoc)||verified.VerifiedFingerprint!=Stm32OfficialProjectStore.Fingerprint(verified))
        {
            error="未收到当前配置的完整官方校验快照。";
            return false;
        }
        if(!string.Equals(verified.DeviceId,source.DeviceId,StringComparison.OrdinalIgnoreCase))
        {error="原厂返回的器件不一致。";return false;}
        undo.Push(Stm32OfficialProjectStore.Clone(source));redo.Clear();
        project=verified;dirty=true;
        error="";
        return true;
    }

    // Shared by diagram inputs, mux/enum/checkbox controls, clock resolve, and RCC system configuration.
    private async Task ApplyClockChangeAsync(Stm32OfficialAction action,string? focusId=null)
    {
        if(project is null||device is null||busy||HoldForTrustZoneChoice())return;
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
        ClockStatus($"正在通过 STM32CubeMX 计算 {label} 及关联时钟，请等待；当前仍显示上一份官方结果。");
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
                message=$"{label} 已通过官方校验，关联时钟全部重新绑定。";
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
