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
    // Open an isolated .stmx through normal initialization; edits must commit to its actual IOC.
    private static void CheckPeripheralSheet(Stm32OfficialDatabase db,string output)
    {
        var entry=db.Entries.First(x=>x.ReferenceName=="STM32H723VGTx");var device=db.LoadDevice(entry);
        var project=Stm32OfficialProjectStore.Create(entry);
        project.InitialIoc="Mcu.UserName=STM32H723VGTx\nMcu.Name=STM32H723VGTx\nMcu.Family=STM32H7\nMcu.Package=LQFP100\nMcu.IPNb=2\nMcu.IP0=FDCAN1\nMcu.IP1=NVIC\nFDCAN1.IPParameters=FrameFormat,Mode,NominalPrescaler\nNVIC.PriorityGroup=NVIC_PRIORITYGROUP_4\nNVIC.HardFault_IRQn=true:0:0:false:false:true:false:false:false\nMcu.Pin0=PA11\nMcu.Pin1=PA12\nMcu.PinsNb=2\n"+
            "PA11.Signal=FDCAN1_RX\nPA11.Mode=FDCAN_Activate\nPA12.Signal=FDCAN1_TX\nPA12.Mode=FDCAN_Activate\n"+
            "FDCAN1.FrameFormat=FDCAN_FRAME_CLASSIC\nFDCAN1.Mode=FDCAN_MODE_NORMAL\nFDCAN1.NominalPrescaler=16\n";
        // Preview protects imported legacy files with Save As. This fixture is saved as an
        // independently confirmed native project to exercise ordinary Save (not the legacy overwrite path).
        var native=new Stm32NativeEngine(db).Confirm(project);
        if(!native.Succeeded)throw new InvalidOperationException(string.Join(";",native.Errors));
        project=native.Project!;
        var path=Path.Combine(output,"H723-parameter-sheet.stmx");Stm32OfficialProjectStore.Save(project,path);
        var type=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        if(type.GetField("engine",flags)?.FieldType.Name!="Stm32NativeEngine")throw new InvalidOperationException("Requires production native parameter transactions.");
        var w=(Window)Activator.CreateInstance(type,db,path)!;currentWindow=w;w.Width=1500;w.Height=900;
        var current=()=> (Stm32OfficialProject)type.GetField("project",flags)!.GetValue(w)!;
        IReadOnlyDictionary<string,string> Ioc()=>Stm32IocDocument.Parse(current().VerifiedIoc);
        bool Confirmed()=>current().Actions.Count==0&&current().GetType().GetProperty("ValidationSource")?.GetValue(current())?.ToString()=="Native"&&current().VerifiedFingerprint==Stm32OfficialProjectStore.Fingerprint(current());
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
            Wait(()=>Find(w,"Stm32ResourceSearch")?.IsEffectivelyEnabled==true&&Confirmed(),"file opened through native initialisation");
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
            Check(Confirmed()&&Ioc().GetValueOrDefault("FDCAN1.FrameFormat")=="FDCAN_FRAME_FD_BRS"&&Ioc()["FDCAN1.IPParameters"].Split(',').Count(n=>n=="FrameFormat")==1,
                "dropdown immediately commits actual IOC FrameFormat exactly once, with no pending actions");
            var filter=(TextBox)Get("Stm32PeripheralParamSearch");filter.Text="NominalPrescaler";Pump();
            Check(Find(w,"Stm32Field-FDCAN1-FrameFormat")==null&&Find(w,"Stm32Field-FDCAN1-NominalPrescaler")!=null,"search matches native field ID");
            void Type(string value)
            {
                var box=(TextBox)Get("Stm32Field-FDCAN1-NominalPrescaler");box.Focus();box.Text=value;Pump();
                w.KeyPressQwerty(PhysicalKey.Enter,RawInputModifiers.None);w.KeyReleaseQwerty(PhysicalKey.Enter,RawInputModifiers.None);Pump();
            }
            var prev=current().VerifiedIoc;var fingerprint=current().VerifiedFingerprint;
            Type("513");Check(Confirmed()&&current().VerifiedIoc==prev&&current().VerifiedFingerprint==fingerprint,"out-of-range integer leaves entire native record unchanged");
            Type("12.5");Check(Confirmed()&&current().VerifiedIoc==prev&&current().VerifiedFingerprint==fingerprint,"fraction rejected without rounding or changing the record");
            Type("24");Check(Confirmed()&&Ioc().GetValueOrDefault("FDCAN1.NominalPrescaler")=="24"&&Ioc().GetValueOrDefault("FDCAN1.FrameFormat")=="FDCAN_FRAME_FD_BRS","Enter commits valid integer and retains independently set frame format");
            Check(((TextBox)Get("Stm32PeripheralParamSearch")).Text=="NominalPrescaler","parameter filter preserved after commit and rebuild");
            ClickButton(w,"撤销");Pump();
            Check(Confirmed()&&Ioc().GetValueOrDefault("FDCAN1.NominalPrescaler")=="16"&&Ioc().GetValueOrDefault("FDCAN1.FrameFormat")=="FDCAN_FRAME_FD_BRS"&&((TextBox)Get("Stm32Field-FDCAN1-NominalPrescaler")).Text=="16","undo restores native IOC and inline value while preserving earlier change");
            Tab("GPIO");Check(Fields(w).OfType<Button>().Any(x=>x.Content?.ToString()?.Contains("FDCAN1_RX")==true),"peripheral GPIO entries use the IOC assigned pins");
            Tab("NVIC");Check(Get("Stm32Irq-FDCAN1_IT0_IRQn") is CheckBox&&Find(w,"Stm32Irq-FDCAN2_IT0_IRQn")==null,
                "interrupt choices come from this instance's native NVIC descriptor");
            Select("USART1");Tab("DMA");
            var rq=(ComboBox)Get("Stm32DmaRequest-USART1");var names=rq.Items.Cast<string>().ToList();
            Check(names.Contains("USART1_RX")&&names.Contains("USART1_TX")&&names.All(x=>x.StartsWith("USART1_",StringComparison.Ordinal)),
                "DMA descriptor supplies USART1 requests without crossing into USART10");
            Select("FDCAN1");Check(((TabControl)Get("Stm32ConfigurationTabs")).SelectedItem is TabItem { Header:"NVIC" },
                "switching resources remembers each peripheral's last subsection");
            ClickButton(w,"保存");Pump();
            var saved=Stm32OfficialProjectStore.Load(path);var persisted=Stm32IocDocument.Parse(saved.VerifiedIoc);
            Check(saved.Actions.Count==0&&saved.VerifiedFingerprint==Stm32OfficialProjectStore.Fingerprint(saved)&&persisted.GetValueOrDefault("FDCAN1.FrameFormat")=="FDCAN_FRAME_FD_BRS"&&persisted.GetValueOrDefault("FDCAN1.NominalPrescaler")=="16","normal Save and reopen retain confirmed settings after native undo");
        }
        finally{type.GetField("dirty",flags)?.SetValue(w,false);w.Close();Pump();}
    }
}