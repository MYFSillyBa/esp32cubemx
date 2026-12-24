using System.Diagnostics;
using System.Collections.Concurrent;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using ESP32CubeMX.Core;
namespace ESP32CubeMX.UiSmoke;
internal static partial class Program
{
 private static void CheckH723NewPerf(Stm32OfficialDatabase db,string output)
 {
   var entry=db.Entries.First(e=>e.ReferenceName=="STM32H723VGTx");var device=db.LoadDevice(entry);
   var project=Stm32OfficialProjectStore.Create(entry);project.Name="H723TimingNew";string path=Path.Combine(output,"H723TimingNew.stmx");Stm32OfficialProjectStore.Save(project,path);
   var wt=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
   var w=(Window)Activator.CreateInstance(wt,db,path)!;const BindingFlags f=BindingFlags.Instance|BindingFlags.NonPublic;
   currentWindow=w;w.Width=1600;w.Height=920;
   Stm32OfficialProject Current()=>(Stm32OfficialProject)wt.GetField("project",f)!.GetValue(w)!;
   bool Verified()=>wt.GetProperty("IsVerified",f)?.GetValue(w)is true;bool Running()=>wt.GetField("operation",f)!.GetValue(w)!=null;
   IReadOnlyDictionary<string,string> Pins()=>(IReadOnlyDictionary<string,string>)wt.GetProperty("PinAssignments",f)!.GetValue(w)!;
   var engine=new Stm32CubeMxEngine(db);
   async Task<Stm32PeripheralModeChange> Measure(string ip,string? m,Action<string>? progress,Func<Action<string>,Task<Stm32PeripheralModeChange>> run){
     var sw=Stopwatch.StartNew();var marks=new ConcurrentDictionary<string,double>();int loads=0;
     var r=await run(line=>{
       marks.TryAdd("firstOutputMs",sw.Elapsed.TotalMilliseconds);
       var l=line.Trim();if(l.StartsWith("load ",StringComparison.OrdinalIgnoreCase)||l.StartsWith("config load ",StringComparison.OrdinalIgnoreCase)){Interlocked.Increment(ref loads);marks.TryAdd("loadCommandMs",sw.Elapsed.TotalMilliseconds);}
       if(l.StartsWith("set mode "+ip,StringComparison.OrdinalIgnoreCase)||l.StartsWith("reset mode "+ip,StringComparison.OrdinalIgnoreCase))marks.TryAdd("modeCommandMs",sw.Elapsed.TotalMilliseconds);
       if(l.StartsWith("get mode active "+ip,StringComparison.OrdinalIgnoreCase))marks.TryAdd("modeQueryMs",sw.Elapsed.TotalMilliseconds);
       if(l.StartsWith("config saveext ",StringComparison.OrdinalIgnoreCase))marks.TryAdd("saveCommandMs",sw.Elapsed.TotalMilliseconds);
       progress?.Invoke(line);
     });
     Console.WriteLine($"NEW PERF ENGINE {ip} {m??"disable"} elapsed={sw.Elapsed.TotalMilliseconds:F0}ms officialLoads={loads} success={r.Succeeded} "+string.Join(" ",marks.OrderBy(k=>k.Value).Select(k=>k.Key+"="+k.Value.ToString("F0"))));return r;
   }
   Func<Stm32OfficialProject,string,string?,Action<string>?,CancellationToken,Task<Stm32PeripheralModeChange>> mode=(p,ip,m,progress,ct)=>Measure(ip,m,progress,cb=>engine.ChangePeripheralModeAsync(p,ip,m,cb,ct));
   Func<Stm32OfficialProject,string,string,string?,string?,Action<string>?,CancellationToken,Task<Stm32PeripheralModeChange>> system=(p,ip,group,m,reset,progress,ct)=>Measure(ip,m,progress,cb=>reset is not null?engine.ResetPeripheralGroupOptionAsync(p,ip,group,reset,cb,ct):engine.ChangePeripheralGroupAsync(p,ip,group,m,cb,ct));
   wt.GetField("_modeChangeOverride",f)!.SetValue(w,mode);wt.GetField("_systemModeChangeOverride",f)!.SetValue(w,system);
   var cold=Stopwatch.StartNew();w.Show();Pump();
   try{
     Wait(()=>Verified()&&!Running()&&Find(w,"Stm32ResourceSearch")is TextBox,"H723 cold verify",TimeSpan.FromSeconds(180));Console.WriteLine($"NEW PERF COLD create+official initial verify+UI ready={cold.Elapsed.TotalMilliseconds:F0}ms");
     void Resource(string ip){var s=(TextBox)Find(w,"Stm32ResourceSearch")!;s.Text=ip;Pump();Click(w,Find(w,"Stm32Resource-"+ip)??throw new Exception("Missing "+ip));}
     bool Confirmed(string ip,string m)=>Current().ConfirmedPeripheralModes.GetValueOrDefault(ip)?.Contains(m,StringComparer.OrdinalIgnoreCase)==true;
     bool PackageWheel(){
       var view=Find(w,"stm32-pin-viewport")!; if(!view.IsEffectivelyEnabled)return false;
       var p=new Point(view.Bounds.Width/2,view.Bounds.Height/2);var center=view.TranslatePoint(p,w)??throw new Exception("viewport not attached");var package=PackageView(view);double before=Read<double>(package,"ZoomFactor");
       w.MouseMove(center);w.MouseWheel(center,new Vector(0,1));Pump();double after=Read<double>(package,"ZoomFactor");w.MouseWheel(center,new Vector(0,-1));Pump();return after>before;
     }
     void Timed(string label,Action begin,Func<bool> complete){
       Stopwatch sw=Stopwatch.StartNew();begin();Pump();
       bool page=Find(w,"stm32-pin-viewport")?.IsEffectivelyEnabled==true;
       bool editor=Find(w,"Stm32ResourceSearch")?.IsEffectivelyEnabled==true;
       bool zoom=PackageWheel();double? editableAt=editor?0:null,viewAt=page?0:null;
       Wait(()=>{
          if(editableAt==null&&Find(w,"Stm32ResourceSearch")?.IsEffectivelyEnabled==true)editableAt=sw.Elapsed.TotalMilliseconds;
          if(viewAt==null&&Find(w,"stm32-pin-viewport")?.IsEffectivelyEnabled==true)viewAt=sw.Elapsed.TotalMilliseconds;
          return !Running()&&complete();
       },label+" confirmed",TimeSpan.FromSeconds(200));
       Console.WriteLine($"NEW PERF UI {label} clickToConfirmed={sw.Elapsed.TotalMilliseconds:F0}ms initialCameraUsable={page} actualWheel={zoom} viewLockedMs={(viewAt??sw.Elapsed.TotalMilliseconds):F0} editingLockedMs={(editableAt??sw.Elapsed.TotalMilliseconds):F0} verified={Verified()}");
       Check(page&&zoom,label+" live package camera during backend transaction");
     }
     void Mode(string ip,string m){
       Resource(ip);var cb=(ComboBox)Find(w,"Stm32ResourceMode-"+ip)!;
       var opt=cb.Items.First(x=>x?.ToString()==m);
       Timed(ip+" "+m,()=>cb.SelectedItem=opt,()=>Confirmed(ip,m)&&Verified());
     }
     Mode("FDCAN1","FDCAN_Activate");Mode("FDCAN2","FDCAN_Activate");
     Resource("SYS");var sys=(ComboBox)Find(w,"Stm32SystemGroup-SYS-TimeBase")!;
     var tim=sys.Items.First(x=>x?.ToString()?.Contains("TIM6")==true);
     Timed("SYS TIM6",()=>sys.SelectedItem=tim,()=>Confirmed("SYS","TIM6")&&Verified());
     Resource("FDCAN1");
     Timed("FDCAN1 disable",()=>Click(w,Find(w,"Stm32ResourceDisable-FDCAN1")!),()=>!Confirmed("FDCAN1","FDCAN_Activate")&&Confirmed("FDCAN2","FDCAN_Activate")&&Confirmed("SYS","TIM6")&&Verified());
     var free=device.Pins.First(p=>p.IsIo&&!p.IsVirtual&&!Pins().ContainsKey(p.Name)&&p.Signals.Any(s=>s.Name=="GPIO"&&s.IoModes.Contains("Output",StringComparison.OrdinalIgnoreCase))&&Find(w,"stm32-pin-"+p.Name)!=null);
     Click(w,Find(w,"stm32-pin-"+free.Name)!);Wait(()=>Find(w,"Stm32PinFunction")is ComboBox,"GPIO inspector");
     var fn=(ComboBox)Find(w,"Stm32PinFunction")!;fn.SelectedItem=fn.Items.OfType<Stm32PinChoice>().First(o=>o.Value=="GPIO_Output");Pump();
     var gp=Stopwatch.StartNew();Click(w,Find(w,"Stm32PinApply")!);Pump();Console.WriteLine($"NEW PERF GPIO {free.Name} clickToFirstFrame={gp.Elapsed.TotalMilliseconds:F0}ms running={Running()} verified={Verified()}");
     if(!Running()&&!Verified())ClickButton(w,"\u6821\u9a8c");
     Wait(()=>Verified()&&!Running()&&Pins().GetValueOrDefault(free.Name)=="GPIO_Output","GPIO official readback",TimeSpan.FromSeconds(180));Console.WriteLine($"NEW PERF GPIO {free.Name} clickThroughOfficial={gp.Elapsed.TotalMilliseconds:F0}ms");
     Resource("USART1");var u=(ComboBox)Find(w,"Stm32ResourceMode-USART1")!;string before=Stm32OfficialProjectStore.Fingerprint(Current());string ioc=Current().VerifiedIoc;var cancelTimer=Stopwatch.StartNew();u.SelectedItem=u.Items.First(x=>x?.ToString()=="Asynchronous");Pump();
     Wait(()=>Running(),"cancellable actual operation");var cancel=(Button)wt.GetField("cancelButton",f)!.GetValue(w)!;Click(w,cancel);Wait(()=>!Running()&&Verified(),"cancelled old confirmed project");
     Check(Current().VerifiedIoc==ioc&&Stm32OfficialProjectStore.Fingerprint(Current())==before,"real cancelled UI transaction did not change confirmed state");
     Console.WriteLine($"NEW PERF cancel click to ready={cancelTimer.Elapsed.TotalMilliseconds:F0}ms");
     ClickButton(w,"\u4fdd\u5b58");Pump();
   }finally{w.Close();Pump();}
 }
}
