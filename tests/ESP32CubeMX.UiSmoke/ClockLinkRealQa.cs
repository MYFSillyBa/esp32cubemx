using System.Globalization;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using ESP32CubeMX.Core;
namespace ESP32CubeMX.UiSmoke;
internal static partial class Program
{
 private static void CheckH7ClockLinkUi(Stm32OfficialDatabase db,string output,string? seed)
 {
   var model=db.Entries.First(e=>e.ReferenceName=="STM32H743VIHx");
   var device=db.LoadDevice(model);var proj=Stm32OfficialProjectStore.Create(model);proj.Name="ClockLinkH7";
   string projectPath=Path.Combine(output,"ClockLinkH7.stmx");
   if(!string.IsNullOrWhiteSpace(seed)){proj.InitialIoc=File.ReadAllText(seed);}
   else{
     // Reproduce official CLI reference configuration using legal, documented actions;
     // never embed or distribute vendor resources or a user project.
     foreach(var (target,name,val,raw) in new (string,string,string,string)[]{
       ("DIVM1","DIVM1","8","8"),("DIVN1","DIVN1","50","50"),("DIVP1","DIVP1","2","2"),
       ("DIVQ1","DIVQ1","4","4"),("DIVR1","DIVR1","8","8"),("SysClkSource","SYSCLKSource","3","RCC_SYSCLKSOURCE_PLLCLK"),
       ("HPRE","HPRE","2","RCC_HCLK_DIV2"),("D2PPRE1","D2PPRE1","2","RCC_APB1_DIV2"),("D2PPRE2","D2PPRE2","4","RCC_APB2_DIV4")})
       proj.Actions.Add(new(Stm32OfficialActionKind.Clock,target,name,val,raw));
   }
   Stm32OfficialProjectStore.Save(proj,projectPath);
   var wt=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
   var w=(Window)Activator.CreateInstance(wt,db,projectPath)!;const BindingFlags f=BindingFlags.Instance|BindingFlags.NonPublic;
   Stm32OfficialProject Current()=>(Stm32OfficialProject)wt.GetField("project",f)!.GetValue(w)!;
   bool Verified()=>wt.GetProperty("IsVerified",f)?.GetValue(w)is true;
   bool Running()=>wt.GetField("operation",f)!.GetValue(w)!=null;
   string Value(string id)=>(Find(w,"stm32-clock-"+id) as TextBox)?.Text??(Find(w,"stm32-clock-"+id) as Button)?.Content?.ToString()??throw new Exception("No visible clock field "+id);
   void Expect(string id,double expect){double.TryParse(Value(id),NumberStyles.Float,CultureInfo.InvariantCulture,out var val);Check(Math.Abs(val-expect)<1e-6,id+" actual UI = "+Value(id)+" expected "+expect);}
   void SendNumber(TextBox box,string val){Click(w,box);w.KeyPressQwerty(PhysicalKey.A,RawInputModifiers.Control);w.KeyReleaseQwerty(PhysicalKey.A,RawInputModifiers.Control);w.KeyTextInput(val);w.KeyPressQwerty(PhysicalKey.Enter,RawInputModifiers.None);w.KeyReleaseQwerty(PhysicalKey.Enter,RawInputModifiers.None);Pump();}
   currentWindow=w;w.Width=1600;w.Height=950;w.Show();Pump();
   try{
     Wait(()=>Verified()&&!Running(),"official H7 fixture validated",TimeSpan.FromSeconds(180));
     ClickButton(w,"\u65f6\u949f\u914d\u7f6e");Wait(()=>Find(w,"stm32-clock-PLLFRACN") is TextBox,"clock page");
     Expect("SysCLKOutput",200);Expect("AHBOutput",100);Expect("APB1Output",50);Expect("APB2Output",25);
     string before=Stm32OfficialProjectStore.Fingerprint(Current());
     var beforeIoc=Stm32IocDocument.Parse(Current().VerifiedIoc);
     Shot(w,Path.Combine(output,"new-clock-before.png"));
     var box=(TextBox)Find(w,"stm32-clock-PLLFRACN")!;
     SendNumber(box,"99999");
     Check(!Running()&&Verified()&&Stm32OfficialProjectStore.Fingerprint(Current())==before&&Value("PLLFRACN")=="0","out-of-range PLL fraction cannot alter confirmed clock or start an engine operation");
     box=(TextBox)Find(w,"stm32-clock-PLLFRACN")!;Click(w,box);
     w.KeyPressQwerty(PhysicalKey.A,RawInputModifiers.Control);w.KeyReleaseQwerty(PhysicalKey.A,RawInputModifiers.Control);w.KeyTextInput("1234");
     w.KeyPressQwerty(PhysicalKey.Escape,RawInputModifiers.None);w.KeyReleaseQwerty(PhysicalKey.Escape,RawInputModifiers.None);Pump();
     Check(box.IsFocused&&box.Text=="0"&&!Running()&&Stm32OfficialProjectStore.Fingerprint(Current())==before,"Escape restores upstream without losing focus or dirtying project");
     var view=(ScrollViewer)Find(w,"stm32-clock-scroll")!;var offset=view.Offset;
     var sw=System.Diagnostics.Stopwatch.StartNew();w.KeyTextInput("4096");w.KeyPressQwerty(PhysicalKey.Enter,RawInputModifiers.None);w.KeyReleaseQwerty(PhysicalKey.Enter,RawInputModifiers.None);Pump();
     Check(Running(),"one edit immediately starts official recomputation, no Verify click");
     Expect("SysCLKOutput",200);Expect("AHBOutput",100);
     Wait(()=>!Running()&&Verified()&&Stm32OfficialProjectStore.Fingerprint(Current())!=before,"official H7 fractional clock change",TimeSpan.FromSeconds(200));
     Console.WriteLine($"CLOCK H7 single change confirmed in {sw.Elapsed.TotalMilliseconds:F0}ms");
     foreach(var (id,expect) in new (string,double)[]{
        ("PLLFRACN",4096),("SysCLKOutput",202),("CpuClockOutput",202),("AHBOutput",101),
        ("APB1Output",50.5),("APB2Output",25.25),("APB3Output",101),("APB4Output",101),
        ("Tim1Output",101),("Tim2Output",50.5),("DIVQ1output",101),("DIVR1output",50.5),
        ("SPI123output",101),("USART16output",25.25),("USART234578output",50.5),("LSEOSC",32.768),
        ("DIVQ2output",129),("DIVQ3output",129)})Expect(id,expect);
     var after=Stm32IocDocument.Parse(Current().VerifiedIoc);
     foreach(var (field,expect) in new(string,string)[]{("VCO1OutputFreq_Value","404000000"),("VCOInput1Freq_Value","8000000"),("DIVP1Freq_Value","202000000"),("SYSCLKFreq_VALUE","202000000"),("CpuClockFreq_Value","202000000"),("HCLKFreq_Value","101000000"),("APB1Freq_Value","50500000"),("APB2Freq_Value","25250000"),("SPI123Freq_Value","101000000"),("USART16Freq_Value","25250000")})
       Check(after.GetValueOrDefault("RCC."+field)==expect,"verified official IOC "+field+"="+expect);
     foreach(var key in new[]{"RCC.VCO2OutputFreq_Value","RCC.VCO3OutputFreq_Value","RCC.LSE_VALUE.Ext","RCC.HSE_VALUE.Ext"})
       Check(after.GetValueOrDefault(key)==beforeIoc.GetValueOrDefault(key),"unrelated field unchanged "+key);
     var currentView=(ScrollViewer)Find(w,"stm32-clock-scroll")!;
     Check((currentView.Offset-offset).Length<1.1,"clock recompute keeps viewport pan position");
     Shot(w,Path.Combine(output,"new-clock-after.png"));
     ClickButton(w,"\u4fdd\u5b58");Pump();
     var saved=Stm32OfficialProjectStore.Load(projectPath);
     Check(saved.VerifiedFingerprint==Stm32OfficialProjectStore.Fingerprint(saved)&&Stm32IocDocument.Parse(saved.VerifiedIoc).GetValueOrDefault("RCC.SYSCLKFreq_VALUE")=="202000000","save stores coherent official updated frequencies");
   }finally{w.Close();Pump();}
 }
}
