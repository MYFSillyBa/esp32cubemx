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
                string action=scheduled?"now":await UpdateDialog(w,updater,release,version);
                if(action is not ("now" or "later"))return;
                if(action=="later")updater.Schedule(release);
                w.SetStatus("正在下载更新…");
                var progress=new Progress<long>(n=>w.SetStatus($"更新下载 {n*100.0/release.Size:F0}% · {n/1048576.0:F1}/{release.Size/1048576.0:F1} MB"));
                string file=await updater.DownloadAsync(release,progress,lifetime.Token);
                if(action=="later"){w.SetStatus("更新包已准备，下次启动安装。");return;}
                if(w.IsDirty){await w.SaveProjectAsync();if(w.IsDirty){updater.Schedule(release);return;}}
                updater.Install(release,file);w.Close();
            }
            catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
            catch(Exception e){if(!lifetime.IsCancellationRequested&&(!startup||updater.Scheduled is not null))w.SetStatus("更新失败："+e.Message);}
            finally{checking=false;}
        }
    }

    private static async Task ShowSettings(MainWindow owner,UpdateManager updater,Version version)
    {
        var dialog=new Window {Title="软件更新",Width=465,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,CanResize=false};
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

    private static Task<string> UpdateDialog(MainWindow owner,UpdateManager updater,ReleaseUpdate release,Version current)
    {
        var dialog=new Window{Title=release.ForceUpdate?"发现重要更新":"发现新版本",Width=580,Height=430,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var content=new Grid{Margin=new Thickness(20),RowDefinitions=new("Auto,*,Auto,Auto"),RowSpacing=12};
        content.Children.Add(new TextBlock{Text=$"{current.ToString(3)}  →  {release.Version.ToString(3)}",FontSize=24,FontWeight=FontWeight.Bold});
        var scroll=new ScrollViewer{Content=new TextBlock{Text=string.IsNullOrWhiteSpace(release.Notes)?"该版本暂无详细说明。":release.Notes,TextWrapping=TextWrapping.Wrap}};
        Grid.SetRow(scroll,1);content.Children.Add(scroll);
        var startup=new CheckBox{Content="启动时自动检测更新",IsChecked=updater.StartupCheckEnabled};
        startup.IsCheckedChanged+=(_,_)=>updater.StartupCheckEnabled=startup.IsChecked==true;Grid.SetRow(startup,2);content.Children.Add(startup);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=8};
        foreach(var (label,result) in new[]{("取消","cancel"),("下次启动安装","later"),("立即更新","now")})
        {var b=new Button{Content=label,IsEnabled=result=="cancel"||release.HasInstaller};b.Click+=(_,_)=>dialog.Close(result);buttons.Children.Add(b);}
        Grid.SetRow(buttons,3);content.Children.Add(buttons);dialog.Content=content;
        return dialog.ShowDialog<string>(owner);
    }
}
