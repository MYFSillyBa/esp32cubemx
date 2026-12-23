using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    // Project layout only. This page never touches a device or its option bytes.
    private bool NeedsTrustZoneChoice()
    {
        if (project is null || device is null) return false;
        var names=Stm32OfficialTrustZone.AvailableContexts(device);
        if(names.Count<2)return false;
        var fromIoc=Stm32OfficialTrustZone.ReadSavedContext(project,device);
        if (Stm32OfficialTrustZone.RequiresChoice(device))
        {
            if(project.TrustZoneMode.HasValue)return false;
            Stm32TrustZoneProjectMode? existing=fromIoc switch { Stm32OfficialTrustZone.EnabledContext=>Stm32TrustZoneProjectMode.WithTrustZone, Stm32OfficialTrustZone.DisabledContext=>Stm32TrustZoneProjectMode.WithoutTrustZone, _=>null };
            if(existing is { } known){project.TrustZoneMode=known;return false;}
        }
        else
        {
            if(!string.IsNullOrEmpty(fromIoc)&&names.Contains(fromIoc,StringComparer.Ordinal)){project.ContextProjectName=fromIoc;return false;}
            if(Stm32OfficialTrustZone.CanSeedContext(device)&&names.Contains(project.ContextProjectName??"",StringComparer.Ordinal))return false;
        }
        return true;
    }

    private bool HoldForTrustZoneChoice()
    {
        if (!NeedsTrustZoneChoice()) return false;
        SetStatus("请先在工作区选择这个工程的配置。尚未启动 STM32CubeMX。");
        return true;
    }

    private Control BuildTrustZoneChoice()
    {
        var model=device!.Entry.ReferenceName;
        var trust=Stm32OfficialTrustZone.RequiresChoice(device);
        var choices=Stm32OfficialTrustZone.AvailableContexts(device);
        var canSeed=trust||Stm32OfficialTrustZone.CanSeedContext(device);
        var stack=new StackPanel { Spacing=12,MaxWidth=690,Margin=new Thickness(28),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top };
        stack.Children.Add(new TextBlock { Text=trust?"选择工程的 TrustZone 配置":"选择工程上下文", FontSize=22,FontWeight=FontWeight.SemiBold,Foreground=Ui.Ink });
        stack.Children.Add(new TextBlock
        {
            Text=$"{model} 的官方器件描述列有多种工程布局。请选择与目标工程一致的一项；已有 .ioc 的配置优先保留。这里只配置电脑上的工程，不会设置芯片选项字节或烧写设备。",
            TextWrapping=TextWrapping.Wrap,Foreground=Ui.Muted
        });
        var row=new WrapPanel { Orientation=Orientation.Horizontal };
        if(canSeed)foreach(var choice in choices)
        {
            var value=choice;
            var (caption,id)=value switch
            {
                Stm32OfficialTrustZone.EnabledContext=>("启用 TrustZone 的工程","Stm32TrustZoneWith"),
                Stm32OfficialTrustZone.DisabledContext=>("不启用 TrustZone 的工程","Stm32TrustZoneWithout"),
                "SecureNSecure"=>("SecureNSecure · 安全与非安全应用","Stm32ProjectContext-SecureNSecure"),
                "FullSecure"=>("FullSecure · 全安全应用","Stm32ProjectContext-FullSecure"),
                _=>(value,"Stm32ProjectContext-"+value)
            };
            var button=MakeButton(caption,async ()=>
            {
                if(busy||project is null||!NeedsTrustZoneChoice())return;
                EditProject(p=>
                {
                    if(trust)p.TrustZoneMode=value==Stm32OfficialTrustZone.EnabledContext?Stm32TrustZoneProjectMode.WithTrustZone:Stm32TrustZoneProjectMode.WithoutTrustZone;
                    else p.ContextProjectName=value;
                });
                SetStatus("已记录工程配置，正在使用官方引擎校验。");
                await ValidateAsync();
            });
            button.Margin=new Thickness(0,3,10,3);
            AutomationProperties.SetAutomationId(button,id);row.Children.Add(button);
        }
        else
        {
            stack.Children.Add(new TextBlock{Text="官方候选："+string.Join(" / ",choices),TextWrapping=TextWrapping.Wrap});
            stack.Children.Add(new TextBlock{Text="当前后端还不能可靠地创建此系列的多上下文工程。请打开已明确配置上下文的 .ioc；此处不会替选或弹出官方窗口。",TextWrapping=TextWrapping.Wrap,Foreground=Ui.Muted});
            var open=MakeButton("打开已有 .ioc",OpenProjectAsync);AutomationProperties.SetAutomationId(open,"Stm32ProjectContextImport");row.Children.Add(open);
        }
        stack.Children.Add(row);
        stack.Children.Add(new TextBlock { Text="没有默认选项。暂不选择时，可以返回或打开另一个工程。", Foreground=Ui.Muted,TextWrapping=TextWrapping.Wrap });
        AutomationProperties.SetAutomationId(stack,trust?"Stm32TrustZoneChoice":"Stm32ProjectContextChoice");return new ScrollViewer { Content=stack };
    }
}
