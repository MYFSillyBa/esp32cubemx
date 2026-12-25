using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{

    private Control BuildPinEditor(Stm32OfficialPin pin)
    {
        var stack=new StackPanel{Spacing=7,Margin=new Thickness(5)};
        stack.Children.Add(Text("引脚属性",true));
        stack.Children.Add(new Border{Background=Brush.Parse("#E2EFF2"),Padding=new Thickness(12),CornerRadius=new CornerRadius(3),
            Child=Stack(Text("焊盘 "+pin.Position+" · "+(pin.IsIo?"输入/输出 (I/O)":pin.Type)),Text(pin.Name,true))});
        if(project is null) return stack;
        var siblings=device?.Pins.Where(p=>!p.IsVirtual&&Stm32OfficialPackageView.SamePhysicalPosition(p.Position,pin.Position)).DistinctBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).ToArray()??[];
        if(siblings.Length>1)
        {
            var aliases=PinId(new ComboBox{ItemsSource=siblings.Select(p=>p.Name).ToArray(),SelectedItem=pin.Name,HorizontalAlignment=HorizontalAlignment.Stretch},"Stm32PhysicalAliases");
            aliases.SelectionChanged+=(_,_)=>{if(aliases.SelectedItem is string name&&name!=pin.Name){selectedPin=name;_selectedPosition=pin.Position;_inspectorIndex=0;RefreshWorkspace();}};
            stack.Children.Add(Field("同一物理焊盘的官方名称",aliases));
        }
        var map=PinAssignments;var old=map.GetValueOrDefault(pin.Name)??"";
        var options=Stm32OfficialPinEditing.Choices(pin,old);
        if(options.Count<=1){stack.Children.Add(Text("此焊盘没有可配置信号；电源、地和固定功能不会被当作 GPIO。"));return stack;}
        if(!Stm32OfficialPinAliases.Addressable(device,pin.Name))
        {
            stack.Children.Add(Text("此焊盘的官方名称含空格或特殊符号，当前命令接口未证实能无歧义定位。为避免改错引脚，此处只读；请在 STM32CubeMX 中配置后导入 IOC。"));
            stack.Children.Add(Text("官方信号："+string.Join(" / ",options.Skip(1).Select(c=>c.Caption))));
            if(old.Length>0)stack.Children.Add(Text("当前配置："+old));
            return stack;
        }
        var choice=PinId(new ComboBox{ItemsSource=options,HorizontalAlignment=HorizontalAlignment.Stretch,
            SelectedItem=options.FirstOrDefault(c=>Stm32OfficialPinEditing.Same(c.Value,old))??options[0],
            ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<Stm32PinChoice>((c,_)=>Stm32ChineseUi.Caption(c is null?"":Stm32ChineseUi.Pin(c),c?.Value??"",c?.Caption))},"Stm32PinFunction");
        var label=PinId(new TextBox{Text=Stm32OfficialPinEditing.Parameter(project,pin.Name,"GPIO_Label"), Watermark="自定义信号名称，例如 LED_STATUS"},"Stm32PinLabel");
        var locked=PinId(new CheckBox{Content="锁定引脚",IsChecked=Stm32OfficialPinEditing.Locked(project,pin.Name)},"Stm32PinLock");
        ToolTip.SetTip(locked,"防止在本工具中意外更改该引脚的功能。取消后可重新分配，不改变芯片电气参数。");
        stack.Children.Add(Field("功能",choice));stack.Children.Add(Field("信号标签",label));
        string variant=RequiredPinMode(pin);
        var remap=PinId(new CheckBox{Content="随本次应用启用 SYS."+variant,IsVisible=variant.Length>0,IsChecked=false},"Stm32PinRemap");
        if(variant.Length>0){stack.Children.Add(Text($"这是同一物理脚的替代映射，原厂要求先启用 SYS.{variant}。未勾选不会改变重映射。"));stack.Children.Add(remap);}
        var details=Text("");stack.Children.Add(details);
        var fields=new StackPanel{Spacing=7};stack.Children.Add(fields);stack.Children.Add(locked);
        var edits=new Dictionary<string,string>(StringComparer.Ordinal);
        var profile=LoadGpioProfile();
        void Draw()
        {
            edits.Clear();fields.Children.Clear();
            if(choice.SelectedItem is not Stm32PinChoice c)return;
            bool assigned=c.Value.Length>0;label.IsEnabled=assigned;locked.IsEnabled=assigned||Stm32OfficialPinEditing.Locked(project,pin.Name);
            string? owner=Stm32OfficialPinEditing.OwnerOf(map,pin.Name,c);
            details.Text=owner is not null?$"此信号已由 {owner} 分配。":
                c.Alternate is int af?$"复用功能 AF{af} · {c.Value}":assigned?$"官方信号：{Stm32ChineseUi.Signal(c.Value)}":"";
            details.IsVisible=details.Text.Length!=0;
            if(!assigned||profile is null)return;
            var modeChoice=device is not null&&Stm32OfficialPinEditing.Same(c.Value,old)?
                Stm32NativeModeRules.ResolveGpioChoice(database,device,c,Stm32OfficialPinEditing.Parameter(project,pin.Name,"Mode")):c;
            foreach(var spec in Stm32PinGpioFields.For(profile,modeChoice))
            {
                var p=spec.Parameter;string value=Stm32OfficialPinEditing.Same(c.Value,old)?Stm32OfficialPinEditing.Parameter(project,pin.Name,p.Name,p.DefaultValue):p.DefaultValue;
                var choices=spec.Choices;
                if(choices.Count==0)continue;
                if(p.Name.StartsWith("GPIO_Pu",StringComparison.Ordinal)&&choices.Any(v=>v.Value=="GPIO_NOPULL")&&
                    choices.All(v=>v.Value is "GPIO_NOPULL" or "GPIO_PULLUP" or "GPIO_PULLDOWN"))
                {
                    if(choices.Count==1)continue;
                    var up=PinId(new CheckBox{Content="内部上拉",IsChecked=value=="GPIO_PULLUP",IsEnabled=choices.Any(v=>v.Value=="GPIO_PULLUP")},"Stm32PinPullUp");
                    var down=PinId(new CheckBox{Content="内部下拉",IsChecked=value=="GPIO_PULLDOWN",IsEnabled=choices.Any(v=>v.Value=="GPIO_PULLDOWN")},"Stm32PinPullDown");
                    up.Click+=(_,_)=>{if(up.IsChecked==true)down.IsChecked=false;edits[p.Name]=up.IsChecked==true?"GPIO_PULLUP":down.IsChecked==true?"GPIO_PULLDOWN":"GPIO_NOPULL";};
                    down.Click+=(_,_)=>{if(down.IsChecked==true)up.IsChecked=false;edits[p.Name]=down.IsChecked==true?"GPIO_PULLDOWN":up.IsChecked==true?"GPIO_PULLUP":"GPIO_NOPULL";};
                    fields.Children.Add(new WrapPanel{Children={up,down}});continue;
                }
                if(p.Name=="PinState"&&choices.Any(v=>v.Value=="GPIO_PIN_SET")&&choices.Any(v=>v.Value=="GPIO_PIN_RESET"))
                {
                    var high=PinId(new CheckBox{Content="初始高电平",IsChecked=value=="GPIO_PIN_SET"},"Stm32PinInitialHigh");
                    high.Click+=(_,_)=>edits[p.Name]=high.IsChecked==true?"GPIO_PIN_SET":"GPIO_PIN_RESET";fields.Children.Add(high);continue;
                }
                if(choices.Count<2)continue;
                string title=p.Name.Contains("EXTI",StringComparison.OrdinalIgnoreCase)?"中断/事件触发方式":Stm32ChineseUi.Field(p.Name,p.Label);
                var list=PinId(new ComboBox{ItemsSource=choices.ToList(),SelectedItem=choices.FirstOrDefault(o=>o.Value==value),
                    HorizontalAlignment=HorizontalAlignment.Stretch,ItemTemplate=Stm32ChineseUi.EnumTemplate()},"Stm32PinParam_"+p.Name);
                ToolTip.SetTip(list,p.Name+" · "+p.Label+(p.Description.Length>0?"\n"+p.Description:""));
                list.SelectionChanged+=(_,_)=>{if(list.SelectedItem is Stm32OfficialChoice selected)edits[p.Name]=selected.Value;};
                fields.Children.Add(Field(title,list));
            }
        }
        choice.SelectionChanged+=(_,_)=>Draw();Draw();
        var apply=PinId(MakeButton("应用引脚配置",()=>
        {
            if(choice.SelectedItem is Stm32PinChoice selected)CommitPin(pin,selected,label.Text??"",locked.IsChecked==true,edits,remap.IsChecked==true);
            return Task.CompletedTask;
        },true),"Stm32PinApply");
        apply.HorizontalAlignment=HorizontalAlignment.Stretch;apply.HorizontalContentAlignment=HorizontalAlignment.Center;stack.Children.Add(apply);
        return stack;
    }

    private string RequiredPinMode(Stm32OfficialPin pin)
    {
        if(project is null||device is null||pin.Variant is not ("PINREMAP" or "PINREMAP_10_12")||PinAssignments.ContainsKey(pin.Name))return "";
        if(project.Actions.Any(a=>a.Kind==Stm32OfficialActionKind.Mode&&a.Target=="SYS"&&a.Name==pin.Variant))return "";
        var data=Stm32IocDocument.Parse(string.IsNullOrWhiteSpace(project.VerifiedIoc)?project.InitialIoc:project.VerifiedIoc);
        if(data.Any(kv=>kv.Key.StartsWith("VP_SYS_",StringComparison.Ordinal)&&kv.Key.EndsWith(".Mode",StringComparison.Ordinal)&&kv.Value==pin.Variant))return "";
        var sys=device.Peripherals.FirstOrDefault(i=>i.Instance=="SYS");
        return sys is not null&&database.LoadProfile(sys).Modes.Any(m=>m.Name==pin.Variant&&!m.Abstract)?pin.Variant:"";
    }

    private void CommitPin(Stm32OfficialPin pin,Stm32PinChoice next,string label,bool locked,IEnumerable<KeyValuePair<string,string>> parameters,bool enableVariant=false)
    {
        if(project is null||busy)return;
        if(!Stm32OfficialPinAliases.Addressable(device,pin.Name,next.Value)){SetStatus("这个官方引脚/信号名暂时无法通过命令接口无歧义定位，配置未更改。");return;}
        var map=PinAssignments;
        var samePosition=device?.Pins.FirstOrDefault(p=>!p.IsVirtual&&p.IsIo&&Stm32OfficialPackageView.SamePhysicalPosition(p.Position,pin.Position)&&p.Name!=pin.Name&&map.ContainsKey(p.Name));
        if(next.Value.Length>0&&samePosition is not null){SetStatus($"焊盘 {pin.Position} 已分配给 {samePosition.Name}，请先取消旧分配。");return;}
string old=map.GetValueOrDefault(pin.Name)??"";
        var wasLocked=Stm32OfficialPinEditing.Locked(project,pin.Name);
        if(wasLocked&&locked&&!Stm32OfficialPinEditing.Same(old,next.Value)){SetStatus("请先取消当前引脚的锁定。");return;}
        if(Stm32OfficialPinEditing.OwnerOf(map,pin.Name,next) is {} other){SetStatus($"{next.Value} 已分配给 {other}，请先取消该引脚的分配。");return;}
        label=label.Trim();var priorLabel=Stm32OfficialPinEditing.Parameter(project,pin.Name,"GPIO_Label");
        if(next.Value.Length!=0&&priorLabel!=label&&!Stm32OfficialPinEditing.ValidLabel(label)){SetStatus("标签必须是有效的 C 标识符，例如 LED_STATUS（字母、数字、下划线，且不能以数字开头）。");return;}
        var actions=new List<Stm32OfficialAction>();
        var variant=RequiredPinMode(pin);
        if(next.Value.Length>0&&variant.Length>0)
        {
            if(!enableVariant){SetStatus($"请在引脚属性中勾选启用 SYS.{variant}，再应用。");return;}
            actions.Add(new(Stm32OfficialActionKind.Mode,"SYS",variant));
        }
        bool changed=!Stm32OfficialPinEditing.Same(old,next.Value);
        if(changed&&old.Length!=0)actions.Add(new(Stm32OfficialActionKind.Pin,pin.Name,""));
        if(next.Value.Length!=0)
        {
            if(changed)actions.Add(new(Stm32OfficialActionKind.Pin,pin.Name,next.Value));
            if((changed&&label.Length!=0)||(!changed&&priorLabel!=label))actions.Add(new(Stm32OfficialActionKind.GpioParameter,pin.Name,"GPIO_Label",label));
            foreach(var (k,v) in parameters)
                if(changed||Stm32OfficialPinEditing.Parameter(project,pin.Name,k)!=v)actions.Add(new(Stm32OfficialActionKind.GpioParameter,pin.Name,k,v));
        }
        else locked=false;
        if(actions.Count==0&&wasLocked==locked){SetStatus("引脚配置没有变化。");return;}
        selectedPin=pin.Name;_selectedPosition=pin.Position;_inspectorIndex=0;
        if(!EditProject(p=>{p.Actions.AddRange(actions); Stm32OfficialPinEditing.SetLocked(p,pin.Name,locked);}))return;
        SetStatus(next.Value.Length==0?$"{pin.Name} 已取消分配。":$"已应用 {pin.Name} → {Stm32ChineseUi.Pin(next)}"+(label.Length>0?$"（{label}）":"")+"。");
    }

}