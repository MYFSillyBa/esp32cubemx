using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.UiSmoke;

internal static partial class Program
{
    // Real production controls + the installed device-specific mode trees. The accepted
    // mock snapshot is only a UI test seam; real mode commands/reload are tested separately.
    private static void CheckSystemCorePanels(Stm32OfficialDatabase db)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(ESP32CubeMX.Desktop.App).Assembly.GetType("ESP32CubeMX.Desktop.Stm32OfficialWindow",true)!;
        foreach(var model in new[]{"STM32F407VGTx","STM32H743VIHx","STM32F103C8Tx","STM32G474RETx"})
        {
            var entry=db.Entries.First(e=>e.ReferenceName==model);
            var dev=db.LoadDevice(entry);var project=Stm32OfficialProjectStore.Create(entry);
            string raw=$"Mcu.UserName={model}\nMcu.PinsNb=0\nRCC.HSEState.Ext=RCC_HSE_OFF\nRCC.LSEState.Ext=RCC_LSE_OFF\nRCC.HSE_Timout=100\n";
            project.InitialIoc=project.VerifiedIoc=raw;
            project.ConfirmedPeripheralModes["RCC"]=[];
            project.ConfirmedPeripheralModes["SYS"]=["SysTick"];
            project.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(project);
            var owner=(Window)Activator.CreateInstance(type,db,null)!;var shell=owner.Content;owner.Content=null;
            type.GetField("device",flags)!.SetValue(owner,dev);type.GetField("project",flags)!.SetValue(owner,project);
            type.GetMethod("RefreshWorkspace",flags)!.Invoke(owner,null);
            var w=new Window{Width=1600,Height=920,Content=shell};w.Show();Pump();
            void SelectSystem(string ip)
            {
                ((TextBox)Find(w,"Stm32ResourceSearch")!).Text=ip;Pump();
                Click(w,Find(w,"Stm32Resource-"+ip)??throw new InvalidOperationException("missing "+ip));
            }
            string Caption(object? item)=>item?.ToString()??"";
            try
            {
                SelectSystem("RCC");
                var hse=(ComboBox)(Find(w,"Stm32SystemGroup-RCC-OSC")??throw new InvalidOperationException(model+": missing HSE"));
                var lse=(ComboBox)(Find(w,"Stm32SystemGroup-RCC-OSC32")??throw new InvalidOperationException(model+": missing LSE"));
                Check(hse.Items.OfType<object>().Any(o=>Caption(o).Contains("Crystal"))&&
                    hse.Items.OfType<object>().Any(o=>Caption(o).Contains("BYPASS"))&&
                    lse.Items.OfType<object>().Any(o=>Caption(o).Contains("Crystal")),
                    model+": separate HSE/LSE groups use real official labels");
                Check(Find(w,"Stm32PeripheralMode") is null&&Find(w,"Stm32ResourceMode-RCC") is null,
                    model+": System Core no longer flattens all RCC options into one generic mode list");
                if(db.LoadProfile(dev.Peripherals.First(p=>p.Instance=="RCC")).Parameters.Any(p=>p.Name=="HSE_Timout"&&p.Visible))
                    Check(Find(w,"Stm32SystemParameter-RCC-HSE_Timout") is TextBox,
                        model+": official startup timeout is a directly visible configuration field");
                if(model=="STM32F407VGTx")
                {
                    var requests=new List<(string group,string? name)>();
                    TaskCompletionSource<Stm32PeripheralModeChange>? pending=null;
                    Stm32OfficialProject? source=null;
                    Func<Stm32OfficialProject,string,string,string?,string?,Action<string>?,CancellationToken,Task<Stm32PeripheralModeChange>> mock=
                        (p,ip,g,m,opt,progress,token)=>{source=p;requests.Add((g,m));pending=new(TaskCreationOptions.RunContinuationsAsynchronously);return pending.Task.WaitAsync(token);};
                    type.GetField("_systemModeChangeOverride",flags)!.SetValue(owner,mock);
                    void Submit(string group,string caption)
                    {
                        var c=(ComboBox)Find(w,"Stm32SystemGroup-RCC-"+group)!;
                        c.SelectedItem=c.Items.OfType<object>().First(x=>Caption(x).Contains(caption,StringComparison.OrdinalIgnoreCase));Pump();
                        Wait(()=>pending is {Task.IsCompleted:false},"system group transaction starts");
                    }
                    void Confirm(params string[] modes)
                    {
                        var p=Stm32OfficialProjectStore.Clone(source!);p.ConfirmedPeripheralModes["RCC"]=modes;
                        p.InitialIoc=p.VerifiedIoc=raw.Replace("RCC_HSE_OFF",modes.Contains("HSE-External-Oscillator")?"RCC_HSE_ON":"RCC_HSE_OFF")
                            .Replace("RCC_LSE_OFF",modes.Contains("LSE-External-Oscillator")?"RCC_LSE_ON":"RCC_LSE_OFF");
                        p.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(p);
                        pending!.SetResult(new(true,p,"fixture",[]));
                        Wait(()=>Button(w,"时钟配置") is {IsEffectivelyEnabled:true},"group result returns");
                    }
                    Submit("OSC","Crystal");Check(requests.Last()==("OSC","HSE-External-Oscillator"),"RCC HSE selects its own group");
                    Confirm("HSE-External-Oscillator");
                    Submit("OSC32","Crystal");Check(requests.Last()==("OSC32","LSE-External-Oscillator"),"RCC LSE separately selects its own group");
                    Confirm("HSE-External-Oscillator","LSE-External-Oscillator");
                    Submit("OSC","Disable");Check(requests.Last()==("OSC",null),"RCC HSE disable is scoped, not entire RCC");
                    Confirm("LSE-External-Oscillator");
                    Check(Caption(((ComboBox)Find(w,"Stm32SystemGroup-RCC-OSC")!).SelectedItem).Contains("Disable")&&
                          Caption(((ComboBox)Find(w,"Stm32SystemGroup-RCC-OSC32")!).SelectedItem).Contains("Crystal"),
                          "HSE disable redraws its own state and preserves LSE");
                }
                SelectSystem("SYS");
                var timebase=(ComboBox)(Find(w,"Stm32SystemGroup-SYS-TimeBase")??throw new InvalidOperationException(model+": missing SYS timebase"));
                Check(timebase.Items.OfType<object>().Any(x=>Caption(x).Contains("SysTick"))&&
                    !timebase.Items.OfType<object>().Any(x=>Caption(x).Contains("Disable")),model+": required timebase cannot be disabled");
                Check(timebase.Items.OfType<object>().Select(Caption).Where(t=>System.Text.RegularExpressions.Regex.IsMatch(t,@"^TIM\d+$"))
                    .All(item=>dev.Peripherals.Any(p=>p.Instance==item)),model+": timebase choices fit physical timer instances");
                if(dev.Peripherals.Any(p=>p.Instance=="DEBUG"))
                {
                    SelectSystem("DEBUG");Check(Find(w,"Stm32SystemGroup-DEBUG-Debug") is ComboBox,
                        model+": debug mode belongs to separate official DEBUG instance");
                }
                else if(db.LoadProfile(dev.Peripherals.First(p=>p.Instance=="SYS")).ModeGroups?.Any(g=>g.Name=="Debug")==true)
                    Check(Find(w,"Stm32SystemGroup-SYS-Debug") is ComboBox,model+": debug mode has independent SYS group");
            }
            finally{w.Close();Pump();}
        }
    }
}