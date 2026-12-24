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
    // Static vendor XML for the real H723; an explicit, isolated IOC supplies the already enabled FDCAN1.
    // We mount the actual shell; no CubeMX executable, hardware, desktop or user project is opened.
    private static void CheckPeripheralSheet(Stm32OfficialDatabase db,string output)
    {
        var entry=db.Entries.First(x=>x.ReferenceName=="STM32H723VGTx");var device=db.LoadDevice(entry);
        var project=Stm32OfficialProjectStore.Create(entry);
        project.InitialIoc=project.VerifiedIoc="Mcu.Pin0=PA11\nMcu.Pin1=PA12\nMcu.PinsNb=2\n"+
            "PA11.Signal=FDCAN1_RX\nPA11.Mode=FDCAN_Activate\nPA12.Signal=FDCAN1_TX\nPA12.Mode=FDCAN_Activate\n"+
            "FDCAN1.FrameFormat=FDCAN_FRAME_CLASSIC\nFDCAN1.Mode=FDCAN_MODE_NORMAL\nFDCAN1.NominalPrescaler=16\n";
        project.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(project);
        var type=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var owner=(Window)Activator.CreateInstance(type,db,null)!;
        type.GetField("project",flags)!.SetValue(owner,project);type.GetField("device",flags)!.SetValue(owner,device);
        type.GetMethod("RefreshWorkspace",flags)!.Invoke(owner,null);
        var shell=owner.Content;owner.Content=null;var w=new Window{Content=shell,Width=1500,Height=900};
        var current=()=> (Stm32OfficialProject)type.GetField("project",flags)!.GetValue(owner)!;
        Control Get(string id)=>Find(w,id)??throw new InvalidOperationException("Missing "+id);
        void Select(string name){
            var search=(TextBox)Get("Stm32ResourceSearch");search.Text=name;Pump();
            Click(w,Get("Stm32Resource-"+name));Pump();
        }
        void Tab(string h){
            var tabs=(TabControl)Get("Stm32ConfigurationTabs");
            Click(w,tabs.Items.OfType<TabItem>().Single(x=>Equals(x.Header,h)));Pump();
        }
        var g4=db.LoadDevice(db.Entries.First(e=>e.ReferenceName=="STM32G474RETx"));
        var g4Can=g4.Peripherals.First(i=>i.Instance=="FDCAN1");
        var g4Fields=Stm32PeripheralParameters.Project(g4,db.LoadProfile(g4Can),["FDCAN_Activate"],new Dictionary<string,string>(),[]);
        Check(g4Fields.Any(x=>x.Parameter.Name=="StdFiltersNbr"&&x.Parameter.Maximum=="28"&&x.Editable),"G474 selects its own 28-entry std filter definition (H7 limit is 128)");
        Check(g4Fields.Any(x=>x.Parameter.Name=="ClockDivider"&&x.Editable)&&!g4Fields.Any(x=>x.Parameter.Name=="RxFifo0ElmtSize"),"G4 divider exposed and H7-only RAM sizing omitted");
        var f4=db.LoadDevice(db.Entries.First(e=>e.ReferenceName=="STM32F407VGTx"));
        var usart=f4.Peripherals.First(i=>i.Instance=="USART1");
        var f4Fields=Stm32PeripheralParameters.Project(f4,db.LoadProfile(usart),["Asynchronous"],new Dictionary<string,string>(),[]);
        Check(f4Fields.Any(x=>x.Parameter.Name.Contains("BaudRate")&&x.Editable),"F407 asynchronous baud rate selected from its own mode profile");
        var unsupported=Stm32PeripheralParameters.Project(f4,db.LoadProfile(usart),["UnknownMode"],new Dictionary<string,string>(),[]);
        Check(unsupported.All(x=>!x.Editable),"unrecognized mode does not guess editable parameters");
        w.Show();Pump();
        try
        {
            Select("FDCAN1");
            Check(Get("Stm32PeripheralMode") is ComboBox&&Find(w,"Stm32ResourceMode-FDCAN1")==null,"single central Mode selector, no duplicate picker in resource pane");
            Check(Fields(w).OfType<TextBlock>().Any(x=>x.Text=="Basic Parameters")&&Fields(w).OfType<TextBlock>().Any(x=>x.Text=="Bit Timings Parameters"),
                "H723 FDCAN official groups visible together");
            var frame=(ComboBox)Get("Stm32Field-FDCAN1-FrameFormat");
            Check(frame.SelectedItem is Stm32OfficialChoice {Value:"FDCAN_FRAME_CLASSIC"},"IOC value uses localized choice, not a guessed default");
            Check(Find(w,"Stm32Field-FDCAN1-ClockDivider")==null&&Find(w,"Stm32Field-FDCAN1-StdFiltersNbr") is TextBox,
                "G4-only divider omitted and H7 filter variant retained");
            Check(Find(w,"Stm32Field-FDCAN1-CalculateBaudRateNominal") is not TextBox,"derived nominal bit rate is not editable as a free numeric/string field");
            Shot(w,Path.Combine(output,"H723-FDCAN-1500.png"));
            w.Width=1100;w.Height=725;Pump();
            var t=(TabControl)Get("Stm32ConfigurationTabs");
            var items=t.Items.OfType<TabItem>().ToArray();
            var coordinates=items.Select(x=>x.TranslatePoint(new Point(0,0),w)).ToArray();
            Check(coordinates.All(x=>x.HasValue)&&coordinates.Max(x=>x!.Value.Y)-coordinates.Min(x=>x!.Value.Y)<=2,"four compact subsections share one row at 1100px");
            Check(items.All(x=>x.Bounds.Width>=24&&x.Bounds.Height>=24)&&frame.Bounds.Width>75,"tabs and inline values have real usable hit targets");
            Shot(w,Path.Combine(output,"H723-FDCAN-1100.png"));
            frame.SelectedItem=frame.Items.OfType<Stm32OfficialChoice>().First(c=>c.Value=="FDCAN_FRAME_FD_BRS");Pump();
            Check(current().Actions.Count(a=>a.Kind==Stm32OfficialActionKind.IpParameter&&a.Name=="FrameFormat"&&a.Value=="FDCAN_FRAME_FD_BRS")==1,
                "changing a dropdown commits one real parameter token without Apply");
            var filter=(TextBox)Get("Stm32PeripheralParamSearch");filter.Text="NominalPrescaler";Pump();
            Check(Find(w,"Stm32Field-FDCAN1-FrameFormat")==null&&Find(w,"Stm32Field-FDCAN1-NominalPrescaler")!=null,"search matches native field ID");
            void Type(string value)
            {
                var box=(TextBox)Get("Stm32Field-FDCAN1-NominalPrescaler");box.Focus();box.Text=value;Pump();
                w.KeyPressQwerty(PhysicalKey.Enter,RawInputModifiers.None);w.KeyReleaseQwerty(PhysicalKey.Enter,RawInputModifiers.None);Pump();
            }
            int prev=current().Actions.Count;Type("513");Check(current().Actions.Count==prev,"reject number outside model's official range");
            Type("12.5");Check(current().Actions.Count==prev,"reject non-integer for XML integer field");
            Type("24");Check(current().Actions.Count==prev+1&&current().Actions.Last().Name=="NominalPrescaler"&&current().Actions.Last().Value=="24","Enter submits valid integer on the actual row");
            Check(((TextBox)Get("Stm32PeripheralParamSearch")).Text=="NominalPrescaler","parameter filter preserved after commit and rebuild");
            ClickButton(w,"撤销");Pump();
            Check(current().Actions.Count==prev&&((TextBox)Get("Stm32Field-FDCAN1-NominalPrescaler")).Text=="16","undo restores prior recorded value");
            Tab("GPIO");Check(Fields(w).OfType<Button>().Any(x=>x.Content?.ToString()?.Contains("FDCAN1_RX")==true),"peripheral GPIO entries use the IOC assigned pins");
            Tab("NVIC");Check(Get("Stm32Irq-FDCAN1_IT0_IRQn") is CheckBox&&Find(w,"Stm32Irq-FDCAN2_IT0_IRQn")==null,
                "interrupt choices come from this instance's native NVIC descriptor");
            Select("USART1");Tab("DMA");
            var rq=(ComboBox)Get("Stm32DmaRequest-USART1");var names=rq.Items.Cast<string>().ToList();
            Check(names.Contains("USART1_RX")&&names.Contains("USART1_TX")&&names.All(x=>x.StartsWith("USART1_",StringComparison.Ordinal)),
                "DMA descriptor supplies USART1 requests without crossing into USART10");
            Select("FDCAN1");Check(((TabControl)Get("Stm32ConfigurationTabs")).SelectedItem is TabItem { Header:"NVIC" },
                "switching resources remembers each peripheral's last subsection");
        }
        finally{w.Close();Pump();}
    }
}