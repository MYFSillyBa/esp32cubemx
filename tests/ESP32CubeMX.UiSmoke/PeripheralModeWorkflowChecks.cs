using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    // This test exercises actual resource, popup, package, inspector and toolbar handlers.
    // The fixture stands in for the separately tested STM32CubeMX transaction; no Java,
    // hardware, desktop focus, user's project or installed database is needed here.
    private static void CheckSyntheticModeWorkflow()
    {
        UiSmokeApp.Start();
        string temp=Path.Combine(Path.GetTempPath(),"stm32-peripheral-workflow-"+Guid.NewGuid().ToString("N"));
        string mcu=Path.Combine(temp,"db","mcu");
        Directory.CreateDirectory(Path.Combine(mcu,"IP"));
        try
        {
            File.WriteAllText(Path.Combine(mcu,"families.xml"),"<Families />");
            File.WriteAllText(Path.Combine(mcu,"IP","USART-test_Modes.xml"),"""
              <IP>
               <RefMode Name="Asynchronous"><Signal Name="TX"/><Signal Name="RX"/><Parameter Name="BaudRate"/></RefMode>
               <RefMode Name="Synchronous"><Signal Name="TX"/><Signal Name="RX"/><Signal Name="CK"/><Parameter Name="BaudRate"/></RefMode>
               <ModeLogicOperator Name="OR"><Mode Name="Asynchronous"/><Mode Name="Synchronous"/></ModeLogicOperator>
               <RefParameter Name="BaudRate" DefaultValue="115200" Visible="true"/>
              </IP>
              """);
            var db=Stm32OfficialDatabase.Open(temp);
            var entry=new Stm32DeviceEntry("Fixture","Fixture","Fixture","Fixture","Synthetic","Unit","SO8N");
            Stm32OfficialSignal gpio=new("GPIO","Input,Output",null);
            var ip=new Stm32OfficialIp("USART","USART1","test","");
            var pins=new[]
            {
                new Stm32OfficialPin("PA0","1","I/O",[gpio]),
                new Stm32OfficialPin("PA9","2","I/O",[gpio,new("USART1_TX","",7)]),
                new Stm32OfficialPin("PA10","3","I/O",[gpio,new("USART1_RX","",7)]),
                new Stm32OfficialPin("PA8","4","I/O",[gpio,new("USART1_CK","",7)]),
                new Stm32OfficialPin("PB0","5","I/O",[gpio]),
                new Stm32OfficialPin("PB1","6","I/O",[gpio]),
                new Stm32OfficialPin("PB2","7","I/O",[gpio]),
                new Stm32OfficialPin("PB3","8","I/O",[gpio]),
            };
            var manyResources=new List<Stm32OfficialIp>{ip,new("GPIO","GPIO","test","")};
            manyResources.AddRange(Enumerable.Range(1,45).Select(n=>new Stm32OfficialIp("TIM","TIM"+n,"test","")));
            var device=new Stm32OfficialDevice(entry,"",pins,manyResources,new Dictionary<string,string>());
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var type=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
            var owner=(Window)Activator.CreateInstance(type,db,null)!;
            // Mount the production shell into a headless host without running its Opened handler.
            var shell=owner.Content;owner.Content=null;
            var w=new Window{Width=1500,Height=920,Content=shell};
            var start=Stm32OfficialProjectStore.Create(entry);
            start.PinEditLocks.Add("PA0");
            string Ioc(string? mode)
            {
                var result="Mcu.Name=Fixture\nMcu.PinsNb="+(mode=="Synchronous"?5:mode is not null?3:1)+"\n"+
                    "Mcu.Pin0=PA0\nPA0.Signal=GPIO_Output\nPA0.GPIO_Label=USER_LED\nPA0.Locked=true\n";
                if(mode is not null)result+="Mcu.Pin1=PA9\nPA9.Signal=USART1_TX\nPA9.Mode="+mode+
                    "\nMcu.Pin2=PA10\nPA10.Signal=USART1_RX\nPA10.Mode="+mode+"\nUSART1.BaudRate=115200\n";
                if(mode=="Synchronous")result+="Mcu.Pin3=PA8\nPA8.Signal=S_USART1_CK\nPA8.Mode="+mode+"\nMcu.Pin4=VP_USART1_Test\nVP_USART1_Test.Signal=USART1_VIRTUAL\nVP_USART1_Test.Mode="+mode+"\n";
                return result;
            }
            void SaveVerified(Stm32OfficialProject p,string? mode)
            {
                p.InitialIoc=p.VerifiedIoc=Ioc(mode);
                p.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(p);
            }
            SaveVerified(start,null);
            type.GetField("project",flags)!.SetValue(owner,start);
            type.GetField("device",flags)!.SetValue(owner,device);
            type.GetField("selectedPin",flags)!.SetValue(owner,"PA0");
            type.GetMethod("RefreshWorkspace",flags)!.Invoke(owner,null);
            Stm32OfficialProject Current()=>(Stm32OfficialProject)type.GetField("project",flags)!.GetValue(owner)!;
            var requests=new List<string?>();
            TaskCompletionSource<Stm32PeripheralModeChange>? pending=null;
            Stm32OfficialProject? input=null;
            Func<Stm32OfficialProject,string,string?,Action<string>?,CancellationToken,Task<Stm32PeripheralModeChange>> call=
                (snapshot,instance,mode,progress,token)=>
                {
                    if(instance!="USART1")throw new InvalidOperationException("unexpected instance");
                    requests.Add(mode);input=snapshot;
                    pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
                    return pending.Task.WaitAsync(token);
                };
            type.GetField("_modeChangeOverride",flags)!.SetValue(owner,call);
            void Choose(string id,string mode)
            {
                var combo=(ComboBox)(Find(w,id)??throw new InvalidOperationException("missing "+id));
                int index=combo.Items.OfType<string>().ToList().FindIndex(x=>x==mode);
                if(index<0)throw new InvalidOperationException("missing mode "+mode);
                Click(w,combo);
                Wait(()=>combo.IsDropDownOpen,"mode dropdown opened");
                var item=(ComboBoxItem)(combo.ContainerFromIndex(index)??throw new InvalidOperationException("mode entry missing"));
                var popup=TopLevel.GetTopLevel(item)??throw new InvalidOperationException("mode popup detached");
                var point=item.TranslatePoint(new Point(item.Bounds.Width/2,item.Bounds.Height/2),popup)??throw new InvalidOperationException("mode entry not laid out");
                popup.MouseMove(point);popup.MouseDown(point,MouseButton.Left);popup.MouseUp(point,MouseButton.Left);Pump();
            }
            void Complete(string? mode)
            {
                var result=Stm32OfficialProjectStore.Clone(input!);
                SaveVerified(result,mode);
                pending!.SetResult(new(true,result,"fixture",[]));
                Wait(()=>Button(w,"时钟配置") is {IsEffectivelyEnabled:true},"mode transaction success returns to workspace");
            }
            string? ActiveName(string pad)=>Find(w,"stm32-pin-"+pad) is {} c?AutomationProperties.GetName(c):null;
            bool Assigned(string pad,string signal)=>ActiveName(pad)?.Contains(signal,StringComparison.Ordinal)==true;
            var was=start.VerifiedFingerprint;
            w.Show();Pump();
            try
            {
                Check(Assigned("PA0","GPIO_Output")&&!Assigned("PA9","USART1_TX"),"mode initial workspace shows only existing GPIO");
                var viewport=Find(w,"stm32-pin-viewport")!;
                var view=PackageView(viewport);var pt=Project(w,Find(w,"stm32-pin-PA0")!);
                w.MouseWheel(pt,new Vector(0,1));Pump();double zoom=Read<double>(view,"ZoomFactor");
                var oldPan=Read<Vector>(view,"PanOffset");var panStart=Project(w,Find(w,"stm32-pin-PA0")!);
                var delta=new Vector(12,9);
                w.MouseDown(panStart,MouseButton.Right);w.MouseMove(panStart+delta,RawInputModifiers.RightMouseButton);w.MouseUp(panStart+delta,MouseButton.Right);Pump();
                var pan=Read<Vector>(view,"PanOffset");
                Check((pan-oldPan-delta).Length<1.1,"existing package drag and zoom still operate");
                Click(w,Find(w,"Stm32Resource-USART1")!);
                Check(requests.Count==0&&Find(w,"Stm32ResourceMode-USART1") is ComboBox,"click resource expands official modes without guessing one");
                Check(Fields(w).OfType<TextBlock>().Any(t=>t.Text=="系统核心 / GPIO")&&
                    Fields(w).OfType<TextBlock>().Any(t=>t.Text=="通信"),"resources display functional navigation categories");
                Choose("Stm32ResourceMode-USART1","Asynchronous");
                Wait(()=>requests.Count==1,"left mode selection starts transaction");
                Check(requests[0]=="Asynchronous"&&pending is { Task.IsCompleted:false }&&!Button(w,"时钟配置")!.IsEffectivelyEnabled,
                    "one mouse selection begins the transaction and prevents concurrent edits");
                Check(Button(w,"取消操作") is {IsEffectivelyVisible:true,IsEffectivelyEnabled:true}&&!Assigned("PA9","USART1_TX")&&Current().VerifiedFingerprint==was,
                    "pending transaction keeps original pinout and exposes cancel");
                Check(Find(w,"stm32-pin-viewport") is {IsEffectivelyEnabled:true}&&
                    Find(w,"Stm32ResourceScroll") is {IsEffectivelyEnabled:true}&&
                    Find(w,"Stm32ResourceMode-USART1") is {IsEffectivelyEnabled:false},
                    "pending mode transaction disables mutation but leaves physical view and resource scroll usable");
                var pendingAnchor=Project(w,Find(w,"stm32-pin-PA0")!);
                w.MouseWheel(pendingAnchor,new Vector(0,1));Pump();
                Check(Read<double>(view,"ZoomFactor")>zoom,"real package zoom remains responsive during the asynchronous official transaction");
                zoom=Read<double>(view,"ZoomFactor");pan=Read<Vector>(view,"PanOffset");
                Complete("Asynchronous");
                Check(Assigned("PA9","USART1_TX")&&Assigned("PA10","USART1_RX")&&Assigned("PA0","GPIO_Output"),"confirmed default pins immediately appear assigned in the package");
                bool Green(string pin)=>Find(w,"stm32-pin-"+pin) is Button {Background:ISolidColorBrush b}&&b.Color==Color.Parse("#2E9E8F");
                Check(Green("PA9")&&Green("PA10"),"confirmed default pads are rendered in the actual assigned green color");
                var resourceScroll=(ScrollViewer)Find(w,"Stm32ResourceScroll")!;
                var choiceButton=Find(w,"Stm32Resource-USART1")!;
                var resourcePoint=choiceButton.TranslatePoint(new Point(0,0),resourceScroll);
                Check(resourceScroll.Offset.Y>0&&resourcePoint is {} y&&y.Y>=-2&&y.Y+choiceButton.Bounds.Height<=resourceScroll.Bounds.Height+2,
                    "long resource list keeps selected peripheral visible after confirmed mode refresh");
                var rebuilt=PackageView(Find(w,"stm32-pin-viewport")!);
                Check(Math.Abs(Read<double>(rebuilt,"ZoomFactor")-zoom)<.0001&&(Read<Vector>(rebuilt,"PanOffset")-pan).Length<1.1,
                    "official mode refresh preserves package camera");
                Check(Stm32OfficialPinEditing.Parameter(Current(),"PA0","GPIO_Label")=="USER_LED"&&Stm32OfficialPinEditing.Locked(Current(),"PA0"),"manual GPIO label and lock retained");
                var combo=(ComboBox)Find(w,"Stm32PeripheralMode")!;
                Check(Equals(combo.SelectedItem,"Asynchronous")&&Find(w,"Stm32ResourceDisable-USART1") is Button,"middle mode and left disable reflect confirmed state");
                var tabs=Fields(w).OfType<TabControl>().FirstOrDefault(t=>t.Items.OfType<TabItem>().Any(i=>Equals(i.Header,"GPIO")));
                if(tabs is null)throw new InvalidOperationException("no GPIO parameter tab");
                var gpioTab=tabs.Items.OfType<TabItem>().First(t=>Equals(t.Header,"GPIO"));
                Click(w,gpioTab);
                Check(Fields(w).OfType<Button>().Any(b=>b.Content?.ToString()?.Contains("USART1_TX")==true)&&
                      Fields(w).OfType<Button>().Any(b=>b.Content?.ToString()?.Contains("USART1_RX")==true),"peripheral GPIO tab exposes assigned pads");

                Choose("Stm32PeripheralMode","Synchronous");
                Wait(()=>requests.Count==2,"central mode starts transaction");
                pending!.SetResult(new(false,null,"fixture",["KO","PA8 已被用户锁定"]));
                Wait(()=>Button(w,"时钟配置") is {IsEffectivelyEnabled:true},"conflict returns to existing workspace");
                Check(((ComboBox)Find(w,"Stm32PeripheralMode")!).SelectedItem?.ToString()=="Asynchronous"&&Assigned("PA9","USART1_TX")&&!Assigned("PA8","S_USART1_CK"),
                    "declined mode restores old mode and pins");
                var conflictNotice=(Find(w,"Stm32PeripheralModeNotice") as TextBlock)?.Text;
                Check(conflictNotice?.Contains("PA8")==true&&conflictNotice.Contains("原厂未接受此模式")&&conflictNotice.Contains("（原厂：KO）"),"the conflict explains the original KO without hiding detailed feedback");

                Choose("Stm32ResourceMode-USART1","Synchronous");
                Wait(()=>requests.Count==3,"mode selection after refusal retries");
                Complete("Synchronous");
                Check(Assigned("PA8","S_USART1_CK"),"successfully changed mode immediately adds its confirmed shared signal pin");
                Check((Find(w,"Stm32ResourceModeState-USART1") as TextBlock)?.Text?.Contains("3 个引脚")==true,
                    "resource count includes shared signals without counting virtual pins");
                Check((Find(w,"Stm32ResourceStats") as TextBlock)?.Text=="4 已分配 / 8 引出 GPIO",
                    "workspace totals exclude nonphysical virtual pins");
                Click(w,Find(w,"Stm32ResourceDisable-USART1")!);
                Wait(()=>requests.Count==4,"disable command starts transaction");
                Check(requests[3] is null,"explicit disable requests real removal");
                Complete(null);
                Check(!Assigned("PA9","USART1_TX")&&!Assigned("PA10","USART1_RX")&&!Assigned("PA8","S_USART1_CK")&&Assigned("PA0","GPIO_Output"),
                    "confirmed disable removes mode pins without affecting existing GPIO");
                Check(Find(w,"Stm32ResourceDisable-USART1") is null,"disabled instance no longer offers remove");
                ClickButton(w,"撤销");
                Check(Assigned("PA9","USART1_TX")&&Assigned("PA8","S_USART1_CK"),"one undo restores the entire previous mode and pins");
                ClickButton(w,"重做");
                Check(!Assigned("PA9","USART1_TX")&&Stm32OfficialPinEditing.Locked(Current(),"PA0"),"redo restores disabled state and user lock");
                // Use the keyboard-only interaction for this final selection instead of a popup click.
                var keyboardCombo=(ComboBox)Find(w,"Stm32ResourceMode-USART1")!;
                keyboardCombo.Focus();Pump();
                w.KeyPressQwerty(PhysicalKey.F4,RawInputModifiers.None);w.KeyReleaseQwerty(PhysicalKey.F4,RawInputModifiers.None);Pump();
                Wait(()=>keyboardCombo.IsDropDownOpen,"keyboard opens the mode dropdown");
                var option=(ComboBoxItem)keyboardCombo.ContainerFromIndex(0)!;
                var popup=TopLevel.GetTopLevel(option)!;
                popup.KeyPressQwerty(PhysicalKey.ArrowDown,RawInputModifiers.None);popup.KeyReleaseQwerty(PhysicalKey.ArrowDown,RawInputModifiers.None);Pump();
                popup.KeyPressQwerty(PhysicalKey.Enter,RawInputModifiers.None);popup.KeyReleaseQwerty(PhysicalKey.Enter,RawInputModifiers.None);Pump();
                Wait(()=>requests.Count==5,"keyboard mode selection after redo");
                Check(requests[4]=="Asynchronous","keyboard mode selection starts the same verified transaction");
                ClickButton(w,"取消操作");
                Wait(()=>Button(w,"时钟配置") is {IsEffectivelyEnabled:true},"cancel returns to workspace");
                Check(!Assigned("PA9","USART1_TX")&&(Find(w,"Stm32PeripheralModeNotice") as TextBlock)?.Text?.Contains("取消")==true,"cancelled transaction does not change pinout");
            }
            finally{w.Close();Pump();}
        }
        finally{Directory.Delete(temp,true);}
    }
}
