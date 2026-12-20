using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ESP32CubeMX.Core;
using System.Text.Json;

namespace ESP32CubeMX.Desktop;

// Photo URLs come from Espressif's public SoC and module selection pages.
// A database-based package drawing is available immediately, including when offline.
internal sealed class PackagePreview : StackPanel
{
    private static readonly HttpClient Client=new(){Timeout=TimeSpan.FromSeconds(8)};
    private static readonly IReadOnlyDictionary<string,string> Photos=ReadPhotos();
    private readonly Dictionary<string,Bitmap> cache=new(StringComparer.Ordinal);
    private readonly PackageDiagram diagram=new(previewOnly:true);
    private readonly Image photo=new(){Stretch=Stretch.Uniform,IsVisible=false,Margin=new Thickness(10)};
    private readonly TextBlock empty=new(){Text="选择具体型号后预览芯片",Foreground=Ui.Muted,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(16)};
    private readonly TextBlock title=new(){FontSize=16,FontWeight=FontWeight.SemiBold,Foreground=Ui.Ink,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock details=new(){FontSize=12,Foreground=Ui.Muted,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock source=new(){FontSize=11,Foreground=Ui.Muted,TextWrapping=TextWrapping.Wrap};
    private readonly Button docs=new(){Content="官方芯片资料 ↗",HorizontalAlignment=HorizontalAlignment.Left,FontSize=11.5,Padding=new Thickness(9,5),Background=Ui.Panel,BorderBrush=Ui.Edge,CornerRadius=new CornerRadius(6),IsVisible=false};
    private string? currentId,documentation;
    private CancellationTokenSource? pending;

    public PackagePreview()
    {
        Spacing=8;
        Children.Add(new TextBlock{Text="型号预览",FontSize=14,FontWeight=FontWeight.SemiBold,Foreground=Ui.Ink});
        diagram.IsVisible=false;
        var visual=new Grid{Height=200,Children={diagram,photo,empty}};
        Children.Add(new Border{Background=Ui.Panel,BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(9),ClipToBounds=true,Child=visual});
        Children.Add(title);Children.Add(details);Children.Add(source);Children.Add(docs);
        docs.Click+=(_,_)=>{if(documentation is not null)Ui.OpenUrl(documentation);};
        DetachedFromVisualTree+=(_,_)=>{pending?.Cancel();pending?.Dispose();pending=null;};
    }

    public async Task ShowAsync(DevicePackage? package)
    {
        if(currentId==package?.Id)return;
        currentId=package?.Id;
        pending?.Cancel();pending?.Dispose();pending=null;
        photo.IsVisible=false;photo.Source=null;diagram.IsVisible=package is not null;empty.IsVisible=package is null;
        title.Text="";details.Text="";source.Text="";docs.IsVisible=false;documentation=null;
        if(package is null)return;
        var geometry=package.Geometry;
        title.Text=package.Name;
        string memory=string.Join("  ·  ",new[]{package.IntegratedFlashMb>0?$"{package.IntegratedFlashMb} MB Flash":"",package.IntegratedPsramMb>0?$"{package.IntegratedPsramMb} MB PSRAM":""}.Where(s=>s.Length>0));
        details.Text=$"{package.PackageType} · {package.Pins.Count} 焊盘\n{geometry.WidthMm:0.##} × {geometry.HeightMm:0.##} mm"+(memory.Length>0?"\n"+memory:"");
        source.Text=package.HasVerifiedPinout?"封装示意图 · 来自芯片数据库":"官方封装示意图 · 引脚功能待核实";
        documentation=package.Documentation.Length>0?package.Documentation:package.IsModule?"https://www.espressif.com/en/products/modules":"https://www.espressif.com/en/products/socs/";
        docs.IsVisible=true;
        diagram.SetProject(new ProjectConfig{Target=package.Target,PackageId=package.Id},null,"");
        var (url,reference)=PhotoFor(package);
        if(url is null)return;
        if(cache.TryGetValue(url,out var existing)){DisplayPhoto(existing,reference);return;}
        var request=new CancellationTokenSource();pending=request;
        try
        {
            var data=await Client.GetByteArrayAsync(url,request.Token);
            if(request.IsCancellationRequested||currentId!=package.Id||data.Length>4*1024*1024)return;
            using var stream=new MemoryStream(data);
            var bitmap=new Bitmap(stream);cache[url]=bitmap;DisplayPhoto(bitmap,reference);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){System.Diagnostics.Debug.WriteLine($"Package photo unavailable: {ex.Message}");}
        finally { if(ReferenceEquals(pending,request)){pending=null;request.Dispose();} }
    }

    private void DisplayPhoto(Bitmap bitmap,bool reference)
    {
        photo.Source=bitmap;photo.IsVisible=true;diagram.IsVisible=false;
        source.Text=reference?"乐鑫官方系列外观参考":"乐鑫官方产品图片";
    }

    private static (string? Url,bool Reference) PhotoFor(DevicePackage package)
    {
        string name=package.Name switch{"ESP32-P4 rev 3.x"=>"ESP32-P4 (Chip revision v3.x)","ESP32-WROOM-E"=>"ESP32-WROOM-32E",_=>package.Name};
        if(Photos.TryGetValue(name,out var url))return (url,false);
        var variant=HardwareDatabase.Variants.FirstOrDefault(v=>v.Name==package.Name);
        if(variant is not null&&PackageCatalog.All.FirstOrDefault(p=>p.Id==variant.Template) is {} template)
        {
            name=template.Name=="ESP32-P4 rev 3.x"?"ESP32-P4 (Chip revision v3.x)":template.Name;
            if(Photos.TryGetValue(name,out url))return (url,true);
        }
        return (null,false);
    }

    private static IReadOnlyDictionary<string,string> ReadPhotos()
    {
        using var stream=AssetLoader.Open(new Uri("avares://ESP32CubeMX/Assets/package-photos.json"));
        return JsonSerializer.Deserialize<Dictionary<string,string>>(stream)??new Dictionary<string,string>();
    }
}
