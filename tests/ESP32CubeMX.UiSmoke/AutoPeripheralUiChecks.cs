using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ESP32CubeMX.Core;
namespace ESP32CubeMX.UiSmoke;
internal static partial class Program
{
   private static void CheckAutoPeripheralUi(Stm32OfficialDatabase db,string output)
   {
       var entry=db.Entries.First(e=>e.ReferenceName=="STM32F407VGTx");
       var proj=Stm32OfficialProjectStore.Create(entry); proj.Name="AutoPeripheralUI";
       string path=Path.Combine(output,"AutoPeripheralUI.stmx");
       Stm32OfficialProjectStore.Save(proj,path);
       var wt=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
       var w=(Window)Activator.CreateInstance(wt,db,path)!;
       const BindingFlags f=BindingFlags.Instance|BindingFlags.NonPublic;
       Stm32OfficialProject Current()=>(Stm32OfficialProject)wt.GetField("project",f)!.GetValue(w)!;
       bool Verified()=>wt.GetProperty("IsVerified",f)?.GetValue(w) is true;
       IReadOnlyDictionary<string,string> Pins()=>(IReadOnlyDictionary<string,string>)wt.GetProperty("PinAssignments",f)!.GetValue(w)!;
       var pinIds=new[]{"PA9","PA10","PA2","PA3","PB6","PB7"};
       string ColorOf(string pin){var b=(Find(w,"stm32-pin-"+pin) as Button)??throw new Exception("No visible pad "+pin);return b.Background is ISolidColorBrush c?c.Color.ToString():b.Background?.ToString()??"";}
       string PadText(string pin){var p=Find(w,"stm32-pin-"+pin)??throw new Exception("No pad "+pin);return $"{AutomationProperties.GetName(p)} {ToolTip.GetTip(p)}"+" "+string.Join(" ",Fields(w).OfType<TextBlock>().Where(t=>t.Tag is Stm32OfficialPin q&&q.Name==pin).Select(t=>t.Text));}
       currentWindow=w; w.Width=1600;w.Height=920;w.Show();
       try{
          Wait(()=>Verified()&&Find(w,"Stm32ResourceSearch") is TextBox,"initial verified official UI",TimeSpan.FromSeconds(180));
          string bp=Stm32OfficialProjectStore.Fingerprint(Current());
          var colors=pinIds.ToDictionary(x=>x,ColorOf);
          void Resource(string ip){
             var search=(TextBox)(Find(w,"Stm32ResourceSearch")??throw new Exception("No left search"));
             search.Text=ip;Pump();
             Click(w,Find(w,"Stm32Resource-"+ip)??throw new Exception("No resource "+ip));
             Wait(()=>Find(w,"Stm32ResourceMode-"+ip) is ComboBox,"left mode selector for "+ip);
          }
          void SetMode(string ip,string token,Dictionary<string,string> expected){
              Resource(ip);
              var combo=(ComboBox)Find(w,"Stm32ResourceMode-"+ip)!;
              var items=combo.Items.Select(x=>(x,x?.ToString()??"")).ToArray();
              var item=items.FirstOrDefault(x=>x.Item2.Equals(token,StringComparison.OrdinalIgnoreCase));
              if(item.Item1==null) item=items.FirstOrDefault(x=>x.Item2.Contains(token,StringComparison.OrdinalIgnoreCase));
              if(item.Item1==null)throw new Exception("Missing "+token+" actual options: "+string.Join("|",items.Select(i=>i.Item2)));
              Console.WriteLine("MODE "+ip+" selected "+item.Item2);
              // Drive the real ComboBox selection event; no old Apply/Validate control.
              combo.SelectedItem=item.Item1;Pump();
              Wait(()=>Verified()&&Find(w,"Stm32ResourceSearch")?.IsEffectivelyEnabled==true&&(expected.All(e=>Pins().TryGetValue(e.Key,out var value)&&value==e.Value)||Find(w,"Stm32PeripheralModeNotice") is TextBlock),"official "+ip+" mapped to "+string.Join(",",expected.Keys),TimeSpan.FromSeconds(200));
              if(!expected.All(e=>Pins().TryGetValue(e.Key,out var value)&&value==e.Value))throw new Exception("Official transaction did not match pinout: "+((Find(w,"Stm32PeripheralModeNotice") as TextBlock)?.Text??"no notice"));
              foreach(var x in expected){
                 Check(ColorOf(x.Key)!=colors[x.Key],ip+" "+x.Key+" visible pad color differs from unassigned");
                 Check(PadText(x.Key).Contains(x.Value,StringComparison.Ordinal),ip+" "+x.Key+" visible signal label/tooltip "+x.Value);
                 var ioc=Stm32IocDocument.Parse(Current().VerifiedIoc);
                 Check(ioc.GetValueOrDefault(x.Key+".Signal")==x.Value,ip+" "+x.Key+" official IOC readback");
              }
          }
          Resource("USART1");
          Check(Stm32OfficialProjectStore.Fingerprint(Current())==bp&&!Pins().Any(p=>p.Value.StartsWith("USART1_")),"opening peripheral alone changes no pinout");
          SetMode("USART1","Asynchronous",new(){{"PA9","USART1_TX"},{"PA10","USART1_RX"}});
          Shot(w,Path.Combine(output,"USART1-auto-assignment.png"));
          SetMode("USART2","Asynchronous",new(){{"PA2","USART2_TX"},{"PA3","USART2_RX"}});
          Check(Pins().GetValueOrDefault("PA9")=="USART1_TX"&&Pins().GetValueOrDefault("PA10")=="USART1_RX","enabling USART2 retains USART1");
          Resource("USART1"); var disable=Find(w,"Stm32ResourceDisable-USART1")??throw new Exception("Missing disable on left");
          Click(w,disable);Wait(()=>Verified()&&!Pins().Any(p=>p.Value.StartsWith("USART1_"))&&Find(w,"Stm32ResourceSearch")?.IsEffectivelyEnabled==true,"disable USART1 official remap/release",TimeSpan.FromSeconds(200));
          foreach(var pin in new[]{"PA9","PA10"}){
             Check(ColorOf(pin)==colors[pin],"disabled "+pin+" returns to baseline unassigned appearance");
             Check(!PadText(pin).Contains("USART1_"),"disabled "+pin+" no stale signal label");
          }
          Check(Pins().GetValueOrDefault("PA2")=="USART2_TX"&&Pins().GetValueOrDefault("PA3")=="USART2_RX","disabling USART1 retains USART2");
          Shot(w,Path.Combine(output,"USART1-disabled.png"));
          var save=w.GetVisualDescendants().OfType<Button>().FirstOrDefault(b=>Equals(b.Content,"\u4fdd\u5b58"))??throw new Exception("No save");
          Click(w,save);Pump();
          var saved=Stm32OfficialProjectStore.Load(path);
          Check(saved.VerifiedFingerprint==Stm32OfficialProjectStore.Fingerprint(saved),"saved file contains official verified revision");
          var v=Stm32IocDocument.Parse(saved.VerifiedIoc);
          int.TryParse(v.GetValueOrDefault("Mcu.PinsNb"),out int count);
          var activePins=Enumerable.Range(0,count).Select(i=>v.GetValueOrDefault("Mcu.Pin"+i)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
          int.TryParse(v.GetValueOrDefault("Mcu.IPNb"),out int ips);
          var activeIps=Enumerable.Range(0,ips).Select(i=>v.GetValueOrDefault("Mcu.IP"+i)).ToArray();
          Check(!activePins.Contains("PA9")&&!activePins.Contains("PA10")&&activePins.Contains("PA2")&&activePins.Contains("PA3")&&!activeIps.Contains("USART1")&&activeIps.Contains("USART2"),"saved IOC active enumeration omits USART1 and persists USART2");
          Check(v.GetValueOrDefault("PA2.Signal")=="USART2_TX"&&v.GetValueOrDefault("PA3.Signal")=="USART2_RX","saved active USART2 signal fields exactly reflect official assignments");
       }finally{w.Close();Pump();}
   }
    private static void CheckBlockedPeripheralUi(Stm32OfficialDatabase db,string output)
    {
        var entry=db.Entries.First(e=>e.ReferenceName=="STM32F407VGTx");
        var proj=Stm32OfficialProjectStore.Create(entry);
        proj.Name="AutoPeripheralConflict";
        string path=Path.Combine(output,"AutoPeripheralConflict.stmx");
        var blockers=new[]{"PA9","PA10","PB6","PB7"};
        foreach(var p in blockers){proj.Actions.Add(new(Stm32OfficialActionKind.Pin,p,"GPIO_Output"));proj.PinEditLocks.Add(p);}
        proj.Actions.Add(new(Stm32OfficialActionKind.GpioParameter,"PA9","GPIO_Label","LOCKED_LED"));
        Stm32OfficialProjectStore.Save(proj,path);
        var wt=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        var w=(Window)Activator.CreateInstance(wt,db,path)!;
        const BindingFlags f=BindingFlags.Instance|BindingFlags.NonPublic;
        Stm32OfficialProject Current()=>(Stm32OfficialProject)wt.GetField("project",f)!.GetValue(w)!;
        bool Verified()=>wt.GetProperty("IsVerified",f)?.GetValue(w) is true;
        IReadOnlyDictionary<string,string> Pins()=>(IReadOnlyDictionary<string,string>)wt.GetProperty("PinAssignments",f)!.GetValue(w)!;
        currentWindow=w; w.Width=1600;w.Height=920;w.Show();
        try{
           Wait(()=>Verified()&&Find(w,"Stm32ResourceSearch") is TextBox,"initial all USART1 candidates intentionally occupied",TimeSpan.FromSeconds(180));
           Check(blockers.All(p=>Pins().GetValueOrDefault(p)=="GPIO_Output"),"conflict fixture all four GPIO are assigned");
           string previous=Stm32OfficialProjectStore.Fingerprint(Current());
           string ioc=Current().VerifiedIoc;
           var search=(TextBox)Find(w,"Stm32ResourceSearch")!;search.Text="USART1";Pump();
           Click(w,Find(w,"Stm32Resource-USART1")!);Wait(()=>Find(w,"Stm32ResourceMode-USART1") is ComboBox,"USART1 mode selector");
           var combo=(ComboBox)Find(w,"Stm32ResourceMode-USART1")!;
           var option=combo.Items.FirstOrDefault(x=>x?.ToString()?.Contains("Asynchronous",StringComparison.OrdinalIgnoreCase)==true);
           Check(option is not null,"blocked USART1 mode available for conflict feedback");
           combo.SelectedItem=option;Pump();
           Wait(()=>Find(w,"Stm32ResourceMode-USART1")?.IsEffectivelyEnabled==true&&Find(w,"Stm32PeripheralModeNotice") is Control c&&c.IsEffectivelyVisible,"conflict feedback completes without native modal",TimeSpan.FromSeconds(200));
           Check(Verified()&&previous==Stm32OfficialProjectStore.Fingerprint(Current())&&ioc==Current().VerifiedIoc,"failed transaction leaves prior confirmed project byte-for-byte unchanged");
           Check(blockers.All(p=>Pins().GetValueOrDefault(p)=="GPIO_Output")&&Current().PinEditLocks.Count==4,"existing four GPIO and editor locks not overwritten");
           Check(!Pins().Any(p=>p.Value.StartsWith("USART1_"))&&Stm32IocDocument.Parse(Current().VerifiedIoc).GetValueOrDefault("PA9.GPIO_Label")=="LOCKED_LED","failed assignment neither invents UART pin nor loses label");
           Shot(w,Path.Combine(output,"USART1-conflict.png"));
        }finally{w.Close();Pump();}
    }

}
