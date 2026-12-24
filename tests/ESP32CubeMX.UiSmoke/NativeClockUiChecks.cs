using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using ESP32CubeMX.Core;
namespace ESP32CubeMX.UiSmoke;
internal static partial class Program
{
    // Uses the production target/input handlers with the real static device metadata; no Java,
    // simulated click handlers or injected engine result. Window picker isn't opened.
    private static void CheckNativeClockUi(Stm32OfficialDatabase db,string output)
    {
        var e=db.Entries.First(x=>x.ReferenceName=="STM32H723VGTx");var d=db.LoadDevice(e);
        var p=Stm32OfficialProjectStore.Create(e);p.InitialIoc=p.VerifiedIoc=Stm32NativeClock.ApplyDefaults(db,d,"Mcu.UserName="+e.ReferenceName+"\nPA0.Signal=GPIO_Output\n");p.ValidationSource="Native";p.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(p);
        var t=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        var owner=(Window)Activator.CreateInstance(t,db,null)!;var shell=owner.Content;owner.Content=null;
        var w=new Window{Width=1600,Height=900,Content=shell};const BindingFlags f=BindingFlags.Instance|BindingFlags.NonPublic;
        void Field(string name,object value)=>t.GetField(name,f)!.SetValue(owner,value);
        Field("project",p);Field("device",d);Field("activePage","clock");t.GetMethod("RefreshWorkspace",f)!.Invoke(owner,null);
        w.Show();currentWindow=w;Pump();
        Stm32OfficialProject Current()=>(Stm32OfficialProject)t.GetField("project",f)!.GetValue(owner)!;
        TextBox Box(string id)=>(TextBox)Find(w,"stm32-clock-"+id)!;
        void Submit(string node,string v){var box=Box(node);Click(w,box);w.KeyPressQwerty(PhysicalKey.A,RawInputModifiers.Control);w.KeyReleaseQwerty(PhysicalKey.A,RawInputModifiers.Control);w.KeyTextInput(v);w.KeyPressQwerty(PhysicalKey.Enter,RawInputModifiers.None);w.KeyReleaseQwerty(PhysicalKey.Enter,RawInputModifiers.None);Pump();}
        try{
            Check(Box("QSPIoutput").Text=="64"&&Box("QSPIoutput").IsReadOnly,"historically confirmed OSPI default is correctly computed (read-only output)");
            Check(Box("D1CPREOutput").Text=="64"&&!Box("D1CPREOutput").IsReadOnly,"H723 actual middle 550MHz rectangle is editable and initially 64 MHz");
            var sw=Stopwatch.StartNew();Submit("D1CPREOutput","400");
            Wait(()=>Box("D1CPREOutput").Text=="400"&&Box("AHBOutput").Text=="200","E2E 400 MHz intermediate inverse solve incl layout");
            Console.WriteLine($"H723 actual headless Enter-to-render {sw.ElapsedMilliseconds} ms (includes pointer/scroll/keyboard harness).");
            Check(Box("CpuClockOutput").Text=="400"&&Box("APB1Output").Text=="100","actual CPU/HCLK/APB clocks rebound");
            var before=Stm32OfficialProjectStore.Fingerprint(Current());Submit("D1CPREOutput","551");
            Check(before==Stm32OfficialProjectStore.Fingerprint(Current())&&Box("D1CPREOutput").Text=="400","unreachable target rejected atomically");
            var i=Current().VerifiedIoc;Check(Stm32ClockReadback.Raw(Stm32ClockReadback.Fields(i),"SYSCLKSource")=="RCC_SYSCLKSOURCE_PLLCLK"&&i.Contains("PA0.Signal=GPIO_Output"),"actual mux configured and nonclock GPIO preserved");
            int n=int.Parse(Box("DIVN1").Text!);string next=(n-2).ToString();sw.Restart();Submit("DIVN1",next);
            Wait(()=>Box("DIVN1").Text==next&&Box("CpuClockOutput").Text!="400","forward edit rebinds CPU and downstream");
            Console.WriteLine($"H723 actual PLL change-to-render {sw.ElapsedMilliseconds}ms (includes harness).");
            var saved=Path.Combine(output,"native-clock-test.stmx");Stm32OfficialProjectStore.Save(Current(),saved);var reopen=Stm32OfficialProjectStore.Load(saved);
            Check(reopen.ValidationSource=="Native"&&reopen.VerifiedFingerprint==Stm32OfficialProjectStore.Fingerprint(reopen),"saved/reopened native snapshot retains provenance and consistency");
        }finally{w.Close();Pump();}
    }
}