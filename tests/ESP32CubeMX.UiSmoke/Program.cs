using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    private static Window? currentWindow; private static int checks; private static string phase = "all";
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if(args.Any(a=>a is "--h723-vnext-perf-qa" or "--clock-link-real-qa" or "--auto-peripheral-ui" or "--auto-peripheral-conflict-only"))
                throw new NotSupportedException("Historical live official-engine UI tests retired; run --native-h723-user-path or --native-clock-ui.");
            bool captureOnly = args.Contains("--capture-only", StringComparer.Ordinal);
            string? after(string key) => Array.IndexOf(args, key) is int i && i >= 0 && i + 1 < args.Length ? args[i+1] : null;
            phase = after("--phase") ?? "all"; if(phase is not ("all" or "gestures" or "pins" or "clock")) throw new ArgumentException("Unknown test phase");
            if (args.Contains("--package-layout", StringComparer.Ordinal))
            {
                UiSmokeApp.Start();
                CheckTwoEdgeLayouts();
                Console.WriteLine($"{checks} package-layout checks passed.");
                return 0;
            }
            if(args.Contains("--batch-mode-workflow",StringComparer.Ordinal))
            { CheckSyntheticBatchModeWorkflow();Console.WriteLine($"{checks} batch mode workflow UI checks passed.");return 0; }
            if(args.Contains("--peripheral-workflow-synthetic",StringComparer.Ordinal))
            { CheckSyntheticModeWorkflow(); Console.WriteLine($"{checks} peripheral mode workflow checks passed."); return 0; }
            if(args.Contains("--pin-resource-synthetic",StringComparer.Ordinal))
            { CheckSyntheticPeripheralSelection(); Console.WriteLine($"{checks} synthetic pin-resource UI checks passed."); return 0; }
            if(args.Contains("--hal2-unified-ui"))
            {
                var root=Path.GetFullPath(after("--output")??throw new ArgumentException("Supply --output"));
                var dest=Path.Combine(root,"hal2-ui-"+Guid.NewGuid().ToString("N")[..8]);Directory.CreateDirectory(dest);
                UiSmokeApp.Start();CheckHal2UnifiedUi(dest);Console.WriteLine(checks+" HAL2 unified UI checks passed. "+dest);return 0;
            }
            var install = Stm32OfficialDatabase.DiscoverInstallation();
            if (install is null) { Console.Error.WriteLine("STM32CubeMX database is required; UI tests were not run."); return 2; }
            var output = Path.Combine(Path.GetFullPath(after("--output") ?? Path.GetTempPath()), "stm32-ui-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(output);
            Console.WriteLine("OUTPUT: "+output);
            var db = Stm32OfficialDatabase.Open(install);
            if(args.Contains("--native-generation-ui")){UiSmokeApp.Start();CheckNativeGenerationUi(db,output);Console.WriteLine($"{checks} native generation UI safety checks passed.");return 0;}
            if(args.Contains("--native-adc-simple")){CheckNativeAdcSimple(db);Console.WriteLine($"{checks} native ADC single-channel checks passed.");return 0;}
            if(args.Contains("--native-aux-expanded")){CheckExpandedAux(db);Console.WriteLine($"{checks} expanded native auxiliary checks passed.");return 0;}
            if(args.Contains("--native-aux")){CheckNativeAux(db);Console.WriteLine($"{checks} native auxiliary checks passed.");return 0;}
            UiSmokeApp.Start();
            if(args.Contains("--native-h723-user-path")){CheckNativeH723UserPath(db,output);Console.WriteLine($"{checks} H723 native user path checks passed.");return 0;}
            if(args.Contains("--assignment-readback-ui")){CheckAssignmentReadback(db,output);Console.WriteLine($"{checks} assignment readback UI checks passed.");return 0;}
            if(args.Contains("--stable-brand-update")){CheckStableBrandAndUpdates(db,output);Console.WriteLine($"{checks} stable brand and update UI checks passed.");return 0;}
            if(args.Contains("--chinese-pin-ui")){CheckChinesePinAndParameters(db,output);Console.WriteLine($"{checks} Chinese pin UI checks passed.");return 0;}
            if(args.Contains("--native-nvic-ui")){CheckNativeNvicUi(db,output);Console.WriteLine($"{checks} native NVIC/system UI checks passed.");return 0;}
            if(args.Contains("--native-adc-ui")){CheckNativeAdcUi(db,output);Console.WriteLine($"{checks} native ADC UI checks passed.");return 0;}
            if(args.Contains("--native-dma-ui")){CheckNativeDmaUi(db,output);Console.WriteLine($"{checks} native DMA UI checks passed.");return 0;}
            if(args.Contains("--peripheral-sheet")) { CheckPeripheralSheet(db,output);Console.WriteLine($"{checks} peripheral configuration UI checks passed.");return 0; }
            if(args.Contains("--native-clock-ui")){ CheckNativeClockUi(db,output);Console.WriteLine($"{checks} native clock UI checks passed.");return 0; }
            if(args.Contains("--clock-snapshot-workflow"))
            {
                CheckOfficialClockSnapshotWorkflow(db,after("--clock-reference-dir")??throw new ArgumentException("A folder containing real H743 CLI IOC snapshots is required."));
                Console.WriteLine($"{checks} official clock snapshot UI checks passed.");return 0;
            }
            if(args.Contains("--system-core-panels")){CheckSystemCorePanels(db);Console.WriteLine($"{checks} system core panel checks passed.");return 0;}
            if(args.Contains("--auto-peripheral-ui")){CheckAutoPeripheralUi(db,output);CheckBlockedPeripheralUi(db,output);Console.WriteLine($"{checks} auto peripheral UI checks passed.");return 0;}
            if(args.Contains("--auto-peripheral-conflict-only")){CheckBlockedPeripheralUi(db,output);Console.WriteLine($"{checks} auto peripheral conflict UI checks passed.");return 0;}
            if(args.Contains("--clock-link-real-qa")) { CheckH7ClockLinkUi(db,output,after("--seed")); Console.WriteLine($"{checks} real linked clock UI checks.");return 0;}
            if(args.Contains("--h723-vnext-perf-qa")) { CheckH723NewPerf(db,output); Console.WriteLine($"{checks} H723 new real timing checks.");return 0;}
            if (!captureOnly && phase == "all") CheckTwoEdgeLayouts();
            if(args.Contains("--trustzone",StringComparer.Ordinal)){CheckTrustZoneWindows(db,output);CheckNonBinaryContext(db,output);Console.WriteLine($"{checks} TrustZone UI checks passed. {output}");return 0;}
            var models = after("--devices")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? ["STM32F407VGTx", "STM32H743VIHx", "STM32G474RETx", "STM32F103C8Tx"];
            foreach (var model in models)
            {
                var entry = db.Entries.First(e => e.ReferenceName.Equals(model, StringComparison.OrdinalIgnoreCase));
                var device = db.LoadDevice(entry);
                var project = Stm32OfficialProjectStore.Create(entry);
                project.Name = "UiSmoke_"+model;
                string path = Path.Combine(output, model+".stmx");
                Stm32OfficialProjectStore.Save(project,path);
                var wt = typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow", throwOnError:true)!;
                var w = (Window)Activator.CreateInstance(wt, db, path)!;
                currentWindow=w; w.Width=1500; w.Height=930;
                w.Show();
                Wait(() => w.Title?.Contains(project.Name)==true && Button(w,"时钟配置") is {IsEffectivelyEnabled:true} && Fields(w).OfType<TextBlock>().Any(t=> t.Text?.Contains("校验通过")==true), model+" official .stmx load and validation",TimeSpan.FromSeconds(120));
                Check(w.Title!.Contains(project.Name), model+": real official window loaded the selected device");
                Shot(w,Path.Combine(output,model+"-pins.png"));
                if(!captureOnly && phase is not "clock") CheckPins(w,device,path);
                if(!captureOnly && (phase is "all" or "pins")) CheckPeripheralSelection(w,device);
                ClickButton(w,"时钟配置");
                Shot(w,Path.Combine(output,model+"-clock.png"));
                if(!captureOnly && phase is "all" or "clock") CheckClock(w,db.LoadClock(device),path);
                ClickButton(w,"保存");
                if(!captureOnly && phase!="gestures")
                {
                    ClickButton(w,"校验");
                    Wait(()=>Button(w,"时钟配置") is { IsEffectivelyEnabled:true } && Fields(w).OfType<TextBlock>().Any(t=>t.Text?.Contains("校验通过")==true),model+" official validation after UI edits",TimeSpan.FromSeconds(120));
                    ClickButton(w,"保存");
                    var checkedProject=Stm32OfficialProjectStore.Load(path);
                    var actual=Stm32IocDocument.Parse(checkedProject.VerifiedIoc);
                    if(phase is "all" or "clock")
                    {
                        var val=actual.GetValueOrDefault("RCC.HSE_VALUE")??actual.GetValueOrDefault("RCC.HSE_VALUE.Ext");
                        Check(val is "12000000" or "16000000",model+": official CubeMX returned HSE frequency edited on the diagram ("+val+" Hz)");
                    }
                    if(phase is "all" or "pins")
                    {
                        var chosen=actual.FirstOrDefault(k=>k.Value=="UI_TEST_LED"&&k.Key.EndsWith(".GPIO_Label",StringComparison.Ordinal)).Key;
                        Check(chosen is not null&&actual.GetValueOrDefault(chosen[..^".GPIO_Label".Length]+".Signal")=="GPIO_Output" &&
                            actual.GetValueOrDefault(chosen)=="UI_TEST_LED",model+": official IOC retained user pin and label after automatic clock transaction");
                    }
                }
                w.Close();
                Pump();
            }
            Console.WriteLine($"{checks} UI checks passed. {output}");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e);return 1; }
    }

    private static Control[] Fields(Window w)=>w.GetVisualDescendants().OfType<Control>().ToArray();
    private static Button? Button(Window w,string text)=>Fields(w).OfType<Button>().FirstOrDefault(b=>Equals(b.Content,text));
    private static Control? Find(Window w,string id)=>Fields(w).FirstOrDefault(c=>c.IsEffectivelyVisible && AutomationProperties.GetAutomationId(c)==id);
    private static void Check(bool value,string message){if(!value)throw new InvalidOperationException("FAIL: "+message);checks++;Console.WriteLine("PASS: "+message);}
    private static void Wait(Func<bool> ready,string goal,TimeSpan? timeout=null)
    {
        var sw=Stopwatch.StartNew();
        while(!ready())
        {
            Pump();
            var failure=currentWindow?.OwnedWindows.OfType<Window>().FirstOrDefault(t=>t.Title?.Contains("失败")==true||t.Title?.Contains("异常")==true);
            if(failure!=null)
            {
                var text=string.Join(" | ",Fields(failure).OfType<TextBlock>().Select(t=>t.Text).Where(t=>!string.IsNullOrWhiteSpace(t))).Trim();
                throw new InvalidOperationException(goal+": "+failure.Title+": "+(text.Length>1000?text[..1000]:text));
            }
            if(sw.Elapsed>(timeout??TimeSpan.FromSeconds(8)))throw new TimeoutException(goal+(currentWindow==null?"":": "+string.Join(" | ",Fields(currentWindow).OfType<TextBlock>().Select(t=>t.Text).Where(t=>!string.IsNullOrWhiteSpace(t)).TakeLast(4))));
            Thread.Sleep(12);
        }
        Pump();
    }
    private static void Pump(){Dispatcher.UIThread.RunJobs();AvaloniaHeadlessPlatform.ForceRenderTimerTick();Dispatcher.UIThread.RunJobs();}
    private static Point Center(Window w,Control c)
    {
        c.BringIntoView();Pump();
        return c.TranslatePoint(new Point(c.Bounds.Width/2,c.Bounds.Height/2),w)??throw new InvalidOperationException("control not attached");
    }
    private static void Click(Window w,Control c)
    {
        var p=Center(w,c);
        w.MouseMove(p);w.MouseDown(p,MouseButton.Left);w.MouseUp(p,MouseButton.Left);
        Pump();
    }
    private static void ClickButton(Window w,string text)
    {
        var b=Button(w,text)??throw new InvalidOperationException("missing button "+text);
        Click(w,b);
    }
    private static void Shot(Window w,string path)
    {
        Pump();
        using var bitmap=w.CaptureRenderedFrame()??throw new InvalidOperationException("no rendered frame");
        if(bitmap.PixelSize.Width<900||bitmap.PixelSize.Height<600)throw new InvalidOperationException("unexpected frame size");
        bitmap.Save(path);
    }
    private static partial void CheckPins(Window w, Stm32OfficialDevice device,string projectPath);
    private static partial void CheckClock(Window w, Stm32OfficialClockGraph graph,string projectPath);
}
