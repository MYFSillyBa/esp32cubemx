using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static void CheckChinesePinAndParameters(Stm32OfficialDatabase db,string output)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var model=db.Entries.First(x=>x.ReferenceName=="STM32H723VGTx");
        var dev=db.LoadDevice(model);
        var initial=new Stm32NativeEngine(db).Confirm(Stm32OfficialProjectStore.Create(model));
        if(!initial.Succeeded)throw new InvalidDataException(string.Join(";",initial.Errors));
        var file=Path.Combine(output,"H723-chinese.stmx");Stm32OfficialProjectStore.Save(initial.Project!,file);
        var type=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        var w=(Window)Activator.CreateInstance(type,db,file)!;currentWindow=w;w.Width=1500;w.Height=900;
        Control Get(string id)=>Find(w,id)??throw new InvalidDataException("Missing "+id);
        IReadOnlyDictionary<string,string> Ioc()=>Stm32IocDocument.Parse(((Stm32OfficialProject)type.GetField("project",flags)!.GetValue(w)!).VerifiedIoc);
        bool Ready()=>type.GetProperty("IsVerified",flags)?.GetValue(w)is true&&Find(w,"Stm32ResourceSearch")?.IsEffectivelyEnabled==true;
        string VisibleText(Control ctrl)=>string.Join("|",ctrl.GetVisualDescendants().OfType<TextBlock>().Where(t=>t.IsEffectivelyVisible).Select(t=>t.Text));
        ComboBox PinParam(string prefix)=>Fields(w).OfType<ComboBox>().First(x=>x.IsEffectivelyVisible&&(AutomationProperties.GetAutomationId(x)??"").StartsWith("Stm32PinParam_"+prefix,StringComparison.Ordinal));
        void Select(ComboBox combo,string token){combo.SelectedItem=combo.Items.OfType<Stm32OfficialChoice>().Single(c=>c.Value==token);Pump();}
        void Resource(string instance){((TextBox)Get("Stm32ResourceSearch")).Text=instance;Pump();Click(w,Get("Stm32Resource-"+instance));}
        void Mode(string selected){((ComboBox)Get("Stm32PeripheralMode")).SelectedItem=selected;Pump();Wait(Ready,"mode confirmed");}
         try
        {
            w.Show();Wait(Ready,"ready H723");
            var pin=dev.Pins.First(x=>x.Name=="PE2");
            Click(w,Get("stm32-pin-"+pin.Name));var fn=(ComboBox)Get("Stm32PinFunction");
            fn.SelectedItem=fn.Items.OfType<Stm32PinChoice>().Single(c=>c.Value=="GPIO_Output");Pump();
            Check(VisibleText(fn).Contains("GPIO 输出")&&((Stm32PinChoice)fn.SelectedItem!).Value=="GPIO_Output","actual pin signal caption Chinese, selection official token");
            var mode=PinParam("GPIO_Mode");var speed=PinParam("GPIO_Speed");
            Select(mode,"GPIO_MODE_OUTPUT_OD");Select(speed,"GPIO_SPEED_FREQ_VERY_HIGH");
            Check(VisibleText(mode).Contains("开漏输出")&&VisibleText(speed).Contains("超高速"),"pin electrical enum captions Chinese");
            Click(w,Get("Stm32PinPullUp"));Click(w,Get("Stm32PinInitialHigh"));
            Shot(w,Path.Combine(output,"H723-GPIO-Chinese.png"));Click(w,Get("Stm32PinApply"));Wait(Ready,"GPIO confirmed");
            var ioc=Ioc();
            Check(ioc[pin.Name+".Signal"]=="GPIO_Output"&&ioc.Any(k=>k.Key.StartsWith(pin.Name+".GPIO_Mode")&&k.Value=="GPIO_MODE_OUTPUT_OD")&&
                ioc.Any(k=>k.Key.StartsWith(pin.Name+".GPIO_Speed")&&k.Value=="GPIO_SPEED_FREQ_VERY_HIGH")&&ioc.Any(k=>k.Key.StartsWith(pin.Name+".GPIO_Pu")&&k.Value=="GPIO_PULLUP")&&ioc[pin.Name+".PinState"]=="GPIO_PIN_SET",
                "native IOC retains exact HAL/IOC GPIO tokens after applying Chinese controls");
            Resource("FDCAN1");Mode("FDCAN_Activate");var frame=(ComboBox)Get("Stm32Field-FDCAN1-FrameFormat");
            Check(VisibleText(frame).Contains("经典 CAN")&&VisibleText(w).Contains("位时序参数"),"FDCAN actual Chinese enum and group");
            Select(frame,"FDCAN_FRAME_FD_BRS");Wait(Ready,"FDCAN frame committed");
            Check(Ioc()["FDCAN1.FrameFormat"]=="FDCAN_FRAME_FD_BRS"&&VisibleText(Get("Stm32Field-FDCAN1-FrameFormat")).Contains("切换位速率"),"FDCAN selected by exact token, Chinese readback");
            var search=(TextBox)Get("Stm32PeripheralParamSearch");search.Text="仲裁段预分频";Pump();
            Check(Find(w,"Stm32Field-FDCAN1-NominalPrescaler") is TextBox,"parameter search Chinese caption");
            search.Text="NominalPrescaler";Pump();Check(Find(w,"Stm32Field-FDCAN1-NominalPrescaler") is TextBox,"parameter search official ID");
            search.Text="";Pump();Shot(w,Path.Combine(output,"H723-FDCAN-Chinese.png"));
            Resource("USART1");Mode("Asynchronous");
            Check(VisibleText(w).Contains("异步串口")&&VisibleText(w).Contains("波特率"),"USART mode and fields translated without changing official mode");
            var parity=(ComboBox)Get("Stm32Field-USART1-Parity");
            var even=parity.Items.OfType<Stm32OfficialChoice>().Single(c=>c.Value.EndsWith("PARITY_EVEN",StringComparison.Ordinal));
            Select(parity,even.Value);Wait(Ready,"USART parity committed");Check(Ioc()["USART1.Parity"]==even.Value&&VisibleText(Get("Stm32Field-USART1-Parity")).Contains("偶校验"),"USART translated selection roundtrips actual parity enum");
            Shot(w,Path.Combine(output,"H723-USART-Chinese.png"));
            ClickButton(w,"保存");Pump();var saved=Stm32IocDocument.Parse(Stm32OfficialProjectStore.Load(file).VerifiedIoc);
            Check(saved["USART1.Parity"]==even.Value&&saved["FDCAN1.FrameFormat"]=="FDCAN_FRAME_FD_BRS"&&saved[pin.Name+".Signal"]=="GPIO_Output","Chinese configuration saves exact stable IOC identity");
        }
        finally{type.GetField("dirty",flags)?.SetValue(w,false);w.Close();Pump();}
    }
}