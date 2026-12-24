using System.Reflection;
using Avalonia.Threading;
using ESP32CubeMX.Updater;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal static class AppIntegration
{
    public static void Attach(MainWindow window)
    {
        var lifetime = new CancellationTokenSource();
        var lifetimeToken=lifetime.Token;
        var updateGate=new SemaphoreSlim(1,1);
        bool settingsOpen=false;
        string? notifiedTag=null;
        var version=Assembly.GetExecutingAssembly().GetName().Version??new Version(0,1,0);
        var updater=new UpdateManager(version,dataDirectory:Path.Combine(ProductIdentity.DataHome,"Updates"));
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMinutes(1)};
        timer.Tick+=async (_,_)=>await CheckAutomaticUpdate(window,false);
        window.SettingsRequested+=w=>OpenSettings(w);
        window.AiSettingsRequested+=w=>OpenSettings(w,true);
        window.Opened+=async (_,_)=>{if(!ProductIdentity.IsNativePreview){timer.Start();await CheckAutomaticUpdate(window,true);}};
        window.Closed+=(_,_)=>{timer.Stop();lifetime.Cancel();updater.Dispose();lifetime.Dispose();};

        async Task OpenSettings(MainWindow w,bool openAi=false)
        {
            if(settingsOpen||lifetimeToken.IsCancellationRequested)return;
            settingsOpen=true;
            try
            {
                var dialog=new SettingsDialog(updater,version,w,CheckManualUpdate,lifetimeToken,openAi);
                var request=await dialog.ShowForResultAsync(w);
                if(request is not null)await InstallDownloadedUpdate(w,request.Release,request.InstallerPath);
            }
            catch(Exception error)
            {
                if(!lifetimeToken.IsCancellationRequested)await w.ConfirmAsync("更新失败",error.Message);
            }
            finally{settingsOpen=false;}
        }

        async Task<ReleaseUpdate?> CheckManualUpdate(IProgress<UpdateCheckProgress> progress,CancellationToken token)
        {
            if(ProductIdentity.IsNativePreview)throw new InvalidOperationException("原生预览版独立安装，仅支持手动下载下一预览版本。");
            await updateGate.WaitAsync(token);
            try
            {
                var release=await updater.CheckAsync(token,progress);
                if(release is not null)notifiedTag=release.Tag;
                return release;
            }
            finally{updateGate.Release();}
        }

        async Task InstallDownloadedUpdate(MainWindow w,ReleaseUpdate release,string installerPath)
        {
            if(ProductIdentity.IsNativePreview)return;
            if(!await w.PrepareForCloseAsync("更新软件"))return;
            updater.Install(release,installerPath);w.CloseAfterPreparation();
        }

        async Task CheckAutomaticUpdate(MainWindow w,bool startup)
        {
            if(ProductIdentity.IsNativePreview||lifetimeToken.IsCancellationRequested||settingsOpen||!w.IsEnabled||w.IsAiBusy)return;
            if(!startup&&(!updater.StartupCheckEnabled||updater.Scheduled is not null))return;
            if(!updateGate.Wait(0))return;
            bool presented=false;
            try
            {
                if(startup&&updater.HasCompletedUpdate)
                {
                    await w.ConfirmAsync("更新完成", "SECubemx 已升级至 "+version+"\n\n"+(updater.CompletedUpdateNotes??""));
                    updater.AcknowledgeCompletedUpdate();
                }
                bool scheduled=startup&&updater.Scheduled is not null;
                var release=startup?await updater.CheckStartupAsync(lifetimeToken):await updater.CheckAsync(lifetimeToken);
                if(release is null||lifetimeToken.IsCancellationRequested||settingsOpen||!w.IsEnabled)return;
                if(!startup&&!release.ForceUpdate&&notifiedTag==release.Tag)return;
                notifiedTag=release.Tag;
                presented=true;
                var dialog=new UpdateDialog(updater,release,version,lifetimeToken,scheduled);
                var result=await dialog.ShowForResultAsync(w);
                if(result.Choice==UpdateChoice.Cancel)return;
                if(result.InstallerPath is null){await w.ConfirmAsync("更新失败","安装包未下载完成。");return;}
                if(result.Choice==UpdateChoice.InstallLater)
                {
                    updater.Schedule(release);
                    return;
                }
                await InstallDownloadedUpdate(w,release,result.InstallerPath);
            }
            catch(OperationCanceledException) when(lifetimeToken.IsCancellationRequested){}
            catch(Exception e){if(!lifetimeToken.IsCancellationRequested&&!settingsOpen&&(presented||startup&&updater.Scheduled is not null))await w.ConfirmAsync("更新失败",e.Message);}
            finally{updateGate.Release();}
        }
    }
}
