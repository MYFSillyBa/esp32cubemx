using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ESP32CubeMX.Desktop;

public sealed partial class MainWindow
{
    private enum SaveDecision { Cancel, Save, Discard }
    private bool preparingToClose,closeApproved;

    internal async Task<bool> PrepareForCloseAsync(string operation)
    {
        if(preparingToClose)return false;
        preparingToClose=true;
        try
        {
            await StopAiAsync();
            await StopEngineeringAsync();
            if(!IsDirty)return true;
            var decision=await AskSaveAsync(operation);
            return decision switch
            {
                SaveDecision.Save=>await SaveProjectAsync(),
                SaveDecision.Discard=>true,
                _=>false
            };
        }
        catch(Exception error)
        {
            await ConfirmAsync("无法继续"+operation,"工程尚未保存。\n"+error.Message);
            return false;
        }
        finally{preparingToClose=false;}
    }

    internal void CloseAfterPreparation()
    {
        closeApproved=true;
        Close();
    }

    private Task<SaveDecision> AskSaveAsync(string operation)
    {
        var dialog=new Window
        {
            Title="保存工程",Icon=Ui.AppIcon,Width=460,SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,CanResize=false,Background=Panel,Foreground=Ink,
            ShowInTaskbar=false
        };
        var body=new StackPanel{Margin=new Thickness(22),Spacing=14};
        body.Children.Add(Heading($"是否保存 {project.Name}？"));
        body.Children.Add(new TextBlock{Text=$"当前工程尚有未保存的配置。{operation}前是否保存？",TextWrapping=TextWrapping.Wrap,Foreground=Muted});
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=8};
        var save=new Button{Content="保存",IsDefault=true,Background=Accent,Foreground=Brushes.White,Padding=new Thickness(16,7)};
        var discard=new Button{Content="不保存",Padding=new Thickness(14,7)};
        var cancel=new Button{Content="取消",IsCancel=true,Padding=new Thickness(14,7)};
        save.Click+=(_,_)=>dialog.Close(SaveDecision.Save);
        discard.Click+=(_,_)=>dialog.Close(SaveDecision.Discard);
        cancel.Click+=(_,_)=>dialog.Close(SaveDecision.Cancel);
        actions.Children.Add(save);actions.Children.Add(discard);actions.Children.Add(cancel);
        body.Children.Add(actions);dialog.Content=body;
        return dialog.ShowDialog<SaveDecision>(this);
    }
}
