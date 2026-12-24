using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static Control PackageView(Control viewport) => viewport.GetVisualAncestors().OfType<Control>()
        .First(c=>c.GetType().Name=="Stm32OfficialPackageView");
    private static T Read<T>(Control c,string property) =>
        (T)(c.GetType().GetProperty(property)?.GetValue(c)??throw new MissingMemberException(property));
    private static string? Selected(Window w)=>(string?)w.GetType().GetField("selectedPin", BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(w);
    private static Point Project(Window w,Control pad) => pad.TranslatePoint(new Point(pad.Bounds.Width/2,pad.Bounds.Height/2),w)??throw new InvalidOperationException("detached pad");
    private static double Distance(Point a,Point b)=>Math.Sqrt(Math.Pow(a.X-b.X,2)+Math.Pow(a.Y-b.Y,2));
    private static partial void CheckPins(Window w,Stm32OfficialDevice device,string projectPath)
    {
        var viewport=Find(w,"stm32-pin-viewport")??throw new InvalidOperationException("no official chip viewport");
        var view=PackageView(viewport);
        var candidates=device.Pins.Where(p=>p.IsIo&&!p.IsVirtual).ToArray();
        var padName=candidates.FirstOrDefault(p=>p.Name=="PA9")?.Name??candidates.First().Name;
        Control Pad()=>Find(w,"stm32-pin-"+padName)??throw new InvalidOperationException("no clickable drawn pad for "+padName);
        var pad=Pad();
        Point anchor=Project(w,pad);double initial=Read<double>(view,"ZoomFactor");
        w.MouseMove(anchor);w.MouseWheel(anchor,new Vector(0,1));Pump();
        Check(Read<double>(view,"ZoomFactor")>initial&&Distance(anchor,Project(w,pad))<1.1,device.Entry.ReferenceName+": unmodified wheel zoom stays anchored to the pad under the pointer");
        w.MouseWheel(anchor,new Vector(0,-1));Pump();
        Check(Math.Abs(Read<double>(view,"ZoomFactor")-initial)<0.00001&&Distance(anchor,Project(w,pad))<1.1,device.Entry.ReferenceName+": inverse wheel restores zoom and pad");
        var oldSelected=Selected(w);
        foreach(var button in new[]{MouseButton.Left,MouseButton.Right})
        {
            var oldPan=Read<Vector>(view,"PanOffset");
            var a=Project(w,pad);var delta=button==MouseButton.Left?new Vector(29,17):new Vector(-23,-13);
            var mods=button==MouseButton.Left?RawInputModifiers.LeftMouseButton:RawInputModifiers.RightMouseButton;
            w.MouseMove(a);w.MouseDown(a,button);w.MouseMove(a+new Vector(2,1),mods);
            Check((Read<Vector>(view,"PanOffset")-oldPan).Length<0.1,button+": movement below the click threshold does not move the diagram");
            w.MouseMove(a+delta,mods);w.MouseUp(a+delta,button);Pump();
            Check((Read<Vector>(view,"PanOffset")-oldPan-delta).Length<1.1&&Selected(w)==oldSelected,button+": dragging from a pad pans without selecting it");
        }
        var cameraBefore=Read<Vector>(view,"PanOffset");
        Click(w,pad);Wait(()=>Selected(w)==padName,"short left-click selects "+padName);
        var rebuilt=PackageView(Find(w,"stm32-pin-viewport")!);
        Check((Read<Vector>(rebuilt,"PanOffset")-cameraBefore).Length<1.1,device.Entry.ReferenceName+": short click selects the pad without resetting the view");
        if(phase is "all" or "pins") CheckPinEditor(w,device,padName,projectPath);
    }

    private static void CheckPinEditor(Window w, Stm32OfficialDevice device,string pin,string projectPath)
    {
        // The pin editor assertions run against the production controls, after a real pad click.
        if(!device.Pins.Any(p=>p.Name==pin&&p.Signals.Any(s=>s.Name=="GPIO"&&s.IoModes.Contains("Output",StringComparison.OrdinalIgnoreCase))))return;
        var function=Find(w,"Stm32PinFunction") as ComboBox;
        if(function is null)throw new InvalidOperationException("pin function ComboBox is not present after selecting "+pin);
        var option=function.Items.OfType<Stm32PinChoice>().FirstOrDefault(o=>o.Value=="GPIO_Output");
        Check(option is not null,device.Entry.ReferenceName+": the actual GPIO output mode is selectable rather than just GPIO");
        function.SelectedItem=option;
        Pump();
        var apply=Find(w,"Stm32PinApply")??throw new InvalidOperationException("missing in-page apply button");
        var label=Find(w,"Stm32PinLabel") as TextBox??throw new InvalidOperationException("missing in-page label field");
        Click(w,label);w.KeyPressQwerty(PhysicalKey.A,RawInputModifiers.Control);w.KeyReleaseQwerty(PhysicalKey.A,RawInputModifiers.Control);
        w.KeyTextInput("UI_TEST_LED");Pump();
        var up=Find(w,"Stm32PinPullUp");if(up is CheckBox ck && ck.IsEnabled&&ck.IsChecked!=true)Click(w,ck);
        Click(w,apply); ClickButton(w,"保存");
        var config=Stm32OfficialProjectStore.Load(projectPath);
        Check(config.Actions.Any(a=>a.Kind==Stm32OfficialActionKind.Pin&&a.Target==pin&&a.Name=="GPIO_Output")&&
              config.Actions.Any(a=>a.Kind==Stm32OfficialActionKind.GpioParameter&&a.Target==pin&&a.Name=="GPIO_Label"&&a.Value=="UI_TEST_LED"),
              device.Entry.ReferenceName+": pin output and label persisted via the inspector Apply and Save buttons");
        Pump();
    }

    private static void TypeIn(Window w,TextBox box,string text)
    {
        Click(w,box);
        w.KeyPressQwerty(PhysicalKey.A,RawInputModifiers.Control);w.KeyReleaseQwerty(PhysicalKey.A,RawInputModifiers.Control);
        string? original=box.Text;
        w.KeyTextInput("13");
        w.KeyPressQwerty(PhysicalKey.Escape,RawInputModifiers.None);w.KeyReleaseQwerty(PhysicalKey.Escape,RawInputModifiers.None);Pump();
        Check(box.IsFocused && box.Text==original,"Escape restores the old clock value without leaving the editor");
        // Do not click again: a new edit in the same focus session must work.
        w.KeyTextInput(text);w.KeyPressQwerty(PhysicalKey.Enter,RawInputModifiers.None);w.KeyReleaseQwerty(PhysicalKey.Enter,RawInputModifiers.None);Pump();
    }
    private static partial void CheckClock(Window w,Stm32OfficialClockGraph graph,string projectPath)
    {
        Check(Find(w,"stm32-clock-scroll") is ScrollViewer,graph.Name+": official clock canvas is attached");
        var ids=Fields(w).Select(AutomationProperties.GetAutomationId).Where(x=>x is not null).ToHashSet(StringComparer.Ordinal);
        var missing=graph.Nodes.Where(n=>!ids.Contains("stm32-clock-"+n.Id)).Select(n=>n.Id).ToArray();
        Check(missing.Length==0,graph.Name+": all "+graph.Nodes.Count+" model-filtered official node controls are present on the chart (missing: "+string.Join(',',missing)+")");
        var art=Find(w,"stm32-clock-artwork") as Image;
        var raster=art?.Source as Avalonia.Media.Imaging.Bitmap;
        Check(art!=null && raster!=null && Math.Abs(art.Width/raster.PixelSize.Width-.75)<.00001 && Math.Abs(art.Height/raster.PixelSize.Height-.75)<.00001,
            graph.Name+": official raster and its live fields share CubeMX's 75% base coordinate system");
        foreach(var layer in graph.Backgrounds??[])
        {
            var image=Find(w,"stm32-clock-layer-"+layer.Name) as Image;
            if(image is null || Math.Abs(Canvas.GetLeft(image)-layer.X*.75)>.02 || Math.Abs(Canvas.GetTop(image)-layer.Y*.75)>.02)
                throw new InvalidOperationException(graph.Name+": missing or displaced official overlay "+layer.Name);
        }
        // At 1x, compare the centres of real desktop controls to the independently measured
        // left edges of the RTC / system / PLL mux polygons on these two original ST rasters.
        var anchors=Path.GetFileName(projectPath).StartsWith("STM32F407",StringComparison.Ordinal)
            ? new[]{("RTCClkSource",339d),("SysClkSource",479d),("PLLSource",201d)}
            : Path.GetFileName(projectPath).StartsWith("STM32H743",StringComparison.Ordinal)
            ? new[]{("RTCClkSource",351d),("SysClkSource",501d),("PLLSource",212d)}
            : [];
        foreach(var (id,left) in anchors)
        {
            var mux=Find(w,"stm32-clock-"+id)??throw new InvalidOperationException("missing physical anchor "+id);
            var gap=Canvas.GetLeft(mux)+mux.Width/2-left;
            Check(gap>=4&&gap<=13,graph.Name+"/"+id+": live selector centre lies inside the original mux at 1x (edge gap "+gap+" DIP)");
        }

        var node=graph.Nodes.FirstOrDefault(n=>n.Parameter.Split(',').Any(s=>s.Trim()=="HSE_VALUE"))??throw new InvalidOperationException("no HSE source in representative model");
        var box=Find(w,"stm32-clock-"+node.Id) as TextBox;
        if (Path.GetFileName(projectPath).StartsWith("STM32F103",StringComparison.Ordinal) && box is {IsReadOnly:true})
        {
            Check(true,graph.Name+": F103 external HSE is read-only until its official oscillator mode is enabled");
            Click(w,box);
            var menu=box.ContextMenu??throw new InvalidOperationException("F103 disabled HSE has no in-place enable-source menu");
            Wait(()=>menu.IsOpen,"F103 opens supported RCC modes at the clicked clock box");
            var entry=menu.Items.OfType<MenuItem>().FirstOrDefault(m=>AutomationProperties.GetAutomationId(m)=="stm32-clock-"+node.Id+"-enable-HSE-External-Oscillator")
                ??throw new InvalidOperationException("the F103 clock field did not offer the genuine external crystal mode");
            var root=TopLevel.GetTopLevel(entry)??throw new InvalidOperationException("source mode menu not attached");
            var point=entry.TranslatePoint(new Point(entry.Bounds.Width/2,entry.Bounds.Height/2),root)??throw new InvalidOperationException("source mode choice not laid out");
            root.MouseMove(point);root.MouseDown(point,MouseButton.Left);root.MouseUp(point,MouseButton.Left);Pump();
            Wait(()=>Button(w,"时钟配置") is {IsEffectivelyEnabled:true} && Find(w,"stm32-clock-"+node.Id) is TextBox {IsReadOnly:false},
                "F103 explicitly enables external crystal from the frequency box and refreshes official RCC",TimeSpan.FromSeconds(120));
            box=Find(w,"stm32-clock-"+node.Id) as TextBox;
        }

        Check(box is {IsReadOnly:false,IsEnabled:true},graph.Name+": HSE frequency is an editable box on the diagram itself");
        string mhz=box!.Text=="12"?"16":"12";
        TypeIn(w,box,mhz);
        Wait(()=>Button(w,"时钟配置") is {IsEffectivelyEnabled:true} &&
            Find(w,"stm32-clock-"+node.Id) is TextBox refreshed&&refreshed.Text==mhz,
            "enter automatically validates and binds "+mhz+" MHz",TimeSpan.FromSeconds(120));
        ClickButton(w,"保存");
        var saved=Stm32OfficialProjectStore.Load(projectPath);
        var actual=Stm32ClockReadback.Raw(Stm32ClockReadback.Fields(saved.VerifiedIoc),"HSE_VALUE");
        Check(saved.VerifiedFingerprint==Stm32OfficialProjectStore.Fingerprint(saved)&&actual==mhz+"000000",
            graph.Name+": after Escape, typing "+mhz+" MHz without refocusing and pressing Enter already persisted a new verified IOC (without another Validate click)");
    }
}
