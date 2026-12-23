using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    private Control BuildIpEditor(string instance)
    {
        var ip = device!.Peripherals.FirstOrDefault(p =>
            string.Equals(p.Instance, instance, StringComparison.OrdinalIgnoreCase));
        if (ip is null)
        {
            return Card(Text($"外设 {instance} 不在当前芯片描述符中。", false));
        }

        var profile = database.LoadProfile(ip);
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(Text($"{ip.Name} · {ip.Instance}", true));
        stack.Children.Add(Text($"版本 {ip.Version}", false));

        if (!string.IsNullOrWhiteSpace(profile.MissingReason))
        {
            stack.Children.Add(Text($"资料不可用：{profile.MissingReason}", false));
            stack.Children.Add(MakeButton("查询", async () => await QueryAsync("profile", ip.Instance)));
            return Card(stack);
        }

        var modes = profile.Modes.Where(m => !m.Abstract).Select(m=>m.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var pending=project?.Actions.LastOrDefault(a=>a.Kind==Stm32OfficialActionKind.Mode&&string.Equals(a.Target,ip.Instance,StringComparison.OrdinalIgnoreCase))?.Name;
        if(pending is null && project is not null)
        {
            var doc=Stm32IocDocument.Parse(string.IsNullOrEmpty(project.VerifiedIoc)?project.InitialIoc:project.VerifiedIoc);
            pending=PinAssignments.Where(k=>k.Value.StartsWith(ip.Instance+"_",StringComparison.OrdinalIgnoreCase))
                .Select(k=>Stm32IocDocument.GetValue(doc,k.Key+".Mode")).FirstOrDefault(v=>v is not null&&modes.Contains(v,StringComparer.OrdinalIgnoreCase));
        }
        var modeList=PinId(new ComboBox{ItemsSource=modes,SelectedItem=pending,HorizontalAlignment=HorizontalAlignment.Stretch},"Stm32PeripheralMode");
        var applyMode=PinId(MakeButton("应用外设模式",()=>
        {
            if(modeList.SelectedItem is not string modeName){SetStatus("请先选择此实例的官方工作模式。");return Task.CompletedTask;}
            if(string.Equals(modeName,pending,StringComparison.Ordinal)){SetStatus("外设模式没有变化。");return Task.CompletedTask;}
            AddActions([new(Stm32OfficialActionKind.Mode,ip.Instance,modeName)]);SetStatus($"已应用 {ip.Instance} → {modeName}。");return Task.CompletedTask;
        },true),"Stm32PeripheralModeApply");
        if(modes.Length!=0){stack.Children.Add(Field("工作模式",modeList));stack.Children.Add(applyMode);}
        else stack.Children.Add(Text("此实例没有可手动选择的工作模式。"));


        var queryRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        queryRow.Children.Add(MakeButton("查询可用模式", async () => await QueryAsync("available", ip.Instance)));
        queryRow.Children.Add(MakeButton("查询活动模式", async () => await QueryAsync("active", ip.Instance)));
        stack.Children.Add(queryRow);

        var tabs = new TabControl
        {
            Margin = new Thickness(0, 6, 0, 0)
        };

        tabs.Items.Add(new TabItem
        {
            Header = "参数",
            Content = BuildIpParameterTab(ip, profile, modeList)
        });
        tabs.Items.Add(new TabItem
        {
            Header = "DMA",
            Content = BuildIpDmaTab(ip)
        });
        tabs.Items.Add(new TabItem
        {
            Header = "NVIC",
            Content = BuildIpNvicTab(ip)
        });
        tabs.Items.Add(new TabItem
        {
            Header = "GPIO",
            Content = BuildIpGpioTab(ip)
        });

        stack.Children.Add(tabs);
        return Card(stack);
    }

    private Control BuildIpParameterTab(Stm32OfficialIp ip, Stm32OfficialIpProfile profile, ComboBox modeList)
    {
        var panel=new StackPanel{Spacing=6};
        var search=PinId(new TextBox{Watermark="搜索参数名或说明"},"Stm32PeripheralParamSearch");
        var list=PinId(new ComboBox{HorizontalAlignment=HorizontalAlignment.Stretch},"Stm32PeripheralParameter");
        var valueHost=new ContentControl();
        var hint=Text("");
        var entries=new List<Stm32OfficialParameter>();
        string selectedValue="", originalValue="";
        panel.Children.Add(search);panel.Children.Add(Field("参数",list));panel.Children.Add(valueHost);panel.Children.Add(hint);
        var apply=PinId(MakeButton("应用参数",()=>
        {
            if(project is null||list.SelectedIndex<0||list.SelectedIndex>=entries.Count)return Task.CompletedTask;
            var p=entries[list.SelectedIndex];var v=selectedValue.Trim();
            if(v.Length==0){SetStatus("请选择或填写参数值。");return Task.CompletedTask;}
            if(v==originalValue){SetStatus("参数没有变化。");return Task.CompletedTask;}
            if(double.TryParse(v,NumberStyles.Float,CultureInfo.InvariantCulture,out var number) &&
               ((double.TryParse(p.Minimum,NumberStyles.Float,CultureInfo.InvariantCulture,out var min)&&number<min)||
                (double.TryParse(p.Maximum,NumberStyles.Float,CultureInfo.InvariantCulture,out var max)&&number>max)))
                {SetStatus($"超出 {p.Name} 的官方范围：{p.Minimum} ～ {p.Maximum} {p.Unit}。");return Task.CompletedTask;}
            var action=new Stm32OfficialAction(Stm32OfficialActionKind.IpParameter,ip.Instance,p.Name,v);
            try{_ = Stm32CubeMxEngine.RenderAction(action);}catch(InvalidOperationException e){SetStatus(e.Message);return Task.CompletedTask;}
            AddActions([action]);SetStatus($"已应用 {ip.Instance}.{p.Name} = {v}。");return Task.CompletedTask;
        },true),"Stm32PeripheralParamApply");
        panel.Children.Add(apply);
        void ShowValue()
        {
            valueHost.Content=null;hint.Text="";apply.IsEnabled=list.SelectedIndex>=0&&list.SelectedIndex<entries.Count;
            if(!apply.IsEnabled||project is null)return;
            var p=entries[list.SelectedIndex];
            var doc=Stm32IocDocument.Parse(string.IsNullOrEmpty(project.VerifiedIoc)?project.InitialIoc:project.VerifiedIoc);
            var edit=project.Actions.LastOrDefault(a=>a.Kind==Stm32OfficialActionKind.IpParameter&&Stm32OfficialPinEditing.Same(a.Target,ip.Instance)&&Stm32OfficialPinEditing.Same(a.Name,p.Name));
            originalValue=selectedValue=edit?.Value??Stm32IocDocument.GetValue(doc,ip.Instance+"."+p.Name)??p.DefaultValue;
            if(p.Choices.Count>0)
            {
                var values=p.Choices.Select(c=>c.Value).Distinct(StringComparer.Ordinal).ToList();
                if(originalValue.Length>0&&!values.Contains(originalValue))values.Add(originalValue);
                var combo=PinId(new ComboBox{ItemsSource=values,SelectedItem=originalValue,HorizontalAlignment=HorizontalAlignment.Stretch},"Stm32PeripheralParamValue");
                combo.SelectionChanged+=(_,_)=>selectedValue=combo.SelectedItem?.ToString()??"";
                valueHost.Content=Field("值",combo);
            }
            else
            {
                var box=PinId(new TextBox{Text=originalValue,Watermark=string.IsNullOrWhiteSpace(p.DefaultValue)?"填写参数值":p.DefaultValue},"Stm32PeripheralParamValue");
                box.TextChanged+=(_,_)=>selectedValue=box.Text??"";
                valueHost.Content=Field("值",box);
            }
            string range=p.Minimum.Length+p.Maximum.Length>0?$" · 范围 {p.Minimum} ～ {p.Maximum} {p.Unit}":"";
            hint.Text=$"{p.Name}"+(p.Label.Length>0?" · "+p.Label:"")+range;
        }
        void Filter()
        {
            var old=list.SelectedIndex>=0&&list.SelectedIndex<entries.Count?entries[list.SelectedIndex].Name:"";
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var mode=modeList.SelectedItem as string;
            while(!string.IsNullOrWhiteSpace(mode)&&visited.Add(mode))
            {
                var m=profile.Modes.FirstOrDefault(x=>Stm32OfficialPinEditing.Same(x.Name,mode));
                if(m is null)break;names.UnionWith(m.Parameters);mode=m.BaseMode;
            }
            string q=search.Text?.Trim()??"";
            entries=profile.Parameters.Where(p=>p.Visible&&(names.Count==0||names.Contains(p.Name))&&
                (q.Length==0||p.Name.Contains(q,StringComparison.OrdinalIgnoreCase)||p.Label.Contains(q,StringComparison.OrdinalIgnoreCase)))
                .DistinctBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).ToList();
            list.ItemsSource=entries.Select(p=>p.Name+(p.Label.Length>0?" · "+p.Label:"")).ToArray();
            list.SelectedIndex=entries.Count==0?-1:Math.Max(0,entries.FindIndex(p=>p.Name==old));ShowValue();
        }
        list.SelectionChanged+=(_,_)=>ShowValue();search.TextChanged+=(_,_)=>Filter();modeList.SelectionChanged+=(_,_)=>Filter();
        Filter();return panel;
    }


    private Control BuildIpDmaTab(Stm32OfficialIp ip)
    {
        var panel = new StackPanel { Spacing = 6 };
        var requestBox = new TextBox { Watermark = "DMA 请求" };
        panel.Children.Add(Field("请求", requestBox));

        var flowBox = new TextBox { Watermark = "Flow" };
        panel.Children.Add(Field("Flow", flowBox));

        var paramBox = new TextBox { Watermark = "参数" };
        panel.Children.Add(Field("参数", paramBox));

        var valueBox = new TextBox { Watermark = "值" };
        panel.Children.Add(Field("值", valueBox));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(MakeButton("添加 DMA", async () =>
        {
            if (string.IsNullOrWhiteSpace(requestBox.Text)) { SetStatus("请填写 DMA 请求。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.DmaAdd, requestBox.Text.Trim()) });
            await Task.CompletedTask;
        }, true));
        row.Children.Add(MakeButton("删除 DMA", async () =>
        {
            if (string.IsNullOrWhiteSpace(requestBox.Text)) { SetStatus("请填写 DMA 请求。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.DmaDelete, requestBox.Text.Trim()) });
            await Task.CompletedTask;
        }));
        row.Children.Add(MakeButton("设置 Flow", async () =>
        {
            if (string.IsNullOrWhiteSpace(requestBox.Text) || string.IsNullOrWhiteSpace(flowBox.Text)) { SetStatus("请填写请求与 Flow。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.DmaFlow, requestBox.Text.Trim(), flowBox.Text.Trim()) });
            await Task.CompletedTask;
        }));
        row.Children.Add(MakeButton("设置参数", async () =>
        {
            if (string.IsNullOrWhiteSpace(requestBox.Text) || string.IsNullOrWhiteSpace(paramBox.Text)) { SetStatus("请填写请求与参数。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.DmaParameter, requestBox.Text.Trim(), paramBox.Text.Trim(), (valueBox.Text??"").Trim(), (flowBox.Text??"").Trim()) });
            await Task.CompletedTask;
        }));
        panel.Children.Add(row);
        return panel;
    }

    private Control BuildIpNvicTab(Stm32OfficialIp ip)
    {
        var panel = new StackPanel { Spacing = 6 };
        var irqBox = new TextBox { Watermark = "IRQ 编号" };
        panel.Children.Add(Field("IRQ", irqBox));

        var priorityBox = new TextBox { Watermark = "优先级" };
        panel.Children.Add(Field("优先级", priorityBox));

        var subBox = new TextBox { Watermark = "子优先级" };
        panel.Children.Add(Field("子优先级", subBox));

        var handlerBox = new TextBox { Watermark = "处理函数" };
        panel.Children.Add(Field("处理函数", handlerBox));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(MakeButton("启用", async () =>
        {
            if (string.IsNullOrWhiteSpace(irqBox.Text)) { SetStatus("请填写 IRQ。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.NvicEnable, irqBox.Text.Trim()) });
            await Task.CompletedTask;
        }, true));
        row.Children.Add(MakeButton("禁用", async () =>
        {
            if (string.IsNullOrWhiteSpace(irqBox.Text)) { SetStatus("请填写 IRQ。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.NvicDisable, irqBox.Text.Trim()) });
            await Task.CompletedTask;
        }));
        row.Children.Add(MakeButton("设置优先级", async () =>
        {
            if (string.IsNullOrWhiteSpace(irqBox.Text) || string.IsNullOrWhiteSpace(priorityBox.Text)) { SetStatus("请填写 IRQ 与优先级。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.NvicPriority, irqBox.Text.Trim(), "", priorityBox.Text.Trim()) });
            await Task.CompletedTask;
        }));
        row.Children.Add(MakeButton("设置子优先级", async () =>
        {
            if (string.IsNullOrWhiteSpace(irqBox.Text) || string.IsNullOrWhiteSpace(subBox.Text)) { SetStatus("请填写 IRQ 与子优先级。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.NvicSubpriority, irqBox.Text.Trim(), "", subBox.Text.Trim()) });
            await Task.CompletedTask;
        }));
        row.Children.Add(MakeButton("设置处理函数", async () =>
        {
            if (string.IsNullOrWhiteSpace(irqBox.Text) || string.IsNullOrWhiteSpace(handlerBox.Text)) { SetStatus("请填写 IRQ 与处理函数。"); return; }
            AddActions(new[] { new Stm32OfficialAction(Stm32OfficialActionKind.NvicHandler, irqBox.Text.Trim(), handlerBox.Text.Trim()) });
            await Task.CompletedTask;
        }));
        panel.Children.Add(row);
        return panel;
    }

    private Control BuildIpGpioTab(Stm32OfficialIp ip)
    {
        var panel=new StackPanel{Spacing=5};
        if(device is null)return panel;
        var map=PinAssignments;
        var assigned=device.Pins.Where(pin=>map.TryGetValue(pin.Name,out var signal)&&
            (signal.StartsWith(ip.Instance+"_",StringComparison.OrdinalIgnoreCase)||
                ip.Name=="GPIO"&&(signal.StartsWith("GPXTI",StringComparison.OrdinalIgnoreCase)||signal=="EVENTOUT")))
            .DistinctBy(pin=>pin.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        panel.Children.Add(Text(assigned.Length==0?"此实例还没有已分配的引脚。可在右侧搜索信号并点选焊盘。":"点击已分配的焊盘，可直接回到它的引脚属性。"));
        foreach(var pin in assigned)
        {
            var b=MakeButton(pin.DisplayLabel+" · "+map[pin.Name],()=>
            {
                selectedPin=pin.Name;_selectedPosition=pin.Position;_inspectorIndex=0;RefreshWorkspace();return Task.CompletedTask;
            });
            panel.Children.Add(b);
        }
        return panel;
    }


    private Stm32OfficialIpProfile? LoadGpioProfile()
    {
        if (device is null) return null;
        var gpio = device.Peripherals.FirstOrDefault(p =>
            string.Equals(p.Name, GpioIpName, StringComparison.OrdinalIgnoreCase));
        return gpio is null ? null : database.LoadProfile(gpio);
    }

}
