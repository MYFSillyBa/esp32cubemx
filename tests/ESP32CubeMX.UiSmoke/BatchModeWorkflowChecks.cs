using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    // Actual Avalonia resource/toolbar/modal-boundary interactions with an injected
    // official transaction response. The real CLI multi-instance test is separate.
    private static void CheckSyntheticBatchModeWorkflow()
    {
        UiSmokeApp.Start();
        string temp=Path.Combine(Path.GetTempPath(),"stm32-batch-ui-"+Guid.NewGuid().ToString("N"));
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
            File.WriteAllText(Path.Combine(mcu,"IP","RCC-test_Modes.xml"),"""
              <IP><RefMode Name="HSE-External-Oscillator"/><ModeLogicOperator Name="OR">
                <Mode Name="HSE-External-Oscillator"/></ModeLogicOperator></IP>
              """);
            var db=Stm32OfficialDatabase.Open(temp);
            var entry=new Stm32DeviceEntry("Fixture","Fixture","Fixture","Fixture","Synthetic","Unit","SO8N");
            Stm32OfficialSignal gpio=new("GPIO","Input,Output",null);
            var pins=new[]
            {
                new Stm32OfficialPin("PA0","1","I/O",[gpio]),
                new Stm32OfficialPin("PA9","2","I/O",[gpio,new("USART1_TX","",7)]),
                new Stm32OfficialPin("PA10","3","I/O",[gpio,new("USART1_RX","",7)]),
                new Stm32OfficialPin("PA8","4","I/O",[gpio,new("USART1_CK","",7)]),
                new Stm32OfficialPin("PB6","5","I/O",[gpio,new("USART2_TX","",7)]),
                new Stm32OfficialPin("PB7","6","I/O",[gpio,new("USART2_RX","",7)]),
                new Stm32OfficialPin("PC0","7","I/O",[gpio]),
                new Stm32OfficialPin("PC1","8","I/O",[gpio])
            };
            var uart1=new Stm32OfficialIp("USART","USART1","test","");
            var uart2=new Stm32OfficialIp("USART","USART2","test","");
            var rcc=new Stm32OfficialIp("RCC","RCC","test","");
            var dev=new Stm32OfficialDevice(entry,"",pins,[uart1,uart2,rcc,new("GPIO","GPIO","test","")],new Dictionary<string,string>());
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var type=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
            var owner=(Window)Activator.CreateInstance(type,db,null)!;
            var shell=owner.Content;owner.Content=null;
            var w=new Window{Width=1500,Height=950,Content=shell};
            string file=Path.Combine(temp,"must-not-save-before-apply.stmx");
            var start=Stm32OfficialProjectStore.Create(entry);start.PinEditLocks.Add("PA0");
            string Ioc(string first,bool second)
            {
                int count=3+(first=="Synchronous"?1:0)+(second?2:0);
                var result=$"Mcu.Name=Fixture\nMcu.PinsNb={count}\nMcu.Pin0=PA0\nPA0.Signal=GPIO_Output\nPA0.GPIO_Label=USER_LED\nPA0.Locked=true\n"+
                    "Mcu.Pin1=PA9\nPA9.Signal=USART1_TX\nPA9.Mode="+first+"\nMcu.Pin2=PA10\nPA10.Signal=USART1_RX\nPA10.Mode="+first+"\n";
                int n=3;
                if(first=="Synchronous")result+=$"Mcu.Pin{n++}=PA8\nPA8.Signal=USART1_CK\nPA8.Mode={first}\n";
                if(second)result+=$"Mcu.Pin{n++}=PB6\nPB6.Signal=USART2_TX\nPB6.Mode=Asynchronous\nMcu.Pin{n}=PB7\nPB7.Signal=USART2_RX\nPB7.Mode=Asynchronous\n";
                return result;
            }
            Stm32OfficialProject Verified(Stm32OfficialProject p,string first,bool second)
            {
                p.InitialIoc=p.VerifiedIoc=Ioc(first,second);p.Actions.Clear();
                p.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(p);return p;
            }
            Verified(start,"Asynchronous",false);
            string baseline=start.VerifiedIoc;
            type.GetField("project",flags)!.SetValue(owner,start);
            type.GetField("projectFile",flags)!.SetValue(owner,file);
            type.GetField("device",flags)!.SetValue(owner,dev);
            type.GetField("selectedPin",flags)!.SetValue(owner,"PA0");
            type.GetMethod("RefreshWorkspace",flags)!.Invoke(owner,null);
            Stm32OfficialProject Current()=>(Stm32OfficialProject)type.GetField("project",flags)!.GetValue(owner)!;
            var batches=new List<Stm32PeripheralModeRequest[]>();
            var singles=new List<string?>();
            TaskCompletionSource<Stm32PeripheralModeChange>? pending=null;
            Stm32OfficialProject? batchInput=null;
            Func<Stm32OfficialProject,IReadOnlyList<Stm32PeripheralModeRequest>,Action<string>?,CancellationToken,Task<Stm32PeripheralModeChange>> call=
                (snapshot,requests,_,token)=>
                {
                    batches.Add(requests.ToArray());batchInput=snapshot;
                    pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
                    return pending.Task.WaitAsync(token);
                };
            Func<Stm32OfficialProject,string,string?,Action<string>?,CancellationToken,Task<Stm32PeripheralModeChange>> single=
                (snapshot,instance,mode,_,token)=>
                {
                    singles.Add(mode);
                    return Task.FromResult(new Stm32PeripheralModeChange(true,Verified(Stm32OfficialProjectStore.Clone(snapshot),mode!,true),"fixture",[]));
                };
            type.GetField("_batchModeChangeOverride",flags)!.SetValue(owner,call);
            type.GetField("_modeChangeOverride",flags)!.SetValue(owner,single);

            Control Get(string id)=>Find(w,id)??throw new InvalidOperationException("missing "+id);
            string Notice()=>(Find(w,"Stm32BatchModeNotice") as TextBlock)?.Text??"";
            bool Count(int n)=>(Find(w,"Stm32BatchModeCount") as TextBlock)?.Text?.StartsWith($"待处理 {n} /",StringComparison.Ordinal)==true;
            bool Assigned(string pin,string signal)=>Find(w,"stm32-pin-"+pin) is {} c&&AutomationProperties.GetName(c)?.Contains(signal,StringComparison.Ordinal)==true;
            void Resource(string name)=>Click(w,Get("Stm32Resource-"+name));
            void Choose(string instance,string mode,bool keyboard=false)
            {
                var combo=(ComboBox)Get("Stm32ResourceMode-"+instance);
                int index=combo.Items.OfType<string>().ToList().FindIndex(x=>x==mode);
                if(index<0)throw new InvalidOperationException("missing mode "+mode);
                if(!keyboard)Click(w,combo);
                else
                {
                    combo.Focus();Pump();
                    w.KeyPressQwerty(PhysicalKey.F4,RawInputModifiers.None);w.KeyReleaseQwerty(PhysicalKey.F4,RawInputModifiers.None);Pump();
                }
                Wait(()=>combo.IsDropDownOpen,"mode dropdown opened");
                var item=(ComboBoxItem)(combo.ContainerFromIndex(index)??throw new InvalidOperationException("mode entry missing"));
                var popup=TopLevel.GetTopLevel(item)??throw new InvalidOperationException("mode popup detached");
                if(keyboard)
                {
                    // For the second inactive UART fixture the initial selection is empty:
                    // ArrowDown selects the first official choice, then Enter commits it.
                    if(index!=0)throw new InvalidOperationException("keyboard fixture expects first choice");
                    popup.KeyPressQwerty(PhysicalKey.ArrowDown,RawInputModifiers.None);popup.KeyReleaseQwerty(PhysicalKey.ArrowDown,RawInputModifiers.None);Pump();
                    popup.KeyPressQwerty(PhysicalKey.Enter,RawInputModifiers.None);popup.KeyReleaseQwerty(PhysicalKey.Enter,RawInputModifiers.None);Pump();
                }
                else
                {
                    var point=item.TranslatePoint(new Point(item.Bounds.Width/2,item.Bounds.Height/2),popup)!.Value;
                    popup.MouseMove(point);popup.MouseDown(point,MouseButton.Left);popup.MouseUp(point,MouseButton.Left);Pump();
                }
            }
            bool Idle()=>Button(w,"时钟配置") is {IsEffectivelyEnabled:true};
            w.Show();Pump();
            try
            {
                Check(((CheckBox)Get("Stm32BatchModeToggle")).IsChecked!=true,"ordinary immediate validation remains default");
                var package=PackageView(Get("stm32-pin-viewport"));
                Click(w,Get("Stm32BatchModeToggle"));
                Check(Count(0),"batch mode explicitly enabled, queue empty");
                Resource("USART1");Choose("USART1","Synchronous");
                Check(Count(1)&&Find(w,"Stm32ResourcePending-USART1") is TextBlock {Text:"待"}&&
                    !Assigned("PA8","USART1_CK")&&Assigned("PA9","USART1_TX")&&batches.Count==0&&singles.Count==0,
                    "changing an active instance queues only a visibly pending target; confirmed pins remain unchanged");
                Check(ReferenceEquals(package,PackageView(Get("stm32-pin-viewport"))),"queue edits keep the package attached and camera alive");
                Resource("USART2");Choose("USART2","Asynchronous",keyboard:true);
                Check(Count(2)&&Find(w,"Stm32ResourcePending-USART2") is TextBlock {Text:"待"}&&!Assigned("PB6","USART2_TX")&&batches.Count==0,
                    "keyboard queues next peripheral immediately with no official process");
                Resource("USART1");Choose("USART1","Asynchronous");
                Check(Count(1)&&Find(w,"Stm32ResourcePending-USART1") is null,"selecting already-confirmed mode removes only its queued change");
                Choose("USART1","Synchronous");
                Click(w,Get("Stm32BatchRemove-USART2"));
                Check(Count(1)&&Find(w,"Stm32ResourcePending-USART2") is null,"remove deletes one pending request");
                Resource("USART2");Choose("USART2","Asynchronous");
                Click(w,Get("Stm32BatchModeClear"));
                Check(Count(0)&&Current().VerifiedIoc==baseline&&batches.Count==0,"explicit clear removes queue without modifying confirmed project");
                Resource("USART1");Choose("USART1","Synchronous");
                Resource("USART2");Choose("USART2","Asynchronous");
                Click(w,Get("Stm32BatchModeToggle"));
                Check(((CheckBox)Get("Stm32BatchModeToggle")).IsChecked==true&&Count(2),"turning batch off cannot discard pending requests");

                foreach(var (label,expected) in new[]{("保存","保存"),("新建","切换工程"),("打开","切换工程"),("撤销","撤销"),("重做","重做"),("生成","生成"),
                    ("导出 IOC","导出"),("校验","校验"),("时钟配置","切换工作区"),("AI自动配置","AI")})
                {
                    ClickButton(w,label);
                    Check(Count(2)&&Notice().Contains(expected)&&Current().VerifiedIoc==baseline,
                        label+" cannot silently omit or lose the pending queue");
                }
                Check(!File.Exists(file),"save actually did not write a file before applying batch");
                var closingType=typeof(WindowClosingEventArgs);
                var ctor=closingType.GetConstructors(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance).First();
                var args=ctor.GetParameters().Select(p=>p.ParameterType.IsValueType?Activator.CreateInstance(p.ParameterType):null).ToArray();
                var closing=(WindowClosingEventArgs)ctor.Invoke(args);
                type.GetMethod("OnClosingAsync",flags)!.Invoke(owner,new object?[]{owner,closing});
                Check(closing.Cancel&&Notice().Contains("关闭")&&Count(2),"real close handler refuses to lose pending queue even when project itself is clean");
                Resource("RCC");
                Check(Find(w,"Stm32ResourceMode-RCC") is null&&Fields(w).OfType<TextBlock>().Any(t=>t.Text?.Contains("系统模式不加入批量")==true),
                    "system modes remain separate from batch and explain the pending queue guard");
                Resource("USART1");Click(w,Get("Stm32ResourceDisable-USART1"));
                Check(Count(2)&&singles.Count==0&&Notice().Contains("禁用"),"disable is not silently queued or run before the pending batch");

                Click(w,Get("Stm32BatchModeApply"));
                Wait(()=>batches.Count==1,"batch starts one official mode transaction");
                Check(batches[0].Length==2&&batches[0].Select(x=>x.Instance).ToHashSet().SetEquals(["USART1","USART2"])&&!Idle()&&
                    !Get("Stm32BatchModeApply").IsEffectivelyEnabled&&Button(w,"取消操作") is {IsEffectivelyVisible:true,IsEffectivelyEnabled:true}&&
                    Get("stm32-pin-viewport").IsEffectivelyEnabled&&!Assigned("PB6","USART2_TX"),
                    "exactly one backend call for two requests; edits locked, camera/cancel usable, no fake pinout");
                pending!.SetResult(new(false,null,"fixture",["PB6 引脚冲突"]));
                Wait(()=>Idle()&&Notice().Contains("PB6"),"batch conflict reported");
                Check(Count(2)&&Current().VerifiedIoc==baseline&&!Assigned("PA8","USART1_CK")&&!Assigned("PB6","USART2_TX"),
                    "failed batch preserves all pending requests and original entire project");

                Click(w,Get("Stm32BatchModeApply"));
                Wait(()=>batches.Count==2,"retry whole batch after conflict");
                pending!.SetResult(new(true,Verified(Stm32OfficialProjectStore.Clone(batchInput!), "Synchronous",true),"fixture",[]));
                Wait(()=>Idle()&&Count(0),"confirmed batch accepted");
                Check(Assigned("PA8","USART1_CK")&&Assigned("PB6","USART2_TX")&&Assigned("PB7","USART2_RX")&&
                    Find(w,"Stm32ResourcePending-USART1") is null&&Find(w,"Stm32ResourcePending-USART2") is null,
                    "successful verified batch shows real pins and clears pending marks");
                Check(Stm32OfficialPinEditing.Parameter(Current(),"PA0","GPIO_Label")=="USER_LED"&&Stm32OfficialPinEditing.Locked(Current(),"PA0"),
                    "manual pin label and lock preserved through the confirmed batch");
                ClickButton(w,"撤销");
                Check(Current().VerifiedIoc==baseline&&!Assigned("PA8","USART1_CK")&&!Assigned("PB6","USART2_TX")&&Count(0),
                    "a single undo restores all batch changes; failures and draft operations produced no history");
                ClickButton(w,"重做");
                Check(Assigned("PA8","USART1_CK")&&Assigned("PB6","USART2_TX"),"redo restores the whole batch");

                Resource("USART1");Choose("USART1","Asynchronous");
                Click(w,Get("Stm32BatchModeApply"));Wait(()=>batches.Count==3,"second batch starts");
                ClickButton(w,"取消操作");Wait(()=>Idle()&&Notice().Contains("取消"),"cancellation returns to prior confirmed workspace");
                Check(Count(1)&&Assigned("PA8","USART1_CK")&&Assigned("PB6","USART2_TX"),
                    "cancelled batch retains the queued correction without changing confirmed pins");
                Click(w,Get("Stm32BatchModeClear"));Click(w,Get("Stm32BatchModeToggle"));
                Check(((CheckBox)Get("Stm32BatchModeToggle")).IsChecked!=true&&Find(w,"Stm32BatchModeCount") is null,
                    "after explicit clear, switch back to ordinary instant mode");
                Resource("USART1");Choose("USART1","Asynchronous");
                Wait(()=>singles.Count==1&&Idle(),"ordinary mode resumes single official transaction");
                Check(batches.Count==3&&!Assigned("PA8","USART1_CK")&&Assigned("PB6","USART2_TX"),
                    "ordinary mode remains immediate and never enters the queue");
            }
            finally{w.Close();Pump();}
        }
        finally{Directory.Delete(temp,true);}
    }
}
