using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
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
            stack.Children.Add(Text("未找到此型号的静态外设资料，不能可靠地显示配置。"));
            return Card(stack);
        }

        if(IsSystemIp(ip))
        {
            var system=BuildSystemIpEditor(ip,profile);
            if(!HasPendingModes)return system;
            system.IsEnabled=false;
            return Card(Stack(Text("系统模式不加入批量；请先应用或清空普通外设待处理队列，再即时配置系统。"),system));
        }
        var modes=Stm32OfficialPeripheralEditing.Modes(database,ip);
        var active=ConfirmedModes(ip.Instance);
        stack.Children.Clear();
        stack.Children.Add(Text($"{ip.Name} · {ip.Instance}",true));
        var summary=PinId(Text(ModeSummary(ip,active)),"Stm32PeripheralModeState");
        ToolTip.SetTip(summary,$"{ip.Version} · {profile.SourceFile.Split(System.IO.Path.DirectorySeparatorChar).Last()}");
        var modePanel=new StackPanel{Spacing=5};
        modePanel.Children.Add(summary);
        var picker=MakeModePicker(ip,modes,active,"Stm32PeripheralMode");
        var captions=profile.ModeGroups?.SelectMany(g=>g.Options)
            .Where(o=>!string.IsNullOrWhiteSpace(o.Label)).GroupBy(o=>o.Name,StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g=>g.Key,g=>g.First().Label,StringComparer.OrdinalIgnoreCase);
        picker.ItemTemplate=new FuncDataTemplate<string>((name,_)=>new TextBlock{Text=captions?.GetValueOrDefault(name??"")??name,
            TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12});
        var modeRow=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=5};
        if(modes.Count>0)modeRow.Children.Add(picker);
        else modeRow.Children.Add(Text("此实例没有可直接选择的工作模式。"));
        var disable=MakeModeDisable(ip,active,"Stm32PeripheralModeDisable");
        if(disable.IsEnabled){disable.Content="禁用";disable.Padding=new Thickness(7,2);Grid.SetColumn(disable,1);modeRow.Children.Add(disable);}
        modePanel.Children.Add(modeRow);
        ShowModeNotice(modePanel,ip);
        stack.Children.Add(SystemSection(Queueing(ip)?"工作模式 / Mode · 批量":"工作模式 / Mode",modePanel));

        var tabs=PinId(new TabControl{IsEnabled=PendingMode(ip.Instance) is null},"Stm32ConfigurationTabs");
        var factories=new (string Name,Func<Control> Build)[]{
            ("参数",()=>BuildPeripheralSheet(ip,profile,active)),
            ("GPIO",()=>BuildIpGpioTab(ip)), ("DMA",()=>BuildIpDmaTab(ip)), ("NVIC",()=>BuildIpNvicTab(ip))};
        foreach(var x in factories)tabs.Items.Add(SmallTab(x.Name));
        void ShowTab()
        {
            if(tabs.SelectedIndex<0||tabs.SelectedItem is not TabItem tab)return;
            _configTabs[ip.Instance]=tabs.SelectedIndex;
            if(tab.Content==null)tab.Content=factories[tabs.SelectedIndex].Build();
        }
        tabs.SelectedIndex=Math.Clamp(_configTabs.GetValueOrDefault(ip.Instance),0,factories.Length-1);
        tabs.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.Source,tabs))ShowTab();};ShowTab();
        if(PendingMode(ip.Instance) is not null)stack.Children.Add(Text("模式待统一校验；生效后才能编辑配置。"));
        stack.Children.Add(tabs);
        return stack;
    }

    private (string Instance,Vector Offset)? _restoreParameterScroll;
    private readonly Dictionary<string,int> _configTabs=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,string> _parameterSearch=new(StringComparer.OrdinalIgnoreCase);
    private static TabItem SmallTab(string title)
    {
        return new TabItem { Header=title,FontSize=12.5,MinHeight=29,Padding=new Thickness(7,3),
            HeaderTemplate=new FuncDataTemplate<object>((item,_)=>new TextBlock{Text=item?.ToString(),FontSize=12.5,
                FontWeight=FontWeight.SemiBold,VerticalAlignment=VerticalAlignment.Center}) };
    }

    private Control BuildPeripheralSheet(Stm32OfficialIp ip,Stm32OfficialIpProfile profile,IReadOnlyList<string> active)
    {
        if(project==null||device==null)return Text("尚未加载工程。");
        var panel=new StackPanel{Spacing=5};
        var search=PinId(new TextBox{Watermark="搜索参数、分组或字段名",Text=_parameterSearch.GetValueOrDefault(ip.Instance)??""},"Stm32PeripheralParamSearch");
        panel.Children.Add(search);
        if(active.Count==0){panel.Children.Add(Text("先在 Mode 中启用外设，即可在此编辑各项参数。"));return panel;}
        var rows=new StackPanel{Spacing=2};
        var projectAtBuild=project;
        var ioc=Stm32IocDocument.Parse(string.IsNullOrWhiteSpace(project.VerifiedIoc)?project.InitialIoc:project.VerifiedIoc);
        var fields=Stm32PeripheralParameters.Project(device,profile,active,ioc,project.Actions);
        panel.Children.Add(rows);
        void Submit(Stm32PeripheralField f,string value)
        {
            if(busy||!ReferenceEquals(projectAtBuild,project)||TopLevel.GetTopLevel(panel)==null||PendingMode(ip.Instance)!=null)return;
            value=value.Trim();if(value==f.Value)return;
            if(!Stm32PeripheralParameters.Valid(f,value,out var problem)){SetStatus($"{ip.Instance}.{f.Parameter.Name}：{problem}");return;}
            var a=new Stm32OfficialAction(Stm32OfficialActionKind.IpParameter,ip.Instance,f.Parameter.Name,value);
            try{_=Stm32ActionRules.RenderAction(a);}catch(InvalidOperationException ex){SetStatus(ex.Message);return;}
            if(panel.FindAncestorOfType<ScrollViewer>() is {} scroll)_restoreParameterScroll=(ip.Instance,scroll.Offset);
            if(!AddActions([a]))return;SetStatus($"{ip.Instance}.{f.Parameter.Name} = {value}（本地已确认）。");
        }
        void Fill()
        {
            string query=search.Text?.Trim()??"";_parameterSearch[ip.Instance]=query;
            rows.Children.Clear();
            foreach(var group in fields.Where(f=>query.Length==0||new[]{f.Parameter.Name,f.Parameter.Label,f.Parameter.Group,f.Parameter.Description}
                    .Any(s=>s.Contains(query,StringComparison.OrdinalIgnoreCase))).GroupBy(f=>f.Parameter.Group))
            {
                var heading=new TextBlock{Text=string.IsNullOrWhiteSpace(group.Key)?"通用参数":group.Key,
                    Foreground=Ui.Accent,FontSize=12,FontWeight=FontWeight.SemiBold,TextWrapping=TextWrapping.Wrap};
                rows.Children.Add(new Border{Padding=new Thickness(5,4),Background=Ui.Subtle,Child=heading});
                foreach(var f in group)
                {
                    var p=f.Parameter;
                    var row=new Grid{ColumnDefinitions=new("0.95*,1.3*"),ColumnSpacing=6,Margin=new Thickness(2,1)};
                    var label=new TextBlock{Text=string.IsNullOrWhiteSpace(p.Label)?p.Name:p.Label.Trim(),
                        TextWrapping=TextWrapping.Wrap,FontSize=12,Foreground=Ui.Ink,VerticalAlignment=VerticalAlignment.Center};
                    string tip=p.Name+(string.IsNullOrWhiteSpace(p.Description)?"":"\n"+p.Description)
                        +(p.Minimum.Length+p.Maximum.Length>0?$"\n{p.Minimum} ～ {p.Maximum} {p.Unit}":"")+(f.Reason.Length>0?"\n"+f.Reason:"");
                    ToolTip.SetTip(label,tip);row.Children.Add(label);Control editor;
                    if(!f.Editable)
                    {
                        editor=new TextBlock{Text=string.IsNullOrWhiteSpace(f.Value)?"—":f.Value,FontSize=12,Foreground=Ui.Muted,TextWrapping=TextWrapping.Wrap,
                            VerticalAlignment=VerticalAlignment.Center};
                    }
                    else if(p.Choices.Count>0)
                    {
                        var choices=f.Choices.ToList();
                        if(f.Recorded&&f.Value.Length!=0&&choices.All(x=>x.Value!=f.Value))choices.Add(new(f.Value,f.Value+"（当前）",""));
                        var combo=new ComboBox{ItemsSource=choices,SelectedItem=choices.FirstOrDefault(x=>x.Value==f.Value),
                            HorizontalAlignment=HorizontalAlignment.Stretch,FontSize=12,MinWidth=0,MinHeight=26,Padding=new Thickness(5,2),
                            PlaceholderText="选择",ItemTemplate=new FuncDataTemplate<Stm32OfficialChoice>((c,_)=>new TextBlock{
                                Text=string.IsNullOrWhiteSpace(c?.Label)?c?.Value:c.Label.Trim(),TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12})};
                        combo.SelectionChanged+=(_,_)=>{if(combo.SelectedItem is Stm32OfficialChoice c)Submit(f,c.Value);};editor=combo;
                    } else {
                        var box=new TextBox{Text=f.Value,FontSize=12,MinWidth=0,MinHeight=26,Padding=new Thickness(5,2),
                            HorizontalAlignment=HorizontalAlignment.Stretch,Watermark=p.Unit.Length==0?"输入并回车":p.Unit};
                        box.KeyDown+=(_,e)=>{if(e.Key==Avalonia.Input.Key.Enter){Submit(f,box.Text??"");e.Handled=true;}
                            else if(e.Key==Avalonia.Input.Key.Escape){box.Text=f.Value;e.Handled=true;}};editor=box;
                    }
                    PinId(editor,"Stm32Field-"+ip.Instance+"-"+p.Name);
                    Avalonia.Automation.AutomationProperties.SetName(editor,ip.Instance+" "+label.Text);
                    ToolTip.SetTip(editor,tip);Grid.SetColumn(editor,1);row.Children.Add(editor);rows.Children.Add(row);
                }
            }
            if(rows.Children.Count==0)rows.Children.Add(Text("没有匹配的可显示参数。"));
        }
        search.TextChanged+=(_,_)=>Fill();Fill();return panel;
    }

    private static Grid SettingsRow(string caption,Control editor)
    {
        var row=new Grid {ColumnDefinitions=new("0.95*,1.3*"),ColumnSpacing=6};
        row.Children.Add(Text(caption));
        Grid.SetColumn(editor,1);row.Children.Add(editor);return row;
    }

    private static ComboBox ChoiceBox(IEnumerable<string> source,string hint,string? value=null)
    {
        var values=source.Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct().ToList();
        return new ComboBox { ItemsSource=values,SelectedItem=value!=null&&values.Contains(value)?value:null,
            HorizontalAlignment=HorizontalAlignment.Stretch,PlaceholderText=hint,MinWidth=0,MinHeight=27,
            Padding=new Thickness(5,2),FontSize=12 };
    }

    private static bool OwnRequest(string request,string instance) =>
        request.Equals(instance,StringComparison.OrdinalIgnoreCase)||request.StartsWith(instance+"_",StringComparison.OrdinalIgnoreCase);

    private readonly Dictionary<string,string> _dmaRequestSelection=new(StringComparer.OrdinalIgnoreCase);
    private Control BuildIpDmaTab(Stm32OfficialIp ip)
    {
        var panel=new StackPanel{Spacing=6};
        if(project==null||device==null)return panel;
        var captured=project;
        var ioc=Stm32IocDocument.Parse(string.IsNullOrWhiteSpace(project.VerifiedIoc)?project.InitialIoc:project.VerifiedIoc);
        int.TryParse(ioc.GetValueOrDefault("Dma.RequestsNb"),out int n);n=Math.Clamp(n,0,512);
        var assigned=Enumerable.Range(0,n).Select(i=>(Name:ioc.GetValueOrDefault("Dma.Request"+i,""),Index:i)).Where(x=>OwnRequest(x.Name,ip.Instance)).ToList();
        var profiles=device.Peripherals.Where(x=>x.Name is "DMA" or "BDMA" or "GPDMA" or "LPDMA").Select(database.LoadProfile).ToList();
        var declared=profiles.SelectMany(p=>p.Parameters).Where(p=>p.Name=="Request").SelectMany(p=>p.Choices).Select(c=>c.Label.Trim()).Where(x=>OwnRequest(x,ip.Instance))
            .Concat(profiles.SelectMany(p=>p.Modes).Select(m=>m.Name).Where(x=>OwnRequest(x,ip.Instance)));
        var candidates=declared.Concat(assigned.Select(x=>x.Name)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x).ToList();
        if(candidates.Count==0){panel.Children.Add(Text("此型号的 DMA 描述没有列出该实例的可用请求。"));return panel;}
        panel.Children.Add(Text("DMA 请求 / Requests",true));
        var select=PinId(ChoiceBox(candidates,"选择请求",_dmaRequestSelection.GetValueOrDefault(ip.Instance)??assigned.FirstOrDefault().Name),"Stm32DmaRequest-"+ip.Instance);
        foreach(var q in assigned){
            var lane=ioc.GetValueOrDefault($"Dma.{q.Name}.{q.Index}.Instance","未记录");
            var b=MakeButton(q.Name+" · "+lane,()=>{select.SelectedItem=q.Name;return Task.CompletedTask;});
            b.Content=new TextBlock{Text=q.Name+" · "+lane,TextWrapping=TextWrapping.Wrap};b.HorizontalAlignment=HorizontalAlignment.Stretch;
            panel.Children.Add(b);
        }
        panel.Children.Add(SettingsRow("请求",select));
        var info=new StackPanel{Spacing=5};panel.Children.Add(info);
        bool Submitting()=>busy||!ReferenceEquals(project,captured)||PendingMode(ip.Instance)!=null||TopLevel.GetTopLevel(panel)==null;
        bool Commit(Stm32OfficialAction action)
        {
            if(Submitting())return false;
            if(panel.FindAncestorOfType<ScrollViewer>() is {} scroll)_restoreParameterScroll=(ip.Instance,scroll.Offset);
            return AddActions([action]);
        }
        void Rebuild()
        {
            info.Children.Clear();
            if(select.SelectedItem is not string req){info.Children.Add(Text("从列表选取请求。已分配请求可直接修改通道与允许的参数。"));return;}
            _dmaRequestSelection[ip.Instance]=req;
            var view=Stm32NativeAuxiliary.DescribeDma(database,device,ioc,req);
            if(!view.Allocated){
                var add=PinId(MakeButton("添加请求",()=>{Commit(new(Stm32OfficialActionKind.DmaAdd,req));return Task.CompletedTask;},true),"Stm32DmaAdd");
                add.IsEnabled=view.CanAdd;info.Children.Add(add);
            }else{
                var line=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=5};
                line.Children.Add(Text("已配置："+view.Lane,true));
                var remove=PinId(MakeButton("移除",()=>{Commit(new(Stm32OfficialActionKind.DmaDelete,req));return Task.CompletedTask;}),"Stm32DmaRemove");
                remove.IsEnabled=view.CanDelete;Grid.SetColumn(remove,1);line.Children.Add(remove);info.Children.Add(line);
                var flow=PinId(ChoiceBox(view.Lanes,"未确定",view.Lane),"Stm32DmaLane-"+req);flow.IsEnabled=view.Lanes.Count>1;
                bool rolling=false;
                flow.SelectionChanged+=(_,_)=>{
                    if(rolling||flow.SelectedItem is not string lane||lane==view.Lane||Submitting())return;
                    if(!Commit(new(Stm32OfficialActionKind.DmaFlow,req,lane))){rolling=true;flow.SelectedItem=view.Lane;rolling=false;}
                };
                info.Children.Add(SettingsRow("通道 / 数据流",flow));
                foreach(var field in view.Fields){
                    Control editor;
                    if(field.Choices.Count<2){
                        var actual=new TextBlock{Text=string.IsNullOrWhiteSpace(field.Value)?"—":field.DisplayValue,FontSize=12,Foreground=Ui.Muted,TextWrapping=TextWrapping.Wrap};
                        ToolTip.SetTip(actual,"当前已记录值，关联规则未完整支持，保留只读。");editor=actual;
                    }else{
                        var cb=new ComboBox{ItemsSource=field.Choices,SelectedItem=field.Choices.FirstOrDefault(x=>x.Value==field.Value),HorizontalAlignment=HorizontalAlignment.Stretch,MinWidth=0,MinHeight=27,
                            Padding=new Thickness(5,2),FontSize=12,ItemTemplate=new FuncDataTemplate<Stm32OfficialChoice>((c,_)=>new TextBlock{Text=string.IsNullOrWhiteSpace(c?.Label)?c?.Value:c.Label,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12})};
                        bool reverting=false;
                        cb.SelectionChanged+=(_,_)=>{
                            if(reverting||cb.SelectedItem is not Stm32OfficialChoice value||value.Value==field.Value||Submitting())return;
                            if(!Commit(new(Stm32OfficialActionKind.DmaParameter,req,field.Name,value.Value,view.Lane))){
                                reverting=true;cb.SelectedItem=field.Choices.FirstOrDefault(x=>x.Value==field.Value);reverting=false;
                            }
                        };
                        editor=cb;
                    }
                    PinId(editor,"Stm32DmaField-"+req+"-"+field.Name);var row=SettingsRow(field.Label,editor);ToolTip.SetTip(row,field.Name+" · "+field.Value);info.Children.Add(row);
                }
            }
            if(view.Note.Length>0)info.Children.Add(new TextBlock{Text=view.Note,TextWrapping=TextWrapping.Wrap,FontSize=12,Foreground=Ui.Muted});
            info.Children.Add(new TextBlock{Text="以上原生配置写入 IOC；本机 HAL 源码生成对 DMA 及特殊外设中断仍有限制。",TextWrapping=TextWrapping.Wrap,FontSize=11,Foreground=Ui.Muted});
        }
        select.SelectionChanged+=(_,_)=>Rebuild();Rebuild();
        return panel;
    }

    private Control BuildIpNvicTab(Stm32OfficialIp ip)
    {
        var panel=new StackPanel{Spacing=6};
        if(project==null||device==null)return panel;
        var nvic=device.Peripherals.FirstOrDefault(x=>x.Name.Equals("NVIC",StringComparison.OrdinalIgnoreCase));
        if(nvic==null){panel.Children.Add(Text("未找到本型号的 NVIC 描述。"));return panel;}
        var profile=database.LoadProfile(nvic);
        var ioc=Stm32IocDocument.Parse(string.IsNullOrWhiteSpace(project.VerifiedIoc)?project.InitialIoc:project.VerifiedIoc);
        var global=ip.Name.Equals("NVIC",StringComparison.OrdinalIgnoreCase);
        var options=profile.Parameters.SelectMany(p=>p.Choices).Select(c=>(C:c,S:c.Value.Split(':')))
            .Where(x=>x.S.Length>=3&&x.S[0].EndsWith("_IRQn",StringComparison.OrdinalIgnoreCase)&&
                (global||x.S[2].Split(',').Any(n=>n.Equals(ip.Instance,StringComparison.OrdinalIgnoreCase))))
            .DistinctBy(x=>x.S[0],StringComparer.OrdinalIgnoreCase).ToList();
        if(options.Count==0){panel.Children.Add(Text("本型号的 NVIC 配置未列出与此实例关联的中断。"));return panel;}
        var prigroup=Stm32IocDocument.GetValue(ioc,nvic.Instance+".PriorityGroup")??profile.Parameters.FirstOrDefault(p=>p.Name=="PriorityGroup")?.DefaultValue;
        int? Maximum(string key)
        {
            var defs=profile.Parameters.Where(p=>p.Name==key&&(p.Conditions.Count==0||
                p.Conditions.All(c=>string.Equals(c,prigroup,StringComparison.OrdinalIgnoreCase)))).ToList();
            return defs.Count>0&&defs.All(x=>x.Maximum==defs[0].Maximum)&&int.TryParse(defs[0].Maximum,out var m)&&m>=0&&m<256?m:null;
        }
        var preMax=Maximum("PreemptionPriority");var subMax=Maximum("SubPriority");
        var search=new TextBox{Watermark="筛选中断名或说明",IsVisible=options.Count>5};panel.Children.Add(search);
        var rows=new StackPanel{Spacing=5};panel.Children.Add(rows);
        void Show()
        {
            rows.Children.Clear();string q=search.Text?.Trim()??"";
            foreach(var opt in options.Where(x=>x.S[0].Contains(q,StringComparison.OrdinalIgnoreCase)||x.C.Label.Contains(q,StringComparison.OrdinalIgnoreCase)))
            {
                string irq=opt.S[0];var raw=Stm32IocDocument.GetValue(ioc,nvic.Instance+"."+irq)?.Replace("\\:",":").Split(':')??[];
                bool active=raw.Length>0&&bool.TryParse(raw[0],out var a)&&a;
                string pre=raw.Length>1?raw[1]:"",sub=raw.Length>2?raw[2]:"";
                foreach(var edit in project.Actions.Where(a=>a.Target==irq))
                {if(edit.Kind==Stm32OfficialActionKind.NvicEnable)active=true;if(edit.Kind==Stm32OfficialActionKind.NvicDisable)active=false;
                 if(edit.Kind==Stm32OfficialActionKind.NvicPriority)pre=edit.Value;if(edit.Kind==Stm32OfficialActionKind.NvicSubpriority)sub=edit.Value;}
                var toggle=PinId(new CheckBox{Content=string.IsNullOrWhiteSpace(opt.C.Label)?irq:opt.C.Label,IsChecked=active,FontSize=12,MinHeight=25},"Stm32Irq-"+irq);
                ToolTip.SetTip(toggle,irq);toggle.Click+=(_,_)=>{if(!busy)AddActions([new(toggle.IsChecked==true?Stm32OfficialActionKind.NvicEnable:Stm32OfficialActionKind.NvicDisable,irq)]);};
                var group=new StackPanel{Spacing=2};group.Children.Add(toggle);
                if(active)
                {
                    foreach(var (key,limit,old,kind) in new[]{("抢占优先级",preMax,pre,Stm32OfficialActionKind.NvicPriority),("子优先级",subMax,sub,Stm32OfficialActionKind.NvicSubpriority)})
                    {
                        Control editor;
                        if(limit is {} max)
                        {
                            var cb=ChoiceBox(Enumerable.Range(0,max+1).Select(i=>i.ToString(CultureInfo.InvariantCulture)),"选择",old);
                            cb.SelectionChanged+=(_,_)=>{if(cb.SelectedItem is string v&&v!=old&&!busy)AddActions([new(kind,irq,"",v)]);};editor=cb;
                        }else editor=Text(old.Length==0?"优先级组尚未确定":old+"（只读）");
                        group.Children.Add(SettingsRow(key,editor));
                    }
                    group.Children.Add(SettingsRow("生成 IRQ 处理函数",Text("保留 IOC 设置（只读）")));
                }
                rows.Children.Add(group);
            }
        }
        search.TextChanged+=(_,_)=>Show();Show();return panel;
    }

    private Control BuildIpGpioTab(Stm32OfficialIp ip)
    {
        var panel=new StackPanel{Spacing=5};
        if(device is null)return panel;
        var map=PinAssignments;
        var assigned=device.Pins.Where(pin=>pin.IsIo&&!pin.IsVirtual&&map.TryGetValue(pin.Name,out var signal)&&
            (IsPeripheralSignal(ip.Instance,signal)||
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
