using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    private Control? BuildScopedClockPreview()
    {
        if(project is null || device is null)return null;
        var reference=device.Entry.ReferenceName;
        var snapshot=Stm32LpbamClockSnapshot.Read(IsVerified ? project.VerifiedIoc : null,reference);
        bool fromVerified=snapshot.IsMultiConfiguration;
        if(!fromVerified)snapshot=Stm32LpbamClockSnapshot.Read(project.InitialIoc,reference);
        if(!snapshot.IsMultiConfiguration)return null;
        _clockView=null;_clockNote=null;_clockRestoreFocusId=null;
        if(snapshot.Scopes.Count==0)
            return Card(Text("该 IOC 有多个配置，但未识别出可核对的主工程和 LPBAM 应用。未显示推测的普通时钟树，也未修改工程。"));
        var rcc=device.Peripherals.FirstOrDefault(p=>p.Name.Equals("RCC",StringComparison.OrdinalIgnoreCase));
        var profile=rcc is null ? null : database.LoadProfile(rcc);
        var panel=new DockPanel();
        var scopePicker=new ComboBox { ItemsSource=snapshot.Scopes,SelectedIndex=0, MinWidth=170 };
        AutomationProperties.SetAutomationId(scopePicker,"stm32-clock-scope");
        var head=new StackPanel { Orientation=Orientation.Vertical,Spacing=4,Margin=new Avalonia.Thickness(8,4) };
        head.Children.Add(scopePicker);
        head.Children.Add(Text((fromVerified?"官方校验快照":"导入时的 IOC 快照")+
            "，按所选配置只读显示。未读取到的派生值显示为 —；暂不支持向多配置 IOC 写入时钟。"));
        DockPanel.SetDock(head,Dock.Top);panel.Children.Add(head);
        var content=new ContentControl { HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch };
        panel.Children.Add(content);
        void Show()
        {
            if(scopePicker.SelectedItem is not Stm32LpbamClockScope scope)return;
            var graph=database.LoadClock(device,new Dictionary<string,bool>{{"S_LPBAM_CONF",scope.IsApplication},{"S_SECURE",false}});
            // The official CLI actions in this version address the main project; do not let an
            // apparent child edit write into the wrong configuration. Keep the viewport scrollable.
            content.Content=new Stm32OfficialClockView(graph,profile?.Parameters.ToArray()??[],scope.Fields,
                (_,_)=>{},(_,_,_,_)=>{},SetStatus,default,_=>{},profile?.SelectableModes??[],reference,readOnly:true);
        }
        scopePicker.SelectionChanged+=(_,_)=>Show();Show();return panel;
    }
}
