using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace ESP32CubeMX.Desktop;

/// <summary>Selects a supported serialization, not just a filename suffix.</summary>
internal sealed class Stm32SaveFormatDialog : Window
{
    private static T Id<T>(T element,string id) where T:Control {AutomationProperties.SetAutomationId(element,id);return element;}
    internal const string NewDeviceReason="该芯片在 STM32CubeMX2 中使用 .ioc2，没有经过验证的传统 .ioc 映射。请保存为 .stmx。";
    public Stm32SaveFormatDialog(string name,string? currentPath,string? iocUnavailable,bool selectIoc=false)
    {
        Title="另存 STM32 工程";Icon=Ui.AppIcon;Width=595;MinWidth=435;SizeToContent=SizeToContent.Height;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var stmx=Id(new RadioButton{Content="SECubemx 工程（.stmx）",GroupName="Stm32Format"},"Stm32SaveStmx");
        var ioc=Id(new RadioButton{Content="STM32CubeMX 配置（.ioc）",GroupName="Stm32Format",IsEnabled=iocUnavailable is null},"Stm32SaveIoc");
        var note=Id(new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=Ui.Muted},"Stm32SaveNote");
        var input=Id(new TextBox{Watermark="完整文件路径，或点击“浏览…”选择位置"},"Stm32SavePath");
        var browse=new Button{Content="浏览…"};var cancel=new Button{Content="取消",IsCancel=true};
        var submit=Id(new Button{Content="保存",Background=Ui.Accent,Foreground=Brushes.White},"Stm32SaveSubmit");
        var status=Id(new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=Ui.Muted},"Stm32SaveWarning");
        string? overwrite=null;string Ext()=>ioc.IsChecked==true&&ioc.IsEnabled?".ioc":".stmx";
        void Reset(){overwrite=null;submit.Content="保存";status.Text="";}
        void Change()
        {
            Reset();
            note.Text=iocUnavailable??(Ext()==".ioc"?"保存当前已校验的硬件配置；SECubemx 的引脚编辑锁等专有偏好不在 .ioc 中。":"保留全部工程配置和 SECubemx 专有设置。");
            if(!string.IsNullOrWhiteSpace(input.Text))
            {
                try{string old=Path.GetExtension(input.Text);if(new[]{".stmx",".stm2mx",".ioc"}.Contains(old,StringComparer.OrdinalIgnoreCase))input.Text=Path.ChangeExtension(input.Text,Ext());}catch(ArgumentException){}
            }
        }
        stmx.IsCheckedChanged+=(_,_)=>{if(stmx.IsChecked==true)Change();};ioc.IsCheckedChanged+=(_,_)=>{if(ioc.IsChecked==true)Change();};
        bool startIoc=ioc.IsEnabled&&(selectIoc||string.Equals(Path.GetExtension(currentPath),".ioc",StringComparison.OrdinalIgnoreCase));
        ioc.IsChecked=startIoc;stmx.IsChecked=!startIoc;
        input.Text=currentPath is null?"":Path.ChangeExtension(currentPath,Ext());input.TextChanged+=(_,_)=>Reset();Change();
        browse.Click+=async(_,_)=>{
            try{
                var suffix=Ext();
                var file=await StorageProvider.SaveFilePickerAsync(new(){Title="选择工程保存位置",SuggestedFileName=name+suffix,
                    DefaultExtension=suffix[1..],FileTypeChoices=[new(suffix==".ioc"?"STM32CubeMX 配置":"SECubemx 工程"){Patterns=["*"+suffix]}]});
                if(file?.TryGetLocalPath() is {} path){input.Text=path;input.CaretIndex=path.Length;}
            }catch(Exception ex){status.Text="无法选择文件："+ex.Message;}
        };
        cancel.Click+=(_,_)=>Close(null);
        submit.Click+=(_,_)=>{
            try{
                string path=input.Text?.Trim()??"",suffix=Ext();
                if(!Path.IsPathFullyQualified(path))throw new InvalidDataException("请填写完整文件路径，或点击“浏览…”选择位置。");
                if(string.IsNullOrEmpty(Path.GetExtension(path)))path+=suffix;
                if(!Path.GetExtension(path).Equals(suffix,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("文件后缀应为 "+suffix+"，请修改路径或选择相应格式。");
                path=Path.GetFullPath(path);
                if(!Directory.Exists(Path.GetDirectoryName(path))||Directory.Exists(path))throw new InvalidDataException("文件夹不存在，或目标是文件夹。");
                if(File.Exists(path)&&overwrite!=path){overwrite=path;status.Text="已有同名文件。确认以当前配置覆盖此文件？";submit.Content="确认覆盖";return;}
                Close(path);
            }catch(Exception ex){status.Text=ex.Message;}
        };
        var pathRow=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=8};pathRow.Children.Add(input);Grid.SetColumn(browse,1);pathRow.Children.Add(browse);
        Content=new StackPanel{Margin=new Thickness(20),Spacing=10,Children={new TextBlock{Text="保存格式",FontSize=17,FontWeight=FontWeight.SemiBold},stmx,ioc,note,pathRow,status,
            new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=8,Children={cancel,submit}}}};
    }
}
