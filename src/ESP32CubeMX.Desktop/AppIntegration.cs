using System.Reflection;
using Avalonia.Threading;
using ESP32CubeMX.Updater;

namespace ESP32CubeMX.Desktop;

internal static class AppIntegration
{
    public static void Attach(MainWindow window)
    {
        var lifetime = new CancellationTokenSource();
        bool checking=false;
        string? notifiedTag=null;
        var version=Assembly.GetExecutingAssembly().GetName().Version??new Version(0,1,0);
        var updater=new UpdateManager(version);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMinutes(1)};
        timer.Tick+=async (_,_)=>await CheckUpdate(window,false,true);
        window.SettingsRequested+=w=>OpenSettings(w);
        window.Opened+=async (_,_)=>{timer.Start();await CheckUpdate(window,true);};
        window.Closed+=(_,_)=>{timer.Stop();lifetime.Cancel();updater.Dispose();lifetime.Dispose();};

        async Task OpenSettings(MainWindow w)
        {
            var dialog=new SettingsDialog(updater,version,w);
            if(await dialog.ShowForResultAsync(w)==SettingsResult.CheckUpdate)await CheckUpdate(w,false);
        }

        async Task CheckUpdate(MainWindow w,bool startup,bool periodic=false)
        {
            if(checking||lifetime.IsCancellationRequested)return;
            if(periodic&&(!updater.StartupCheckEnabled||updater.Scheduled is not null||!w.IsEnabled))return;
            checking=true;
            try
            {
                if(startup&&updater.HasCompletedUpdate)
                {
                    await w.ConfirmAsync("更新完成", "ESP32CubeMX 已升级至 "+version+"\n\n"+(updater.CompletedUpdateNotes??""));
                    updater.AcknowledgeCompletedUpdate();
                }
                bool scheduled=startup&&updater.Scheduled is not null;
                if(!startup&&!periodic)w.SetStatus("正在检查更新…");
                var release=startup?await updater.CheckStartupAsync(lifetime.Token):await updater.CheckAsync(lifetime.Token);
                if(release is null){if(!startup&&!periodic)w.SetStatus("当前已是最新版本。");return;}
                if(lifetime.IsCancellationRequested)return;
                if(periodic&&(!release.ForceUpdate&&notifiedTag==release.Tag||!w.IsEnabled))return;
                if(startup||periodic)notifiedTag=release.Tag;
                var dialog=new UpdateDialog(updater,release,version,lifetime.Token,scheduled);
                var result=await dialog.ShowForResultAsync(w);
                if(result.Choice==UpdateChoice.Cancel)
                {
                    if(result.Error is not null)w.SetStatus("更新失败："+result.Error);
                    else if(result.DownloadStarted)w.SetStatus("已取消更新下载。");
                    return;
                }
                if(result.InstallerPath is null){w.SetStatus("更新失败：安装包未下载完成。");return;}
                if(result.Choice==UpdateChoice.InstallLater)
                {
                    updater.Schedule(release);
                    w.SetStatus("更新包已准备，下次启动安装。");
                    return;
                }
                if(w.IsDirty)
                {
                    await w.SaveProjectAsync();
                    if(w.IsDirty){updater.Schedule(release);w.SetStatus("工程尚未保存，已安排下次启动安装。");return;}
                }
                updater.Install(release,result.InstallerPath);w.Close();
            }
            catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
            catch(Exception e){if(!lifetime.IsCancellationRequested&&!periodic&&(!startup||updater.Scheduled is not null))w.SetStatus("更新失败："+e.Message);}
            finally{checking=false;}
        }
    }
}
