using System.Diagnostics;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    // Fresh process and DB instance. No preloaded device / seeded snapshot / fake callback.
    // Drive the regular new-chip picker. Require the actual shell backend to be the native one
    // BEFORE construction, so this test can never run an old Java-backed window.
    private static void CheckNativeH723UserPath(Stm32OfficialDatabase db,string output)
    {
        const BindingFlags f=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        if(type.GetField("engine",f)?.FieldType.Name!="Stm32NativeEngine")throw new InvalidOperationException("Refusing to open a non-native window.");
        var w=(Window)Activator.CreateInstance(type,db,null)!;currentWindow=w;w.Width=1600;w.Height=920;w.Show();
        Stm32OfficialProject? Project()=>type.GetField("project",f)!.GetValue(w) as Stm32OfficialProject;
        bool NativeReady()=>type.GetProperty("IsVerified",f)?.GetValue(w) is true&&Project() is {} p
            &&p.GetType().GetProperty("ValidationSource")?.GetValue(p)?.ToString()=="Native"&&Find(w,"Stm32ResourceSearch")?.IsEffectivelyEnabled==true;
        string Color(string name)=>(Find(w,"stm32-pin-"+name) as Button)?.Background is ISolidColorBrush b?b.Color.ToString():"";
        string txt(string id)=>(Find(w,"stm32-clock-"+id)as TextBox)?.Text??"";
        try{
            Wait(()=>Button(w,"使用该型号")!=null,"new chip selector");
            var input=Fields(w).OfType<TextBox>().Single(t=>t.Watermark?.Contains("搜索型号")==true);
            input.Text="STM32H723VGTx";Pump();
            var list=Fields(w).OfType<ListBox>().Single(l=>l.Items.OfType<Stm32DeviceEntry>().Any());
            var selected=list.Items.OfType<Stm32DeviceEntry>().Single(x=>x.ReferenceName=="STM32H723VGTx");
            var sw=Stopwatch.StartNew();list.SelectedItem=selected;ClickButton(w,"使用该型号");
            Wait(NativeReady,"H723 picker to initialized native workspace",TimeSpan.FromSeconds(30));var first=sw.Elapsed.TotalMilliseconds;
            var init=Project()!;Check(init.VerifiedIoc.Length>0,"fresh picker path produced a native readback");
            var search=(TextBox)Find(w,"Stm32ResourceSearch")!;search.Text="FDCAN1";Pump();Click(w,Find(w,"Stm32Resource-FDCAN1")!);
            var cb=(ComboBox)Find(w,"Stm32PeripheralMode")!;
            var unassigned=Fields(w).OfType<Button>().Select(b=>(id:AutomationProperties.GetAutomationId(b),b.Background)).Where(k=>k.id?.StartsWith("stm32-pin-")==true).GroupBy(k=>k.id!["stm32-pin-".Length..]).ToDictionary(g=>g.Key,g=>g.First().Background is ISolidColorBrush brush?brush.Color.ToString():"");
            var retainedViewport=Find(w,"stm32-pin-viewport");
            sw.Restart();cb.SelectedItem=cb.Items.OfType<string>().Single(s=>s=="FDCAN_Activate");Pump();
            Dictionary<string,string>? assigned=null;
            Wait(()=>{
                if(!NativeReady())return false;
                var map=Stm32IocDocument.ActivePins(Project()!.VerifiedIoc).Where(k=>k.Value is "FDCAN1_RX" or "FDCAN1_TX").ToDictionary();
                if(map.Count!=2||map.Values.Distinct().Count()!=2||map.Keys.Any(k=>Color(k)==""||!unassigned.TryGetValue(k,out var prev)||Color(k)==prev))return false;
                assigned=map;return true;
            },"actual FDCAN RX/TX IOC + both rendered pads highlighted",TimeSpan.FromSeconds(30));var assignedMs=sw.Elapsed.TotalMilliseconds;
            Check(assigned!=null,"mode selection committed both IOC signals and visible pin colors");
            Check(ReferenceEquals(retainedViewport,Find(w,"stm32-pin-viewport")),"mode change keeps physical viewport/camera attached and redraws real pad colors");
            Shot(w,Path.Combine(output,"H723-native-user-FDCAN.png"));
            ClickButton(w,"时钟配置");
            Wait(()=>txt("D1CPREOutput")=="64"&&txt("AHBOutput")=="64","actual freshly created clock defaults");
            var box=(TextBox)Find(w,"stm32-clock-D1CPREOutput")!;Check(!box.IsReadOnly,"real D1CPREOutput editor available");
            Click(w,box);w.KeyPressQwerty(PhysicalKey.A,RawInputModifiers.Control);w.KeyReleaseQwerty(PhysicalKey.A,RawInputModifiers.Control);w.KeyTextInput("400");
            sw.Restart();w.KeyPressQwerty(PhysicalKey.Enter,RawInputModifiers.None);w.KeyReleaseQwerty(PhysicalKey.Enter,RawInputModifiers.None);Pump();
            Wait(()=>txt("D1CPREOutput")=="400"&&txt("CpuClockOutput")=="400"&&txt("AHBOutput")=="200"&&txt("APB1Output")=="100","native clocks solve and render",TimeSpan.FromSeconds(30));
            var clk=sw.Elapsed.TotalMilliseconds;Check(Stm32ClockReadback.Raw(Stm32ClockReadback.Fields(Project()!.VerifiedIoc),"SYSCLKSource")=="RCC_SYSCLKSOURCE_PLLCLK","target propagated to actual project mux register");
            var fdHz=Stm32ClockReadback.Raw(Stm32ClockReadback.Fields(Project()!.VerifiedIoc),"FDCANFreq_Value");
            Check(decimal.TryParse(fdHz,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var kernel)&&kernel is >0 and <=137500000,"FDCAN kernel remains within the H723 clock limits: "+fdHz);
            Shot(w,Path.Combine(output,"H723-native-user-clock.png"));
            var path=Path.Combine(output,"H723-native-smoke.stmx");
            type.GetField("projectFile",f)!.SetValue(w,path);ClickButton(w,"保存");
            Wait(()=>File.Exists(path),"save user native edits");
            var back=Stm32OfficialProjectStore.Load(path);var pins=Stm32IocDocument.ActivePins(back.VerifiedIoc);
            Check(assigned!.All(k=>pins.GetValueOrDefault(k.Key)==k.Value)&&back.VerifiedFingerprint==Stm32OfficialProjectStore.Fingerprint(back),"fresh saved/reopened readback kept FDCAN and clock state");
            var sourceBytes=File.ReadAllBytes(path);
            ClickButton(w,"另存为…");Wait(()=>w.OwnedWindows.Any(x=>Find(x,"Stm32SaveIoc")!=null),"H723 save-format dialog");
            var fmt=w.OwnedWindows.OfType<Window>().Single();var iocChoice=(RadioButton)Find(fmt,"Stm32SaveIoc")!;
            Check(iocChoice.IsEnabled,"verified H723 supports real IOC save");Click(fmt,iocChoice);Pump();
            Check(((TextBlock)Find(fmt,"Stm32SaveNote")!).Text!.Contains("专有"),"choosing IOC explains app-only preferences are not stored");
            string iocPath=Path.Combine(output,"H723-verified-copy.ioc");((TextBox)Find(fmt,"Stm32SavePath")!).Text=iocPath;
            Pump();Click(fmt,Find(fmt,"Stm32SaveSubmit")!);Wait(()=>File.Exists(iocPath),"real H723 IOC written");
            var savedIoc=File.ReadAllText(iocPath);var actual=Stm32IocDocument.ActivePins(savedIoc);
            Check(File.ReadAllBytes(path).SequenceEqual(sourceBytes)&&!savedIoc.TrimStart().StartsWith('{')&&assigned!.All(k=>actual.GetValueOrDefault(k.Key)==k.Value),"Save As IOC writes real hardware keys and leaves source .stmx untouched");
            var main=new ESP32CubeMX.Desktop.MainWindow();main.Show();Pump();var reopened=main.OpenStm32Async(iocPath);
            Wait(()=>main.OwnedWindows.OfType<Window>().Any(x=>x.GetType()==type&&type.GetProperty("IsVerified",f)?.GetValue(x) is true),"reopen exported H723 IOC through app",TimeSpan.FromSeconds(40));
            var opened=main.OwnedWindows.OfType<Window>().Single();var reopenedProject=(Stm32OfficialProject)type.GetField("project",f)!.GetValue(opened)!;
            var importedPins=Stm32IocDocument.ActivePins(reopenedProject.VerifiedIoc);
            Check(assigned!.All(k=>importedPins.GetValueOrDefault(k.Key)==k.Value)&&Stm32ClockReadback.Raw(Stm32ClockReadback.Fields(reopenedProject.VerifiedIoc),"FDCANFreq_Value")==fdHz,"app re-import kept FDCAN RX/TX and FDCAN clock");
            opened.Close();Pump();var discard=opened.OwnedWindows.OfType<Window>().FirstOrDefault(x=>Button(x,"不保存")!=null);
            if(discard!=null){ClickButton(discard,"不保存");Pump();}
            Wait(()=>reopened.IsCompleted,"IOC reopened editor closed");main.Close();Pump();
            Console.WriteLine($"H723_NATIVE_USER_PATH coldPickToReadyMs={first:F1} fdcanModeToBothPaintedMs={assignedMs:F1} clockEnterToDownstreamPaintedMs={clk:F1} pins={string.Join(",",assigned!.Select(k=>k.Key+":"+k.Value))} headless=true");
        }finally{type.GetField("dirty",f)?.SetValue(w,false);w.Close();Pump();}
    }
}
