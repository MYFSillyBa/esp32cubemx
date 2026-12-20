using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed class AiSettingsPage : StackPanel
{
    private readonly TextBox endpoint=new(){Watermark="https://api.example.com/v1"};
    private readonly TextBox model=new(){Watermark="支持工具调用的模型 ID"};
    private readonly TextBox key=new(){PasswordChar='●',Watermark="输入 API 密钥"};
    private readonly TextBlock feedback=new(){TextWrapping=TextWrapping.Wrap,Foreground=Ui.Muted,FontSize=12};
    private readonly Button test=CreateButton("测试连接"),save=CreateButton("保存配置",true);
    private readonly CancellationToken lifetime;

    public AiSettingsPage(Action close,CancellationToken lifetime)
    {
        this.lifetime=lifetime;
        var settings=AiSettingsStore.Load();
        endpoint.Text=settings.Endpoint;model.Text=settings.Model;key.Text=settings.ApiKey;
        Margin=new Thickness(12,18,12,20);Spacing=14;
        Children.Add(new TextBlock{Text="AI 配置",FontSize=22,FontWeight=FontWeight.SemiBold,Foreground=Ui.Ink});
        Children.Add(new TextBlock{Text="连接支持 OpenAI Chat Completions 与工具调用的服务。",TextWrapping=TextWrapping.Wrap,Foreground=Ui.Muted,FontSize=12});
        var form=new StackPanel{Spacing=12};
        form.Children.Add(Field("API 兼容地址",endpoint,"填写 API 基础地址，或完整的 /chat/completions 地址。"));
        form.Children.Add(Field("模型名称",model,"填写服务商提供的模型 ID。"));
        form.Children.Add(Field("API 密钥",key,"密钥使用 Windows 当前用户加密保存；本地免密服务可留空。"));
        var showKey=new CheckBox{Content="显示密钥",FontSize=12};
        showKey.IsCheckedChanged+=(_,_)=>key.PasswordChar=showKey.IsChecked==true?'\0':'●';
        form.Children.Add(showKey);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,HorizontalAlignment=HorizontalAlignment.Right,Children={test,save}};
        form.Children.Add(actions);form.Children.Add(feedback);
        Children.Add(new Border{Background=Ui.Subtle,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(16),Child=form});
        Children.Add(new TextBlock{Text="配置助手会将对话内容、相关工程配置与硬件资料发送至您填写的 API 服务。缓存统计由服务商返回。",FontSize=12,Foreground=Ui.Muted,TextWrapping=TextWrapping.Wrap});
        var closeButton=CreateButton("关闭");closeButton.HorizontalAlignment=HorizontalAlignment.Right;closeButton.Click+=(_,_)=>close();Children.Add(closeButton);
        save.Click+=(_,_)=>Save();
        test.Click+=async(_,_)=>await TestAsync();
    }

    private AiConnectionSettings Read()=>new(endpoint.Text?.Trim()??"",model.Text?.Trim()??"",key.Text?.Trim()??"");

    private void ShowFeedback(string message,bool success)
    {
        feedback.Text=message;feedback.Foreground=Brush.Parse(success?"#176D55":"#A32B3C");
    }

    private void Save()
    {
        try{AiSettingsStore.Save(Read());ShowFeedback("AI 配置已保存。",true);}
        catch(Exception ex){ShowFeedback(ex.Message,false);}
    }

    private async Task TestAsync()
    {
        test.IsEnabled=false;save.IsEnabled=false;
        feedback.Text="正在验证连接与工具调用能力…";feedback.Foreground=Ui.Muted;
        try
        {
            using var client=new AiApiClient(Read());
            bool tools=await client.TestToolSupportAsync(lifetime);
            ShowFeedback(tools?"连接成功，模型已返回工具调用。":"连接成功，但模型未调用测试工具。请确认模型支持函数调用。",tools);
        }
        catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
        catch(Exception ex){ShowFeedback(ex.Message,false);}
        finally{test.IsEnabled=true;save.IsEnabled=true;}
    }

    private static Control Field(string title,TextBox box,string help)
    {
        box.HorizontalAlignment=HorizontalAlignment.Stretch;
        return new StackPanel{Spacing=5,Children={new TextBlock{Text=title,FontWeight=FontWeight.SemiBold,Foreground=Ui.Ink},box,new TextBlock{Text=help,FontSize=11.5,Foreground=Ui.Muted,TextWrapping=TextWrapping.Wrap}}};
    }

    private static Button CreateButton(string title,bool primary=false)=>new()
    {
        Content=title,Background=primary?Brush.Parse("#6545B5"):Ui.Panel,Foreground=primary?Brushes.White:Ui.Ink,
        BorderBrush=Ui.Edge,BorderThickness=new Thickness(primary?0:1),CornerRadius=new CornerRadius(8),Padding=new Thickness(14,7),
        FontSize=12.5,FontWeight=primary?FontWeight.SemiBold:FontWeight.Normal
    };
}
