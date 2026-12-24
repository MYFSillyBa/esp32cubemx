using System.Reflection;
using Path = System.IO.Path;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Controls.Shapes;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    // Optional UI integration test: takes the unmodified real IOC snapshots from the official
    // H743 CLI benchmark as inputs. No vendor files are copied into the source repository.
    // Only the Core transaction response is injected; all UI input/rendering is the production path.
    private static void CheckOfficialClockSnapshotWorkflow(Stm32OfficialDatabase db,string referenceDir)
    {
        string ReadIoc(string name)=>File.ReadAllText(Path.Combine(referenceDir,name+".ioc"));
        var before=ReadIoc("11-apb2div4");
        var after=ReadIoc("13-frac4096");
        var dividerBefore=ReadIoc("10-apb1div2");
        var muxBefore=ReadIoc("07-pllr8");
        var muxAfter=ReadIoc("08-sysclk-pll");
        var hclkBefore=ReadIoc("09-hpre2");
        var entry=db.Entries.First(e=>e.ReferenceName=="STM32H743VIHx");
        var dev=db.LoadDevice(entry);var graph=db.LoadClock(dev);
        foreach(var snapshot in new[]{before,after,dividerBefore,muxBefore,muxAfter,hclkBefore})
            if(!Stm32IocDocument.MatchesReference(Stm32IocDocument.Parse(snapshot),entry.ReferenceName))
                throw new InvalidDataException("Fixture does not identify the actual H743 device.");
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        var owner=(Window)Activator.CreateInstance(type,db,null)!;
        var shell=owner.Content;owner.Content=null;
        var w=new Window{Width=1400,Height=780,Content=shell};
        Stm32OfficialProject Project(string ioc)
        {
            var p=Stm32OfficialProjectStore.Create(entry);
            return Verified(p,ioc);
        }
        Stm32OfficialProject Verified(Stm32OfficialProject p,string ioc)
        {
            p.InitialIoc=p.VerifiedIoc=ioc;p.Actions.Clear();
            p.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(p);return p;
        }
        Stm32OfficialProject Current()=>(Stm32OfficialProject)type.GetField("project",flags)!.GetValue(owner)!;
        void Mount(string ioc)
        {
            type.GetField("device",flags)!.SetValue(owner,dev);
            type.GetField("project",flags)!.SetValue(owner,Project(ioc));
            type.GetField("activePage",flags)!.SetValue(owner,"clock");
            type.GetMethod("RefreshWorkspace",flags)!.Invoke(owner,null);Pump();
        }
        var requests=new List<Stm32OfficialAction>();Stm32OfficialProject? input=null;
        TaskCompletionSource<Stm32ClockChange>? pending=null;
        Func<Stm32OfficialProject,Stm32OfficialAction,Action<string>?,CancellationToken,Task<Stm32ClockChange>> mock=(p,action,_,token)=>
        {
            requests.Add(action);input=p;
            pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
            return pending.Task.WaitAsync(token);
        };
        type.GetField("_clockChangeOverride",flags)!.SetValue(owner,mock);
        Mount(before);w.Show();Pump();
        string Id(string key)=>"stm32-clock-"+key;
        TextBox Value(string node)=>Find(w,Id(node)) as TextBox??throw new InvalidOperationException("missing clock node "+node);
        ScrollViewer Scroller()=>(ScrollViewer)Find(w,"stm32-clock-scroll")!;
        string Note()=>(Find(w,"stm32-clock-transaction-note") as TextBlock)?.Text??"";
        bool Idle()=>Button(w,"时钟配置") is {IsEffectivelyEnabled:true};
        void Finish(string ioc)
        {
            var verified=Verified(Stm32OfficialProjectStore.Clone(input!),ioc);
            pending!.SetResult(new(true,verified,"real official snapshot fixture",[]));
            Wait(()=>Idle()&&Note().Contains("重新绑定"),"whole official snapshot accepted");
        }
        void Type(TextBox box,string text,bool click=true)
        {
            if(click)Click(w,box);
            w.KeyPressQwerty(PhysicalKey.A,RawInputModifiers.Control);w.KeyReleaseQwerty(PhysicalKey.A,RawInputModifiers.Control);
            w.KeyTextInput(text);w.KeyPressQwerty(PhysicalKey.Enter,RawInputModifiers.None);w.KeyReleaseQwerty(PhysicalKey.Enter,RawInputModifiers.None);Pump();
        }
        void AssertOutputs(string expectedSys,string expectedHclk,string expectedApb1,string expectedApb2,
            string expectedTim,string expectedQ,string expectedR)
        {
            Check(Value("SysCLKOutput").Text==expectedSys&&Value("AHBOutput").Text==expectedHclk,"SYSCLK and HCLK display same new official result");
            Check(Value("APB1Output").Text==expectedApb1&&Value("APB2Output").Text==expectedApb2,"both APB derivatives display actual fractional MHz");
            Check(Value("Tim1Output").Text==expectedTim&&Value("DIVQ1output").Text==expectedQ&&Value("DIVR1output").Text==expectedR,
                "timer and multiple PLL outputs update together");
            Check(Value("RTCOutput").Text=="32","unrelated RTC still displays 32 kHz, not MHz");
        }
        try
        {
            AssertOutputs("200","100","50","25","100","100","50");
            var edit=Value("PLLFRACN");
            Check(edit.Text=="0"&&!edit.IsReadOnly,"official fractional PLL editor is available before change");
            // Esc is local only and preserves focus: a subsequent edit can be committed immediately.
            Click(w,edit);w.KeyTextInput("11");w.KeyPressQwerty(PhysicalKey.Escape,RawInputModifiers.None);
            w.KeyReleaseQwerty(PhysicalKey.Escape,RawInputModifiers.None);Pump();
            Check(edit.IsFocused&&edit.Text=="0"&&requests.Count==0,"Escape restores original value without official invocation");
            var oldOffset=Scroller().Offset;
            Type(edit,"4096",false);
            Wait(()=>requests.Count==1,"numeric Enter immediately starts official clock calculation");
            Check(requests[0].Kind==Stm32OfficialActionKind.Clock&&requests[0].Target=="PLLFRACN"&&requests[0].Extra=="4096",
                "fractional input submits exact raw RCC parameter instead of a guessed frequency");
            Check(!Idle()&&Button(w,"取消操作") is {IsEffectivelyVisible:true,IsEffectivelyEnabled:true}&&
                  Scroller().IsEffectivelyEnabled&&!edit.IsEffectivelyEnabled&&Note().Contains("正在")&&Value("AHBOutput").Text=="100",
                "pending transaction locks edits, permits scrolling/readback, and keeps old confirmed values");
            Finish(after);
            AssertOutputs("202","101","50.5","25.25","101","101","50.5");
            var saved=Current();
            var fields=Stm32ClockReadback.Fields(saved.VerifiedIoc);
            Check(saved.VerifiedFingerprint==Stm32OfficialProjectStore.Fingerprint(saved)&&
                  Stm32ClockReadback.Raw(fields,"VCO1OutputFreq_Value")=="404000000"&&Stm32ClockReadback.Raw(fields,"DIVP1Freq_Value")=="202000000",
                  "the project commits complete validated IOC including PLL wires without their own rendered box");
            var rebuilt=Value("PLLFRACN");
            Check(rebuilt.Text=="4096"&&rebuilt.IsFocused,"focus restored after Enter and official refresh");
            Check((Scroller().Offset-oldOffset).Length<1.1,"scroll position preserved across full tree redraw");

            Type(rebuilt,"999999",false);
            Check(requests.Count==1&&rebuilt.Text=="4096"&&Note().Contains("范围"),"illegal raw input rejected locally with range explanation");
            Type(rebuilt,"0",false);
            Wait(()=>requests.Count==2,"direct second edit after refresh");
            pending!.SetResult(new(false,null,"official conflict fixture",["PLL 与当前时钟源冲突"]));
            Wait(()=>Idle()&&Note().Contains("冲突"),"failed readback becomes visible");
            Check(Value("PLLFRACN").Text=="4096"&&Value("AHBOutput").Text=="101"&&Current().VerifiedIoc==after,
                "failure rolls back all control values and retains the original verified IOC");
            ClickButton(w,"撤销");
            Check(Value("PLLFRACN").Text=="0"&&Value("AHBOutput").Text=="100"&&Current().VerifiedIoc==before,
                "one undo restores the full prior clock tree; rejected edits created no undo item");
            ClickButton(w,"重做");
            Check(Value("PLLFRACN").Text=="4096"&&Value("APB2Output").Text=="25.25","redo restores the complete successful readback");
            Type(Value("PLLFRACN"),"0");Wait(()=>requests.Count==3,"next legal edit");
            ClickButton(w,"取消操作");
            Wait(()=>Idle()&&Note().Contains("取消"),"cancelled transaction returns to confirmed workspace");
            Check(Current().VerifiedIoc==after&&Value("AHBOutput").Text=="101","cancellation leaves complete official snapshot unchanged");

            Mount(dividerBefore);
            var div=(Button)(Find(w,Id("D2PPRE2"))??throw new InvalidOperationException("missing APB2 divider"));
            Click(w,div);
            var menu=div.ContextMenu!;
            Wait(()=>menu.IsOpen,"actual APB2 enum popup opened");
            var option=menu.Items.OfType<MenuItem>().First(m=>AutomationProperties.GetAutomationId(m)==Id("D2PPRE2")+"-choice-RCC_APB2_DIV4");
            var popup=TopLevel.GetTopLevel(option)!;
            var point=option.TranslatePoint(new Point(option.Bounds.Width/2,option.Bounds.Height/2),popup)!.Value;
            popup.MouseMove(point);popup.MouseDown(point,MouseButton.Left);popup.MouseUp(point,MouseButton.Left);Pump();
            Wait(()=>requests.Count==4,"APB2 divider selection starts calculation immediately");
            Check(requests[^1].Extra=="RCC_APB2_DIV4"||requests[^1].Value=="RCC_APB2_DIV4","enum selection uses the official divisor raw choice");
            Finish(before);
            Check(Value("APB2Output").Text=="25"&&Value("APB1Output").Text=="50"&&Value("AHBOutput").Text=="100",
                "divider updates only the actual affected bus while keeping unrelated buses");

            Mount(muxBefore);
            var mux=graph.Nodes.First(n=>n.Parameter.Split(',').Any(s=>s.Trim()=="SYSCLKSource")&&n.Kind.Equals("multiplexor",StringComparison.OrdinalIgnoreCase));
            var pll=mux.Inputs.First(i=>i.RefValue.Equals("RCC_SYSCLKSOURCE_PLLCLK",StringComparison.OrdinalIgnoreCase));
            var sourceButton=(Button)(Find(w,Id(mux.Id)+"-"+pll.Signal)??throw new InvalidOperationException("missing PLL source"));
            Click(w,sourceButton);Wait(()=>requests.Count==5,"clock source mux click starts automatic transaction");
            Check(requests[^1].Extra=="RCC_SYSCLKSOURCE_PLLCLK","source mux selection submits the official PLL mapping");
            Finish(muxAfter);
            Check(Value("SysCLKOutput").Text=="200"&&Value("AHBOutput").Text=="200"&&Value("APB1Output").Text=="200"&&Value("APB2Output").Text=="200",
                "mux source change refreshes system and all dependent buses");
            var chosen=(Button)Find(w,Id(mux.Id)+"-"+pll.Signal)!;
            Check(chosen.Content is Ellipse {Fill:ISolidColorBrush fill}&&fill.Color==Color.Parse("#233749"),
                "selected mux ring now reflects the verified RCC source instead of the request");

            // Output target entry uses upstream official solving, not assigning the derived raw field.
            Mount(hclkBefore);
            var target=Value("AHBOutput");
            Check(!target.IsReadOnly&&target.Text=="100","HCLK output remains an editable frequency target");
            Type(target,"0");
            Check(requests.Count==5&&target.Text=="100"&&Note().Contains("范围"),"zero output target is rejected without consuming future edits");
            Type(target,"200",false);
            Wait(()=>requests.Count==6,"output target Enter begins official solver");
            Check(requests[^1].Target=="hclk"&&requests[^1].Name=="HCLKFreq_Value"&&requests[^1].Value=="200"&&requests[^1].Extra=="200000000",
                "HCLK target uses the documented frequency command in MHz and checks raw Hz");
            Finish(muxAfter);
            Check(Value("AHBOutput").Text=="200"&&Value("APB1Output").Text=="200"&&Value("Tim1Output").Text=="200",
                "successful output target rebinds downstream buses and timer without direct derived-value writes");

            // Remove one derived entry deliberately, retaining all independent real fixture values:
            // the editor must not invent the absent clock from an XML default.
            var incomplete=System.Text.RegularExpressions.Regex.Replace(before,@"(?m)^RCC\.DIVQ1Freq_Value(?:\.Ext)?=[^\r\n]*(?:\r?\n|$)","");
            Mount(incomplete);
            Check(Value("DIVQ1output").Text=="—"&&Value("AHBOutput").Text=="100",
                "a genuinely absent derived field is shown as unavailable, never substituted by an XML template default");
        }
        finally {w.Close();Pump();}
    }
}
