
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    private async Task ResolveClockTargetAsync(Stm32OfficialClockGraph graph,IReadOnlyList<Stm32OfficialParameter> parameters,
        Stm32OfficialClockNode output,string parameter,double hz,string? focusId)
    {
        if(project is null||device is null||busy||HoldForTrustZoneChoice()||!double.IsFinite(hz)||hz<=0||hz>1e12)return;
        var source=project;var d=device;var before=Stm32OfficialProjectStore.Fingerprint(source);var locks=source.PinEditLocks.ToArray();
        using var cancel=new CancellationTokenSource();operation=cancel;SetBusy(true,true);PauseClockEditors();
        string message="";
        try
        {
            ClockStatus($"本地计算 {output.Id} 的目标频率 {hz/1e6:0.######} MHz…");
            var snapshot=Stm32OfficialProjectStore.Clone(source);
            if(snapshot.Actions.Count>0)throw new InvalidDataException("请先在本地校验待应用配置，再计算目标频率。");
            var existing=string.IsNullOrEmpty(snapshot.VerifiedIoc)?snapshot.InitialIoc:snapshot.VerifiedIoc;
            var result=await Task.Run(()=>Stm32NativeClock.ApplyTarget(database,d,existing,output.Id,parameter,(decimal)hz),cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if(result==existing){message="当前设置已达到此频率。";return;}
            if(!ClockSourceUnchanged(source,before,locks)){message="工程已变化，旧结果未应用。";return;}
            var change=NativeClockResult(snapshot,result);
            message=AdoptClockResult(source,change,out var error)
                ?$"本地已求得精确目标 {hz/1e6:0.######} MHz；时钟源、分频和关联输出已重新绑定。":error;
        }
        catch(OperationCanceledException){message="已取消计算，配置未改变。";}
        catch(Exception ex){lastErrors=[ex.Message];message=ex.Message;}
        finally{operation=null;SetBusy(false);_clockRestoreFocusId=focusId;_clockNoticeProject=project;_clockNotice=message;RefreshWorkspace();ClockStatus(message);}
    }
}
