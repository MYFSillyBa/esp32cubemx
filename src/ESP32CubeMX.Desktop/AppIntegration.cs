using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Updater;

namespace ESP32CubeMX.Desktop;

internal static class AppIntegration
{
    public static void Attach(MainWindow window)
    {
        var lifetime = new CancellationTokenSource();
        bool checking=false;
        var version=Assembly.GetExecutingAssembly().GetName().Version??new Version(0,1,0);
        var updater=new UpdateManager(version);
        window.UpdateRequested+=w=>CheckUpdate(w,false);
        window.UpdateSettingsRequested+=w=>ShowSettings(w,updater,version);
        window.Opened+=async (_,_)=>await CheckUpdate(window,true);
        window.Closed+=(_,_)=>{lifetime.Cancel();updater.Dispose();lifetime.Dispose();};

        async Task CheckUpdate(MainWindow w,bool startup)
        {
            if(checking||lifetime.IsCancellationRequested)return;
            checking=true;
            try
            {
                if(startup&&updater.HasCompletedUpdate)
                {
                    await w.ConfirmAsync("更新完成", "ESP32CubeMX 已升级至 "+version+"\n\n"+(updater.CompletedUpdateNotes??""));
                    updater.AcknowledgeCompletedUpdate();
                }
                bool scheduled=startup&&updater.Scheduled is not null;
                if(!startup)w.SetStatus("正在检查更新…");
                var release=startup?await updater.CheckStartupAsync(lifetime.Token):await updater.CheckAsync(lifetime.Token);
                if(release is null){if(!startup)w.SetStatus("当前已是最新版本。");return;}
                if(lifetime.IsCancellationRequested)return;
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
            catch(Exception e){if(!lifetime.IsCancellationRequested&&(!startup||updater.Scheduled is not null))w.SetStatus("更新失败："+e.Message);}
            finally{checking=false;}
        }
    }

    private static async Task ShowSettings(MainWindow owner,UpdateManager updater,Version version)
    {
        var dialog=new Window {Title="软件更新",Icon=Ui.AppIcon,Width=465,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,CanResize=false,Background=Ui.Panel,Foreground=Ui.Ink};
        var content=new StackPanel{Margin=new Thickness(20),Spacing=12};
        content.Children.Add(new TextBlock{Text=$"当前安装版本 {version.ToString(3)}",TextWrapping=TextWrapping.Wrap});
        var auto=new CheckBox{Content="启动时自动检测更新",IsChecked=updater.StartupCheckEnabled};
        auto.IsCheckedChanged+=(_,_)=>updater.StartupCheckEnabled=auto.IsChecked==true;content.Children.Add(auto);
        if(updater.Scheduled is { } queued)
        {
            var cancel=new Button{Content="取消已安排的 "+queued.Version.ToString(3)+" 更新"};
            cancel.Click+=(_,_)=>{updater.ClearScheduled();cancel.IsEnabled=false;};
            content.Children.Add(cancel);
        }
        var close=new Button{Content="关闭",HorizontalAlignment=HorizontalAlignment.Right};close.Click+=(_,_)=>dialog.Close();content.Children.Add(close);dialog.Content=content;
        await dialog.ShowDialog(owner);
    }
}
