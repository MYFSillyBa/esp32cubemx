using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ESP32CubeMX.Desktop;

public sealed partial class MainWindow
{
    private static bool IsDmaParameter(string kind,string key)=>
        key.StartsWith("Dma",StringComparison.Ordinal)||
        (kind,key) switch
        {
            ("ADC","Continuous" or "SampleRate" or "PoolBytes" or "FrameBytes")=>true,
            ("SPI" or "PARLIO","TransferSize")=>true,
            ("RMTTX" or "RMTRX","MemorySymbols")=>true,
            ("I2S","Direction")=>true,
            ("SDIO","BufferSize" or "BufferCount" or "SendQueue")=>true,
            _=>false
        };

    private static Control ResourceSection(string title,string value,string detail)
    {
        var content=new StackPanel{Spacing=4,Children={Sub(title),new TextBlock{Text=value,FontSize=15,FontWeight=FontWeight.SemiBold,Foreground=Brush.Parse("#325B91"),TextWrapping=TextWrapping.Wrap}}};
        if(!string.IsNullOrWhiteSpace(detail))content.Children.Add(Sub(detail));
        return new Border{Background=Brush.Parse("#EAF1FA"),Padding=new Thickness(10),CornerRadius=new CornerRadius(6),Child=content};
    }
}
