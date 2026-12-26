using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using ESP32CubeMX.Core;
using ESP32CubeMX.Desktop;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static void CheckHal2UnifiedUi(string output)
    {
        var cat=Stm32Hal2Catalog.Discover()??throw new Exception("No bundled HAL2 DFP");
        T Need<T>(Window w,string id) where T:Control => Find(w,id) as T??throw new InvalidOperationException("Missing "+id+" on "+w.Title);
        var main=new MainWindow{Width=1480,Height=960};main.Show();currentWindow=main;Pump();
        Check(Button(main,"打开 STM32 工程（.stmx / .ioc）…")!=null,"welcome offers unified file-open entry");
        ClickButton(main,"新建 STM32 工程");
        Wait(()=>main.OwnedWindows.OfType<Window>().Any(w=>Find(w,"Stm32CatalogSearch")!=null),"unified chip chooser",TimeSpan.FromSeconds(60));
        var chooser=main.OwnedWindows.OfType<Window>().Single();currentWindow=chooser;
        var search=Need<TextBox>(chooser,"Stm32CatalogSearch");
        var list=Need<ListBox>(chooser,"Stm32CatalogResults");
        Check(Find(chooser,"Stm32CatalogSource")==null,"no separate HAL/source selector");
        Click(chooser,Need<Button>(chooser,"SupportPacksFromPicker"));
        Wait(()=>chooser.OwnedWindows.Any(x=>Find(x,"SupportPackTree")!=null),"package manager opened inside chip chooser");
        var manager=chooser.OwnedWindows.OfType<Window>().Single();
        Check(Find(manager,"SupportPackClose")!=null,"chip selector opens the integrated support-package tree");
        Click(manager,Need<Button>(manager,"SupportPackClose"));Wait(()=>Need<Button>(chooser,"SupportPacksFromPicker").IsEnabled,"chooser refresh completed");currentWindow=chooser;
        Check(list.Items.OfType<Stm32Hal2DeviceEntry>().Count()==383,"383 new devices present in same chip chooser");
        foreach(string sku in new[]{"STM32C531CBT6","STM32G553CBT6","STM32H7P4VGT6"})
        {
            var exact=cat.Entries.Single(e=>e.OrderCodes.Contains(sku));search.Text=sku;Pump();
            Check(list.Items.Count==1&&list.Items[0] is Stm32Hal2DeviceEntry found&&found.Id==exact.Id,sku+" exact order-code lookup");
            list.SelectedIndex=0;Pump();Click(chooser,Need<Button>(chooser,"Stm32CatalogOpen"));
            Wait(()=>chooser.OwnedWindows.Any(w=>Find(w,"Hal2PinList")!=null),sku+" view");var w=chooser.OwnedWindows.OfType<Window>().Single();currentWindow=w;
            var orders=Need<ComboBox>(w,"Hal2OrderCode");orders.SelectedItem=sku;Pump();Click(w,Need<Button>(w,"Hal2StartEdit"));
            var sel=Need<TextBox>(w,"Hal2PinSearch");var pins=Need<ListBox>(w,"Hal2PinList");
            sel.Text="PA9";Pump();pins.SelectedItem=pins.Items.OfType<Stm32Hal2Position>().First(p=>p.Bonds.Any(b=>b.DiePad=="PA9"));Pump();
            var options=Need<ComboBox>(w,"Hal2RouteOptions");
            options.SelectedItem=options.Items.OfType<Stm32Hal2Route>().Single(r=>r.Signal=="USART1_TX"&&r.Alternate==7);Pump();Click(w,Need<Button>(w,"Hal2ApplyRoute"));
            Check(Need<TextBlock>(w,"Hal2CurrentRoute").Text!.Contains("USART1_TX"),sku+" AF7 readback in actual window");
            Check(!Need<Button>(w,"Hal2Generate").IsEnabled,sku+" AF generation not offered");
            Click(w,Need<Button>(w,"Hal2Undo"));Check(Need<TextBlock>(w,"Hal2CurrentRoute").Text=="当前：未分配",sku+" undo route in UI");
            var tabs=Need<TabControl>(w,"Hal2DeviceTabs");tabs.SelectedIndex=2;Pump();
            var graphbtn=Fields(w).OfType<Button>().FirstOrDefault(b=>Avalonia.Automation.AutomationProperties.GetAutomationId(b)?.StartsWith("Hal2ClockNode-",StringComparison.Ordinal)==true);
            Check(graphbtn!=null,sku+" real clock topology visible");Click(w,graphbtn!);
            Check((Need<TextBlock>(w,"Hal2ClockDetail").Text??"").Contains("类型："),sku+" clock graph node inspector");
            tabs.SelectedIndex=3;Pump();Check(Need<ListBox>(w,"Hal2AuxReadback").Items.Count>0,sku+" DMA metadata visible");
            tabs.SelectedIndex=4;Pump();Check(Fields(w).OfType<TextBlock>().Any(x=>x.Text?.Contains(exact.PackVersion)==true),sku+" exact descriptor version");
            w.Close();Pump();if(w.IsVisible)Click(w,Need<Button>(w,"Hal2DiscardClose"));Pump();currentWindow=chooser;
        }
        chooser.Close();Pump();currentWindow=main;
        var entry=cat.Entries.Single(e=>e.OrderCodes.Contains("STM32C531CBT6"));
        var seed=Stm32Hal2PinConfiguration.Create(cat,entry,"STM32C531CBT6","NoTZ");
        string path=Path.Combine(output,"Roundtrip.stmx");seed.Save(path);
        var opening=main.OpenStm32Async(path);
        Wait(()=>main.OwnedWindows.Any(w=>Find(w,"Hal2PinList")!=null),"open HAL2 saved through main shell");
        var editor=main.OwnedWindows.OfType<Window>().Single();currentWindow=editor;
        Need<TextBox>(editor,"Hal2PinSearch").Text="PA0";Pump();var positions=Need<ListBox>(editor,"Hal2PinList");
        positions.SelectedItem=positions.Items.OfType<Stm32Hal2Position>().Single(p=>p.Bonds.Any(b=>b.DiePad=="PA0"));Pump();
        var routes=Need<ComboBox>(editor,"Hal2RouteOptions");
        routes.SelectedItem=routes.Items.OfType<Stm32Hal2Route>().Single(r=>r.Signal=="GPIO");Pump();Click(editor,Need<Button>(editor,"Hal2ApplyRoute"));
        Need<ComboBox>(editor,"Hal2GpioMode").SelectedIndex=1;Need<ComboBox>(editor,"Hal2GpioPull").SelectedIndex=0;Need<ComboBox>(editor,"Hal2GpioLevel").SelectedIndex=0;Pump();
        Click(editor,Need<Button>(editor,"Hal2ApplyGpio"));
        Check(Need<TextBlock>(editor,"Hal2GpioSummary").Text!.Contains("推挽输出"),"explicit electrical settings applied");
        Click(editor,Need<Button>(editor,"Hal2Save"));Check(!editor.Title!.EndsWith("*"),"save clicked with existing .stmx path");
        Click(editor,Need<Button>(editor,"Hal2SaveAs"));Wait(()=>editor.OwnedWindows.Any(x=>Find(x,"Stm32SavePath")!=null),"format choice opened from current project");
        var fm=editor.OwnedWindows.OfType<Window>().Single();
        Check(Need<RadioButton>(fm,"Stm32SaveStmx").IsChecked==true&&!Need<RadioButton>(fm,"Stm32SaveIoc").IsEnabled&&Need<TextBlock>(fm,"Stm32SaveNote").Text!.Contains(".ioc2"),"unsupported traditional IOC shown disabled with real IOC2 format reason");
        string fakeIoc=Path.Combine(output,"not-real.ioc");Need<TextBox>(fm,"Stm32SavePath").Text=fakeIoc;Pump();Click(fm,Need<Button>(fm,"Stm32SaveSubmit"));Pump();
        Check(!File.Exists(fakeIoc)&&fm.IsVisible&&Need<TextBlock>(fm,"Stm32SaveWarning").Text!.Contains("后缀"),"JSON cannot masquerade as IOC by typing its extension");
        var copy=Path.Combine(output,"RoundtripCopy.stmx");Need<TextBox>(fm,"Stm32SavePath").Text=copy;Pump();Click(fm,Need<Button>(fm,"Stm32SaveSubmit"));Wait(()=>File.Exists(copy),"save-as new current format");
        Check(Stm32Hal2PinConfiguration.Load(cat,copy).OrderCode=="STM32C531CBT6","save-as .stmx is a genuinely reopenable project");
        var stored=Stm32Hal2PinConfiguration.Load(cat,path);var single=stored.Routes.Single();
        Check(single.DiePad=="PA0"&&stored.GetGpio(single.Position)==new Stm32Hal2GpioSettings("OutputPushPull","None",false),"user's exact GPIO intent stored and reloadable");
        var gen=Need<Button>(editor,"Hal2Generate");Check(gen.IsEnabled,"validated current configuration exposes unified generate button");Click(editor,gen);
        var dir=Path.Combine(output,"GeneratedC5");Need<TextBox>(editor,"Hal2GeneratePath").Text=dir;Pump();Click(editor,Need<Button>(editor,"Hal2GenerateSubmit"));
        Wait(()=>Need<TextBlock>(editor,"Hal2EditorStatus").Text?.Contains("工程已生成")==true,"generate directly in HAL2 editor: "+dir,TimeSpan.FromSeconds(40));
        Check(File.Exists(Path.Combine(dir,"CMakeLists.txt"))&&File.Exists(Path.Combine(dir,"Core","Src","main.c")),"current project generated complete CMake source");
        Shot(editor,Path.Combine(output,"hal2-c5-config.png"));editor.Close();Pump();Wait(()=>opening.IsCompleted,"close saved editor");
        var reopened=main.OpenStm32Async(path);Wait(()=>main.OwnedWindows.Any(w=>Find(w,"Hal2PinList")!=null),"reopen saved project using main");var check=main.OwnedWindows.OfType<Window>().Single();
        Need<TextBox>(check,"Hal2PinSearch").Text="PA0";Pump();var pp=Need<ListBox>(check,"Hal2PinList");pp.SelectedItem=pp.Items.OfType<Stm32Hal2Position>().Single(p=>p.Bonds.Any(b=>b.DiePad=="PA0"));Pump();
        Check(Need<TextBlock>(check,"Hal2GpioSummary").Text?.Contains("初始低电平")==true,"real reopened GPIO readback");
        check.Close();Pump();Wait(()=>reopened.IsCompleted,"return from reopened project");
        string alias=Path.Combine(output,"Older.stm2mx");File.Copy(path,alias);
        var prior=main.OpenStm32Async(alias);
        Wait(()=>main.OwnedWindows.Any(w=>Find(w,"Hal2PinList")!=null),"old suffixed HAL2 file opens through normal app");
        var other=main.OwnedWindows.OfType<Window>().Single();Check(Need<ComboBox>(other,"Hal2OrderCode").SelectedItem?.ToString()=="STM32C531CBT6","legacy filename opens same device");other.Close();Pump();Wait(()=>prior.IsCompleted,"return from old filename");
        foreach(var input in new[]{"{\"Format\":\"SECubemx.HAL2.PinRouting/999\"}","{}","{\"Format\":"})
        {
            string invalid=Path.Combine(output,"invalid.stmx");File.WriteAllText(invalid,input);
            var result=main.OpenStm32Async(invalid);Wait(()=>result.IsCompleted,"unknown file rejected");
            Check(!main.OwnedWindows.Any()&&File.ReadAllText(invalid)==input,"unknown, future or corrupt file isn't opened as older format or altered");
        }
        main.Close();Pump();currentWindow=null;
    }
}