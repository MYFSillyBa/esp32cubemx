using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed class AiChatWindow : Window
{
    private static readonly IBrush Purple=Brush.Parse("#6545B5");
    private static readonly IBrush VioletPale=Brush.Parse("#F0EBFC");
    private readonly MainWindow owner;
    private readonly StackPanel messages=new(){Spacing=12,Margin=new Thickness(16)};
    private readonly ScrollViewer transcript;
    private readonly TextBlock connection=new(){Foreground=Ui.Muted,FontSize=12,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock status=new(){Foreground=Ui.Muted,FontSize=12,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock cache=new(){Foreground=Ui.Muted,FontSize=11.5,TextWrapping=TextWrapping.Wrap};
    private readonly TextBox input=new(){AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=76,MaxHeight=150,Watermark="描述您想要的 ESP32 配置…"};
    private readonly Button send=ActionButton("发送",true),stop=ActionButton("停止"),settings=ActionButton("AI 配置"),clear=ActionButton("清空对话");
    private AiConnectionSettings? sessionSettings;
    private AiConversation? conversation;
    private CancellationTokenSource? request;
    private TaskCompletionSource? requestFinished;
    private bool closed;
    internal bool IsBusy=>request is not null;

    public AiChatWindow(MainWindow owner)
    {
        this.owner=owner;
        Title="ESP32CubeMX · AI 自动配置";
        Icon=Ui.AppIcon;Width=480;Height=660;MinWidth=380;MinHeight=460;
        WindowStartupLocation=WindowStartupLocation.Manual;
        CanResize=true;ShowInTaskbar=true;Background=Ui.Panel;Foreground=Ui.Ink;
        FontFamily=new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        var screen=owner.Screens.ScreenFromWindow(owner);
        if(screen is not null)
        {
            var area=screen.WorkingArea;double scale=owner.RenderScaling;
            int x=Math.Clamp(owner.Position.X+(int)((owner.Bounds.Width-Width-16)*scale),area.X,Math.Max(area.X,area.Right-(int)(Width*scale)-12));
            int y=Math.Clamp(owner.Position.Y+(int)(65*scale),area.Y,Math.Max(area.Y,area.Bottom-(int)(Height*scale)-36));
            Position=new PixelPoint(x,y);
        }

        var headerButtons=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6,HorizontalAlignment=HorizontalAlignment.Right,Children={settings,clear}};
        var heading=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=8};
        heading.Children.Add(new TextBlock{Text="AI 自动配置",FontSize=19,FontWeight=FontWeight.SemiBold,Foreground=Ui.Ink,VerticalAlignment=VerticalAlignment.Center});
        Grid.SetColumn(headerButtons,1);heading.Children.Add(headerButtons);
        var header=new StackPanel{Spacing=8,Children={heading,connection}};
        transcript=new ScrollViewer{Content=messages,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var actions=new Grid{ColumnDefinitions=new("*,Auto,Auto"),ColumnSpacing=8};
        actions.Children.Add(new TextBlock{Text="Ctrl + Enter 发送",FontSize=11,Foreground=Ui.Muted,VerticalAlignment=VerticalAlignment.Center});
        Grid.SetColumn(stop,1);actions.Children.Add(stop);Grid.SetColumn(send,2);actions.Children.Add(send);
        var composer=new StackPanel{Spacing=9,Children={status,input,actions,new Border{Height=1,Background=Ui.Edge},cache}};
        var layout=new Grid{RowDefinitions=new("Auto,*,Auto")};
        layout.Children.Add(new Border{Padding=new Thickness(16,14),BorderBrush=Ui.Edge,BorderThickness=new Thickness(0,0,0,1),Child=header});
        Grid.SetRow(transcript,1);layout.Children.Add(transcript);
        var bottom=new Border{Padding=new Thickness(14,12),Background=Ui.Subtle,BorderBrush=Ui.Edge,BorderThickness=new Thickness(0,1,0,0),Child=composer};
        Grid.SetRow(bottom,2);layout.Children.Add(bottom);Content=layout;

        send.Click+=async(_,_)=>await SendAsync();
        stop.Click+=(_,_)=>request?.Cancel();
        clear.Click+=(_,_)=>Reset();
        settings.Click+=async(_,_)=>{await owner.RequestAiSettingsAsync();RefreshConnection();};
        input.KeyDown+=async(_,e)=>{if(e.Key==Key.Enter&&e.KeyModifiers.HasFlag(KeyModifiers.Control)){e.Handled=true;await SendAsync();}};
        Activated+=(_,_)=>{if(request is null)RefreshConnection();};
        Closing+=(_,e)=>
        {
            if(e.CloseReason==WindowCloseReason.WindowClosing&&!e.IsProgrammatic){e.Cancel=true;Hide();}
        };
        Closed+=(_,_)=>{closed=true;request?.Cancel();if(request is null)conversation?.Dispose();};
        RefreshConnection();Reset();
    }

    private void RefreshConnection()
    {
        var configured=AiSettingsStore.Load();
        connection.Text=configured.IsConfigured?$"{configured.Model}  ·  {configured.CompletionUri().Authority}":"尚未配置 AI 服务，打开 AI 配置填写地址和模型。";
        send.IsEnabled=request is null&&configured.IsConfigured;
    }

    private void Reset()
    {
        if(request is not null)return;
        conversation?.Dispose();conversation=null;sessionSettings=null;
        messages.Children.Clear();
        input.Text="";
        AddMessage("助手","请告诉我您要配置的芯片或外设。我会在主窗口中实时应用设置。\n例如：帮我创建 ESP32-S3 工程，配置 UART1 和 I2C0。",false);
        UpdateUsage(new());status.Text="就绪";stop.IsVisible=false;
    }

    private async Task SendAsync()
    {
        if(request is not null||closed)return;
        string text=input.Text?.Trim()??"";
        if(text.Length==0)return;
        var configured=AiSettingsStore.Load();
        if(!configured.IsConfigured){RefreshConnection();return;}
        if(conversation is null||configured!=sessionSettings)
        {
            try
            {
                if(conversation is null)
                {
                    conversation=new AiConversation(configured,owner.ExecuteAiToolAsync);
                    conversation.Activity+=OnActivity;
                    conversation.UsageChanged+=UpdateUsage;
                }
                else
                {
                    conversation.Reconfigure(configured);
                    AddActivity("已切换 AI 服务配置，继续当前对话。",null);
                }
                sessionSettings=configured;
            }
            catch(Exception ex){AddActivity(ex.Message,false);return;}
        }
        var current=conversation;
        AddMessage("您",text,true);input.Text="";
        var cancellation=new CancellationTokenSource();request=cancellation;
        var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);requestFinished=finished;
        send.IsEnabled=false;clear.IsEnabled=false;settings.IsEnabled=false;stop.IsVisible=true;stop.IsEnabled=true;
        try
        {
            string answer=await current.SendAsync(text,cancellation.Token);
            if(!closed){AddMessage("助手",answer,false);status.Text="已完成";}
        }
        catch(OperationCanceledException) when(cancellation.IsCancellationRequested)
        {
            if(!closed){AddActivity("已停止本轮请求，已应用的配置可以在主窗口中查看。",null);status.Text="已停止";}
        }
        catch(Exception ex)
        {
            if(!closed){AddActivity(ex.Message,false);status.Text="请求结束";}
        }
        finally
        {
            request=null;requestFinished=null;cancellation.Dispose();
            try
            {
                if(closed)current.Dispose();
                else{clear.IsEnabled=true;settings.IsEnabled=true;stop.IsVisible=false;RefreshConnection();}
            }
            finally{finished.TrySetResult();}
        }
    }

    internal async Task StopAndWaitAsync()
    {
        var pending=requestFinished;
        request?.Cancel();
        if(pending is not null)await pending.Task;
    }

    private void OnActivity(AiActivity activity)
    {
        if(closed)return;
        switch(activity.Kind)
        {
            case "assistant":AddMessage("助手",activity.Message,false);break;
            case "status":status.Text=activity.Message;break;
            case "tool":status.Text=activity.Message+"…";AddActivity(activity.Message,null);break;
            case "result":AddActivity(activity.Message,activity.Success);break;
        }
    }

    private void UpdateUsage(AiUsageCounter usage)
    {
        if(closed)return;
        string rate=usage.CacheRate is double value?$"{value:F1}% · {usage.CachedTokens:N0}/{usage.CacheMeasuredInput:N0} 输入 tokens":usage.Requests==0?"等待首次响应":"服务商未返回可计算的缓存统计";
        string last=usage.Last?.CacheRate is double recent?$" · 最近 {recent:F1}%":"";
        cache.Text=$"缓存命中率  {rate}{last}\nAPI 响应 {usage.Requests} 次 · 缓存统计 {usage.MeasuredRequests} 次";
    }

    private void AddMessage(string title,string text,bool fromUser)
    {
        var content=new StackPanel{Spacing=5,Children={
            new TextBlock{Text=title,FontSize=11.5,FontWeight=FontWeight.SemiBold,Foreground=fromUser?Purple:Ui.Accent},
            new SelectableTextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=13,Foreground=Ui.Ink}
        }};
        var bubble=new Border{Background=fromUser?VioletPale:Ui.Subtle,BorderBrush=fromUser?Brush.Parse("#DED2F9"):Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(12,10),Child=content,HorizontalAlignment=HorizontalAlignment.Stretch,Margin=fromUser?new Thickness(30,0,0,0):new Thickness(0,0,22,0)};
        messages.Children.Add(bubble);ScrollToEnd();
    }

    private void AddActivity(string text,bool? success)
    {
        string symbol=success is true?"✓  ":success is false?"!  ":"·  ";
        messages.Children.Add(new TextBlock{Text=symbol+text,FontSize=11.5,Foreground=success is true?Brush.Parse("#176D55"):success is false?Brush.Parse("#A32B3C"):Ui.Muted,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,0)});
        ScrollToEnd();
    }

    private void ScrollToEnd()=>Dispatcher.UIThread.Post(()=>{if(!closed)transcript.ScrollToEnd();},DispatcherPriority.Background);

    private static Button ActionButton(string label,bool primary=false)=>new()
    {
        Content=label,Background=primary?Purple:Ui.Panel,Foreground=primary?Brushes.White:Ui.Ink,BorderBrush=Ui.Edge,
        BorderThickness=new Thickness(primary?0:1),CornerRadius=new CornerRadius(7),Padding=new Thickness(13,7),FontSize=12,
        FontWeight=primary?FontWeight.SemiBold:FontWeight.Normal
    };
}
