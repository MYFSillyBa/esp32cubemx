using System.IO.Ports;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;
using ESP32CubeMX.Updater;

namespace ESP32CubeMX.Desktop;

internal static class AppIntegration
{
    public static void Attach(MainWindow window)
    {
        CancellationTokenSource? operation=null;
        bool checking=false;
        var version=Assembly.GetExecutingAssembly().GetName().Version??new Version(0,1,0);
        var updater=new UpdateManager(version);
        window.CancelRequested+=()=>operation?.Cancel();
        window.BuildRequested+=w=>Execute(w,false);
        window.FlashRequested+=w=>Execute(w,true);
        window.MonitorRequested+=Monitor;
        window.UpdateRequested+=w=>CheckUpdate(w,false);
        window.Opened+=async (_,_)=>await CheckUpdate(window,true);
        window.Closed+=(_,_)=>{operation?.Cancel();updater.Dispose();};

        async Task Execute(MainWindow w,bool flash)
        {
            if(w.IsBusy)return;
            var errors=ConfigValidator.Validate(w.CurrentProject).Where(d=>d.Severity=="错误").ToArray();
            if(errors.Length>0){w.SetStatus("请先解决配置错误。");return;}
            if(flash&&string.IsNullOrWhiteSpace(w.SelectedPort)){w.SetStatus("烧录需要有效的串口号。");return;}
            if(flash&&!await w.ConfirmAsync("烧录固件",$"将向 {w.SelectedPort} 烧录当前 ESP-IDF 工程，继续？"))return;
            await w.Generate();
            if(w.GeneratedDirectory is not string directory)return;
            if(!Directory.Exists(w.CurrentProject.SdkPath)){w.SetStatus("请在工程与 SDK 页面配置 SDK 路径。");return;}
            operation=new();w.SetBusy(true);
            try
            {
                w.SetStatus(flash?"正在烧录…":"正在编译…");
                string[] args=flash?["-p",w.SelectedPort,"flash"]:["build"];
                int code=await SdkRunner.RunAsync(w.CurrentProject.SdkPath,directory,args,w.AppendLog,operation.Token);
                w.SetStatus(code==0?(flash?"烧录完成":"编译成功"):$"ESP-IDF 退出码 {code}，请查看日志。");
            }
            catch(OperationCanceledException){w.SetStatus("任务已停止。");}
            finally{operation.Dispose();operation=null;w.SetBusy(false);}
        }

        async Task Monitor(MainWindow w)
        {
            if(w.IsBusy)return;
            if(string.IsNullOrWhiteSpace(w.SelectedPort)){w.SetStatus("请输入串口号。可用："+string.Join(", ",SerialPort.GetPortNames()));return;}
            operation=new();w.SetBusy(true);
            try
            {
                using var serial=new SerialPort(w.SelectedPort,115200,Parity.None,8,StopBits.One){Encoding=System.Text.Encoding.UTF8};
                serial.Open();w.SetStatus($"串口监视 {w.SelectedPort} · 115200");
                while(true){operation.Token.ThrowIfCancellationRequested();string text=serial.ReadExisting();if(text.Length>0)w.AppendLog(text.TrimEnd());await Task.Delay(100,operation.Token);}
            }
            catch(OperationCanceledException){w.SetStatus("串口监视已停止。");}
            finally{operation.Dispose();operation=null;w.SetBusy(false);}
        }

        async Task CheckUpdate(MainWindow w,bool startup)
        {
            if(checking||w.IsBusy)return;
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
                var release=startup?await updater.CheckStartupAsync():await updater.CheckAsync();
                if(release is null){if(!startup){w.SetStatus("当前已是最新版本。");await ShowSettings(w,updater,version);}return;}
                if(w.IsBusy)return;
                string action=scheduled?"now":await UpdateDialog(w,updater,release,version);
                if(action is not ("now" or "later"))return;
                if(action=="later")updater.Schedule(release);
                w.SetStatus("正在下载更新…");
                var progress=new Progress<long>(n=>w.SetStatus($"更新下载 {n*100.0/release.Size:F0}% · {n/1048576.0:F1}/{release.Size/1048576.0:F1} MB"));
                string file=await updater.DownloadAsync(release,progress);
                if(action=="later"){w.SetStatus("更新包已准备，下次启动安装。");return;}
                if(w.IsBusy){updater.Schedule(release);w.SetStatus("更新已安排到下次启动。");return;}
                if(w.IsDirty){await w.SaveProjectAsync();if(w.IsDirty){updater.Schedule(release);return;}}
                updater.Install(release,file);w.Close();
            }
            catch(Exception e){if(!startup||updater.Scheduled is not null){w.SetStatus("更新失败："+e.Message);w.AppendLog(e.Message);}}
            finally{checking=false;}
        }
    }

    private static async Task ShowSettings(MainWindow owner,UpdateManager updater,Version version)
    {
        var dialog=new Window {Title="软件更新",Width=465,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,CanResize=false};
        var content=new StackPanel{Margin=new Thickness(20),Spacing=12};
        content.Children.Add(new TextBlock{Text=$"当前版本 {version.ToString(3)} 已是最新版本。",TextWrapping=TextWrapping.Wrap});
        var auto=new CheckBox{Content="启动时自动检测更新",IsChecked=updater.StartupCheckEnabled};
        auto.IsCheckedChanged+=(_,_)=>updater.StartupCheckEnabled=auto.IsChecked==true;content.Children.Add(auto);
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
