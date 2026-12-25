using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    // Only tests substitute a confirmed transaction; production always calls the official engine.
    private Func<Stm32OfficialProject,string,string,string?,string?,Action<string>?,CancellationToken,Task<Stm32PeripheralModeChange>>? _systemModeChangeOverride=null;
    private sealed record SystemModeChoice(string? Name,string Caption)
    { public override string ToString()=>Caption; }
    private sealed record SystemValueChoice(string Value,string Caption)
    { public override string ToString()=>Caption; }

    private static bool IsSystemIp(Stm32OfficialIp ip)=>ResourceCategory(ip).Order==0&&
        !ip.Name.Equals("GPIO",StringComparison.OrdinalIgnoreCase);

    private IReadOnlyList<string> SystemActiveModes(Stm32OfficialIp ip)
    {
        if(project is null)return [];
        // Current official mode reports outrank all raw .ioc residue. CubeMX can retain
        // historical unlisted pin/mode keys even after disabling an instance.
        if(IsVerified&&project.Actions.Count==0&&project.ConfirmedPeripheralModes?.TryGetValue(ip.Instance,out var confirmed)==true)
            return confirmed;
        var active=ConfirmedModes(ip.Instance).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // On imported/initial projects without a mode-query cache, these explicit IOC values
        // are authoritative for the standard oscillator and timebase selections.
        string raw=string.IsNullOrWhiteSpace(project.VerifiedIoc)?project.InitialIoc:project.VerifiedIoc;
        var fields=Stm32IocDocument.Parse(raw);
        var effectivePins=Stm32IocDocument.ActivePins(raw);
        if(ip.Instance.Equals("RCC",StringComparison.OrdinalIgnoreCase))
        {
            foreach(var osc in new[]{"HSE","LSE"})
            {
                var baseKey="RCC."+osc+"State";
                var state=fields.GetValueOrDefault(baseKey)??fields.GetValueOrDefault(baseKey+".Ext");
                if(fields.TryGetValue(baseKey,out var primary)&&fields.TryGetValue(baseKey+".Ext",out var extended)&&!primary.Equals(extended,StringComparison.OrdinalIgnoreCase))continue;
                bool physicallyActive=effectivePins.Values.Any(signal=>osc=="HSE"?
                    signal.EndsWith("_OSC_IN",StringComparison.OrdinalIgnoreCase)||signal.EndsWith("_OSC_OUT",StringComparison.OrdinalIgnoreCase):
                    signal.Contains("OSC32",StringComparison.OrdinalIgnoreCase));
                if(!physicallyActive)continue;
                if(state?.Equals("RCC_"+osc+"_BYPASS",StringComparison.OrdinalIgnoreCase)==true)
                    active.Add(osc+"-External-Clock-Source");
                else if(state?.Equals("RCC_"+osc+"_ON",StringComparison.OrdinalIgnoreCase)==true)
                    active.Add(osc+"-External-Oscillator");
            }
        }
        if(ip.Instance.StartsWith("SYS",StringComparison.OrdinalIgnoreCase))
        {
            foreach(var pin in effectivePins)
                if(pin.Key.StartsWith("VP_"+ip.Instance+"_VS_",StringComparison.OrdinalIgnoreCase))
                {
                    var mode=Stm32IocDocument.GetValue(fields,pin.Key+".Mode");
                    if(!string.IsNullOrWhiteSpace(mode))active.Add(mode);
                }
        }
        return active.ToArray();
    }

    private static Border SystemSection(string title,Control child)=>new()
    {
        BorderBrush=Ui.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(5),
        Padding=new Thickness(9),Child=new StackPanel{Spacing=8,Children={
            new TextBlock{Text=title,FontSize=13,FontWeight=FontWeight.SemiBold,Foreground=Ui.Ink},child}}
    };

    private Control BuildSystemIpEditor(Stm32OfficialIp ip,Stm32OfficialIpProfile profile)
    {
        var stack=new StackPanel{Spacing=9};
        stack.Children.Add(Text($"{ip.Instance} 配置 / Configuration",true));
        if(ip.Name=="NVIC"){
            stack.Children.Add(BuildIpNvicTab(ip));return Card(stack);
        }
        stack.Children.Add(Text("Mode and Configuration · 按当前器件官方模式组配置"));
        var groups=Stm32OfficialSystemModes.Groups(device!,profile);
        var active=SystemActiveModes(ip);
        var modePanel=new StackPanel{Spacing=9};
        foreach(var group in groups)
        {
            var selected=group.Options.Where(o=>active.Contains(o.Name,StringComparer.OrdinalIgnoreCase)).ToArray();
            string groupTitle=Stm32ChineseUi.Field(group.Name,group.Label);
            if(group.Exclusive)
            {
                var options=new List<SystemModeChoice>();
                if(group.AllowDisable)options.Add(new(null,"禁用 / Disable"));
                options.AddRange(group.Options.Select(o=>new SystemModeChoice(o.Name,Stm32ChineseUi.WithToken(Stm32ChineseUi.Mode(o.Name,o.Label),o.Name))));
                var selectedChoice=selected.Length==1?options.FirstOrDefault(o=>o.Name==selected[0].Name):
                    selected.Length==0&&group.AllowDisable?options.FirstOrDefault(o=>o.Name is null):null;
                var combo=PinId(new ComboBox{ItemsSource=options,SelectedItem=selectedChoice,PlaceholderText="选择模式 / Select mode",
                    HorizontalAlignment=HorizontalAlignment.Stretch,IsEnabled=!busy},"Stm32SystemGroup-"+ip.Instance+"-"+group.Name);
                ToolTip.SetTip(combo,"按照本型号官方 XML 定义独立配置 "+group.Label+"；实际可用性由本地校验判定。");
                combo.SelectionChanged+=async(_,_) =>
                {
                    if(busy||combo.SelectedItem is not SystemModeChoice choice||ReferenceEquals(choice,selectedChoice))return;
                    await ApplyPeripheralModeAsync(ip,choice.Name,group.Name);
                };
                modePanel.Children.Add(Field(groupTitle,combo));
            }
            else
            {
                var switches=new StackPanel{Spacing=4};
                foreach(var option in group.Options)
                {
                    bool initial=selected.Any(s=>s.Name==option.Name);
                    var toggle=PinId(new CheckBox{
                        Content=group.Options.Count==1?groupTitle:Stm32ChineseUi.Mode(option.Name,option.Label),
                        IsChecked=initial,IsEnabled=!busy&&(group.AllowDisable||!initial),
                        VerticalAlignment=VerticalAlignment.Center},
                        "Stm32SystemMode-"+ip.Instance+"-"+group.Name+"-"+option.Name);
                    if(option.Diagnostics.Count>0)ToolTip.SetTip(toggle,string.Join("；",option.Diagnostics));
                    toggle.IsCheckedChanged+=async(_,_) =>
                    {
                        if(busy||toggle.IsChecked==initial)return;
                        if(toggle.IsChecked==true)await ApplyPeripheralModeAsync(ip,option.Name,group.Name);
                        else if(group.AllowDisable)await ApplyPeripheralModeAsync(ip,null,group.Name,option.Name);
                    };
                    switches.Children.Add(toggle);
                }
                modePanel.Children.Add(group.Options.Count==1?switches:Field(groupTitle,switches));
            }
        }
        if(groups.Count==0)modePanel.Children.Add(Text("此系统模块的配置主要在下方参数或对应 GPIO / NVIC 设置中完成。"));
        ShowModeNotice(modePanel,ip);
        stack.Children.Add(SystemSection("Mode / 模式",modePanel));

        var tabs=new TabControl();
        var factories=new List<(string Name,Func<Control> Make)>{("参数",()=>BuildSystemParameterPanel(ip,profile)),("GPIO",()=>BuildIpGpioTab(ip)),("NVIC",()=>BuildIpNvicTab(ip))};
        if(ip.Name is not("RCC" or "SYS" or "DEBUG"))factories.Add(("DMA",()=>BuildIpDmaTab(ip)));
        foreach(var x in factories)tabs.Items.Add(SmallTab(x.Name));
        void ShowTab(){
            if(tabs.SelectedIndex<0||tabs.SelectedItem is not TabItem tab)return;
            _configTabs[ip.Instance]=tabs.SelectedIndex;if(tab.Content==null)tab.Content=factories[tabs.SelectedIndex].Make();
        }
        tabs.SelectedIndex=Math.Clamp(_configTabs.GetValueOrDefault(ip.Instance),0,factories.Count-1);
        tabs.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.Source,tabs))ShowTab();};ShowTab();
        stack.Children.Add(SystemSection("Configuration / 配置",tabs));
        if(ip.Instance.Equals("RCC",StringComparison.OrdinalIgnoreCase))
            stack.Children.Add(MakeButton("打开时钟树 / Clock Configuration",()=>SwitchPageAsync("clock"),true));
        return Card(stack);
    }

    private Control BuildSystemParameterPanel(Stm32OfficialIp ip,Stm32OfficialIpProfile profile)
    {
        var root=new StackPanel{Spacing=8};
        var search=PinId(new TextBox{Watermark="搜索参数名称或说明"},"Stm32SystemParameterSearch-"+ip.Instance);
        var rows=new StackPanel{Spacing=7};root.Children.Add(search);root.Children.Add(rows);
        var raw=project is null?"":string.IsNullOrWhiteSpace(project.VerifiedIoc)?project.InitialIoc:project.VerifiedIoc;
        var fields=Stm32IocDocument.Parse(raw);
        var pending=project?.Actions.Where(a=>a.Kind==Stm32OfficialActionKind.IpParameter&&Stm32OfficialPinEditing.Same(a.Target,ip.Instance))
            .GroupBy(a=>a.Name,StringComparer.OrdinalIgnoreCase).ToDictionary(x=>x.Key,x=>x.Last().Value,StringComparer.OrdinalIgnoreCase)
            ??new Dictionary<string,string>();
        var all=profile.Parameters.Where(p=>p.Visible&&!string.IsNullOrWhiteSpace(p.Name)).GroupBy(p=>p.Name,StringComparer.OrdinalIgnoreCase)
            .Select(group=>
            {
                var unique=ip.Instance.Equals("RCC",StringComparison.OrdinalIgnoreCase)
                    ?Stm32ClockReadback.ActiveOscillatorDefinitions(group,group.Key,fields).ToArray():group.ToArray();
                var actual=pending.GetValueOrDefault(group.Key)??Stm32IocDocument.GetValue(fields,ip.Instance+"."+group.Key);
                // A simultaneous profile variant with different legal values is not something to
                // guess. Prefer a unique unconditional variant or a unique candidate matching the
                // official current value; otherwise display the actual value read-only.
                var common=unique.Where(p=>p.Conditions.Count==0).ToArray();
                var matching=actual is null?Array.Empty<Stm32OfficialParameter>():unique.Where(p=>p.Choices.Any(c=>c.Value==actual)).ToArray();
                var selected=common.Length==1?common[0]:unique.Length==1?unique[0]:matching.Length==1?matching[0]:unique[0];
                bool unambiguous=common.Length==1||unique.Length==1||matching.Length==1||
                    unique.All(p=>p.Type==selected.Type&&p.DefaultValue==selected.DefaultValue&&p.Minimum==selected.Minimum&&p.Maximum==selected.Maximum&&
                        p.Choices.Select(c=>c.Value).SequenceEqual(selected.Choices.Select(c=>c.Value)));
                bool editable=unambiguous&&!selected.Type.Equals("uniqueElementList",StringComparison.OrdinalIgnoreCase)&&
                    (string.IsNullOrWhiteSpace(selected.Display)||selected.Display.Trim().Equals("value",StringComparison.OrdinalIgnoreCase))&&
                    (selected.Choices.Count>0||selected.Type.Contains("int",StringComparison.OrdinalIgnoreCase)||
                        selected.Type.Equals("double",StringComparison.OrdinalIgnoreCase)||selected.Type.Equals("float",StringComparison.OrdinalIgnoreCase));
                return (P:selected,Actual:actual,Editable:editable);
            }).ToArray();
        void Fill()
        {
            rows.Children.Clear();var q=(search.Text??"").Trim();
            var filtered=all.Where(x=>Stm32ChineseUi.Matches(q,x.P,x.Actual??x.P.DefaultValue)).GroupBy(x=>string.IsNullOrWhiteSpace(x.P.Group)?"General Parameters":x.P.Group);
            foreach(var section in filtered)
            {
                var panel=new StackPanel{Spacing=7};
                foreach(var x in section)
                {
                    var p=x.P;
                    string label=Stm32ChineseUi.Field(p.Name,p.Label);
                    string val=x.Actual??p.DefaultValue;
                    var choices=p.Choices.Where(c=>!string.IsNullOrWhiteSpace(c.Value)).DistinctBy(c=>c.Value).Select(c=>new SystemValueChoice(c.Value,
                        Stm32ChineseUi.WithToken(Stm32ChineseUi.Value(c.Value,c.Label),c.Value))).ToList();
                    string id="Stm32SystemParameter-"+ip.Instance+"-"+p.Name;
                    Control input;
                    if(x.Editable&&choices.Count>0)
                    {
                        if(val.Length>0&&choices.All(c=>c.Value!=val))choices.Add(new(val,val+"（当前）"));
                        var combo=PinId(new ComboBox{ItemsSource=choices,SelectedItem=choices.FirstOrDefault(c=>c.Value==val),
                            HorizontalAlignment=HorizontalAlignment.Stretch,IsEnabled=!busy},id);
                        combo.SelectionChanged+=async(_,_)=>{if(!busy&&combo.SelectedItem is SystemValueChoice c&&c.Value!=val)
                            await ApplySystemParameterAsync(ip,p,c.Value);};
                        input=combo;
                    }
                    else if(x.Editable)
                    {
                        var box=PinId(new TextBox{Text=val,IsReadOnly=busy,Watermark=p.DefaultValue},id);
                        bool submitted=false;
                        async Task Accept()
                        {
                            if(busy||submitted)return;
                            var text=(box.Text??"").Trim();
                            if(text==val)return;
                            if(!decimal.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var number)&&
                               !decimal.TryParse(text,NumberStyles.Float,CultureInfo.CurrentCulture,out number))
                            {box.Text=val;SetStatus("请输入有效数字。");return;}
                            if((p.Type.Contains("int",StringComparison.OrdinalIgnoreCase)&&decimal.Truncate(number)!=number)||
                               (decimal.TryParse(p.Minimum,NumberStyles.Float,CultureInfo.InvariantCulture,out var min)&&number<min)||
                               (decimal.TryParse(p.Maximum,NumberStyles.Float,CultureInfo.InvariantCulture,out var max)&&number>max))
                            {box.Text=val;SetStatus("超出官方参数范围，工程未修改。");return;}
                            submitted=true;await ApplySystemParameterAsync(ip,p,number.ToString(CultureInfo.InvariantCulture));
                        }
                        box.KeyDown+=async(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await Accept();}else if(e.Key==Key.Escape){box.Text=val;box.SelectAll();e.Handled=true;}};
                        box.LostFocus+=async(_,_)=>await Accept();
                        input=box;
                    }
                    else
                    {
                        input=PinId(new TextBox{Text=choices.FirstOrDefault(c=>c.Value==val)?.Caption??(val.Length==0?"—":val),IsReadOnly=true},
                            id);
                        ToolTip.SetTip(input,"此项由官方条件决定或自动计算，未确认可写域时只读显示。");
                    }
                    ToolTip.SetTip(input,p.Name+" · "+p.Label+"\n原值："+val+"\n"+p.Description);
                    var line=new StackPanel{Spacing=2};
                    line.Children.Add(Field(label,input));
                    if(x.Actual is null&&val.Length>0)line.Children.Add(Text("官方参数默认值，尚未在 IOC 中明确；修改后需经本地规则确认。"));
                    panel.Children.Add(line);
                }
                rows.Children.Add(SystemSection(Stm32ChineseUi.Group(section.Key),panel));
            }
            if(rows.Children.Count==0)rows.Children.Add(Text("此模式没有公开的可配置参数。"));
        }
        search.TextChanged+=(_,_)=>Fill();Fill();return root;
    }

    private async Task ApplySystemParameterAsync(Stm32OfficialIp ip,Stm32OfficialParameter parameter,string value)
    {
        if(project is null||busy||HoldForTrustZoneChoice())return;
        var action=new Stm32OfficialAction(Stm32OfficialActionKind.IpParameter,ip.Instance,parameter.Name,value);
        if(ip.Instance.Equals("RCC",StringComparison.OrdinalIgnoreCase))
        {
            await ApplyClockChangeAsync(action,"Stm32SystemParameter-"+ip.Instance+"-"+parameter.Name);
            return;
        }
        var source=project;var snapshot=Stm32OfficialProjectStore.Clone(source);
        var fingerprint=Stm32OfficialProjectStore.Fingerprint(source);
        using var cts=new CancellationTokenSource();operation=cts;SetBusy(true,true);
        string notice="未修改工程。";
        try
        {
            SetStatus($"正在本地验证 {ip.Instance}.{parameter.Name}…");
            string baseline=snapshot.VerifiedIoc;
            if(!IsVerified)
            {
                var preflight=await engine.ValidateAsync(snapshot,cancellationToken:cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if(!preflight.Succeeded){notice="原工程尚未通过本地校验："+string.Join("；",preflight.Errors);return;}
                baseline=preflight.Ioc;
            }
            snapshot.Actions.Add(action);
            var result=await engine.ValidateAsync(snapshot,cancellationToken:cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            lastErrors=result.Errors;lastLog=result.Log;
            var before=Stm32IocDocument.ActivePins(baseline);
            var after=Stm32IocDocument.ActivePins(result.Ioc);
            if(!result.Succeeded){notice="本地校验未接受此参数："+string.Join("；",result.Errors);return;}
            if(before.Count!=after.Count||before.Any(k=>!after.TryGetValue(k.Key,out var v)||v!=k.Value))
            {notice="该设置会改变已配置引脚，未修改工程。请先明确调整对应模式。";return;}
            if(!ReferenceEquals(project,source)||Stm32OfficialProjectStore.Fingerprint(source)!=fingerprint)
            {notice="工程已改变，没有应用之前的结果。";return;}
            cts.Token.ThrowIfCancellationRequested();
            undo.Push(Stm32OfficialProjectStore.Clone(source));redo.Clear();
            var confirmed=engine.Confirm(snapshot,null,cts.Token);if(!confirmed.Succeeded){notice=string.Join("；",confirmed.Errors);return;}project=confirmed.Project!;dirty=true;
            notice=$"已在本地确认 {ip.Instance}.{parameter.Name} = {value}。";
        }
        catch(OperationCanceledException){notice="已取消，工程未更改。";}
        catch(Exception ex){notice="未更改工程："+ex.Message;lastLog=ex.ToString();lastErrors=[ex.Message];}
        finally{operation=null;SetBusy(false);_modeNoticeProject=project;_modeNoticeInstance=ip.Instance;_modeNotice=notice;RefreshWorkspace();SetStatus(notice);}
    }
}