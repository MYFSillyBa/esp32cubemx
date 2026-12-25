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
    private readonly ComboBox models=new(){PlaceholderText="选择模型（输入首字母可搜索）",IsTextSearchEnabled=true,HorizontalAlignment=HorizontalAlignment.Stretch};
    private readonly Button refreshModels=CreateButton("获取模型");
    private readonly TextBlock modelFeedback=new(){Text="填写连接信息后可直接下拉选择模型。",TextWrapping=TextWrapping.Wrap,Foreground=Ui.Muted,FontSize=11.5};
    private readonly TextBlock feedback=new(){TextWrapping=TextWrapping.Wrap,Foreground=Ui.Muted,FontSize=12};
    private readonly Button test=CreateButton("测试连接"),save=CreateButton("保存配置",true);
    private readonly CancellationToken lifetime;
    private CancellationTokenSource? listing;
    private AiConnectionSettings? listedConnection;
    private AiConnectionSettings observedConnection;

    public AiSettingsPage(Action close,CancellationToken lifetime,AiConnectionSettings? initialSettings=null)
    {
        this.lifetime=lifetime;
        var settings=initialSettings??AiSettingsStore.Load();
        endpoint.Text=settings.Endpoint;model.Text=settings.Model;key.Text=settings.ApiKey;
        observedConnection=ConnectionForList();
        Margin=new Thickness(12,18,12,20);Spacing=14;
        Children.Add(new TextBlock{Text="AI 配置",FontSize=22,FontWeight=FontWeight.SemiBold,Foreground=Ui.Ink});
        Children.Add(new TextBlock{Text="连接支持 OpenAI Chat Completions 与工具调用的服务。",TextWrapping=TextWrapping.Wrap,Foreground=Ui.Muted,FontSize=12});
        var form=new StackPanel{Spacing=12};
        form.Children.Add(Field("API 兼容地址",endpoint,"填写 API 基础地址，或完整的 /chat/completions 地址。"));
        form.Children.Add(Field("API 密钥",key,"密钥使用 Windows 当前用户加密保存；本地免密服务可留空。"));
        var showKey=new CheckBox{Content="显示密钥",FontSize=12};
        showKey.IsCheckedChanged+=(_,_)=>key.PasswordChar=showKey.IsChecked==true?'\0':'●';
        form.Children.Add(showKey);
        var modelRow=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=8};
        modelRow.Children.Add(models);Grid.SetColumn(refreshModels,1);modelRow.Children.Add(refreshModels);
        form.Children.Add(new StackPanel{Spacing=5,Children={
            new TextBlock{Text="模型列表",FontWeight=FontWeight.SemiBold,Foreground=Ui.Ink},
            modelRow,modelFeedback
        }});
        form.Children.Add(Field("模型 ID",model,"下拉选择后自动填写；服务商未开放模型列表时可手动输入。"));
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,HorizontalAlignment=HorizontalAlignment.Right,Children={test,save}};
        form.Children.Add(actions);form.Children.Add(feedback);
        Children.Add(new Border{Background=Ui.Subtle,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(16),Child=form});
        Children.Add(new TextBlock{Text="配置助手会将对话内容、相关工程配置与硬件资料发送至您填写的 API 服务。缓存统计由服务商返回。",FontSize=12,Foreground=Ui.Muted,TextWrapping=TextWrapping.Wrap});
        var closeButton=CreateButton("关闭");closeButton.HorizontalAlignment=HorizontalAlignment.Right;closeButton.Click+=(_,_)=>close();Children.Add(closeButton);
        save.Click+=(_,_)=>Save();
        test.Click+=async(_,_)=>await TestAsync();
        refreshModels.Click+=async(_,_)=>await LoadModelsAsync(true);
        models.DropDownOpened+=async(_,_)=>await LoadModelsAsync();
        models.SelectionChanged+=(_,_)=>{if(models.SelectedItem is string selected)model.Text=selected;};
        endpoint.TextChanged+=(_,_)=>InvalidateModels();
        key.TextChanged+=(_,_)=>InvalidateModels();
        key.LostFocus+=async(_,_)=>{if(key.Text?.Trim().Length>0)await LoadModelsAsync();};
        model.GotFocus+=async(_,_)=>await LoadModelsAsync();
    }

    private AiConnectionSettings Read()=>new(endpoint.Text?.Trim()??"",model.Text?.Trim()??"",key.Text?.Trim()??"");

    private AiConnectionSettings ConnectionForList()=>Read() with {Model=""};

    private void InvalidateModels()
    {
        var connection=ConnectionForList();
        if(connection==observedConnection)return;
        observedConnection=connection;
        listing?.Cancel();
        listedConnection=null;
        models.ItemsSource=Array.Empty<string>();
        modelFeedback.Text="连接信息已修改，选择模型前将重新获取列表。";
    }

    private async Task LoadModelsAsync(bool force=false)
    {
        if(lifetime.IsCancellationRequested)return;
        var connection=ConnectionForList();
        if(connection!=observedConnection)InvalidateModels();
        if(!force&&listedConnection==connection)return;
        if(listing is not null&&!listing.IsCancellationRequested&&!force)return;
        listing?.Cancel();
        var current=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        listing=current;
        refreshModels.IsEnabled=false;
        modelFeedback.Foreground=Ui.Muted;
        modelFeedback.Text="正在读取模型列表…";
        try
        {
            current.CancelAfter(TimeSpan.FromSeconds(25));
            using var api=new AiApiClient(connection);
            var available=await api.ListModelsAsync(current.Token);
            if(current.IsCancellationRequested||connection!=ConnectionForList())return;
            listedConnection=connection;
            models.ItemsSource=available;
            if(model.Text is string id&&available.Contains(id))models.SelectedItem=id;
            else if(string.IsNullOrWhiteSpace(model.Text)&&available.Count==1)models.SelectedItem=available[0];
            modelFeedback.Text=available.Count>0?$"已获取 {available.Count} 个模型，可直接下拉选择。":"服务商返回空列表，可手动填写模型 ID。";
        }
        catch(OperationCanceledException) when(lifetime.IsCancellationRequested||connection!=ConnectionForList()||!ReferenceEquals(listing,current)){}
        catch(OperationCanceledException){modelFeedback.Text="获取模型超时，可重试或手动填写模型 ID。";}
        catch(Exception ex)
        {
            if(!current.IsCancellationRequested&&connection==ConnectionForList())
            {
                modelFeedback.Foreground=Brush.Parse("#A32B3C");
                modelFeedback.Text=ex.Message+" 可手动填写模型 ID。";
            }
        }
        finally
        {
            if(ReferenceEquals(listing,current)){listing=null;refreshModels.IsEnabled=true;}
            current.Dispose();
        }
    }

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
