using System.Reflection;
using ESP32CubeMX.Core;

internal static class Stm32PeripheralModeTests
{
    private static readonly BindingFlags StaticInternal=BindingFlags.Static|BindingFlags.NonPublic;
    static MethodInfo Helper(string name) => typeof(Stm32OfficialPeripheralEditing).GetMethod(name,StaticInternal)!;

    public static async Task<int> RunAsync(string output,bool official,bool chainOnly=false)
    {
        int checks=0;
        void Check(bool ok,string message)
        { if(!ok)throw new InvalidOperationException("FAIL: "+message);Console.WriteLine("PASS: "+message);++checks; }
        Check(Stm32CubeMxEngine.RenderAction(new(Stm32OfficialActionKind.Mode,"TIM2","PWM Generation1 CH1"))==
            "set mode TIM2 \"PWM Generation1 CH1\"" &&
            Stm32CubeMxEngine.RenderAction(new(Stm32OfficialActionKind.ModeReset,"USART1","Asynchronous"))=="reset mode USART1 Asynchronous" &&
            !Stm32CubeMxEngine.CanAddressModeName("Asynchronous\nexit")&&!Stm32CubeMxEngine.CanAddressModeName("A\"B"),
            "official mode/target syntax quotes spaces safely and rejects control characters/quotes");
        bool Parse(string[] lines,string instance,out IReadOnlyList<string> modes)
        {
            var args=new object?[]{lines,instance,new[]{"Asynchronous","Internal","PWM Generation1 CH1"},null};
            bool ok=(bool)typeof(Stm32CubeMxEngine).GetMethod("TryActiveModeResponse",StaticInternal)!.Invoke(null,args)!;
            modes=(IReadOnlyList<string>)args[3]!;return ok;
        }
        Check(Parse(["get mode active USART1","Mode: active | USART1 | Asynchronous | Mode:Asynchronous","OK"],"USART1",out var active)
              && active.SequenceEqual(["Asynchronous"]),"parse official mode report with exact instance and mode");
        Check(Parse(["get mode active TIM2","Mode: active | TIM2 | Internal | Clock Source:Internal Clock","Mode: active | TIM2 | PWM Generation1 CH1 | Channel1:PWM Generation CH1","OK"],"TIM2",out active)
            && active.SequenceEqual(["Internal","PWM Generation1 CH1"]),"preserve timer modes from independent official groups");
        Check(Parse(["get mode active USART1","OK"],"USART1",out active)&&active.Count==0 &&
              !Parse(["set mode USART1 Asynchronous","OK"],"USART1",out _) &&
              !Parse(["get mode active USART1","Mode: active | USART2 | Asynchronous | Mode:Asynchronous","OK"],"USART1",out _),
            "confirmed empty report is distinct from missing or wrong-instance response");
        var device=new Stm32OfficialDevice(new("fixture","fixture","fixture","fixture","family","line","pkg"),"",
            [new("PA9","1","I/O",[new("USART1_TX","",7),new("GPIO","Output",null)]),
            new("PA10","2","I/O",[new("USART1_RX","",7),new("GPIO","Input",null)]),
            new("PB6","3","I/O",[new("USART1_TX","",7)]),new("PB7","4","I/O",[new("USART1_RX","",7)]),
            new("PA0-WKUP","5","I/O",[new("TIM2_CH1","",1),new("TIM2_ETR","",1)])],[],new Dictionary<string,string>());
        var before="Mcu.PinsNb=3\nMcu.Pin0=PA9\nPA9.Signal=GPIO_Output\nPA9.GPIO_Label=KEEP\nMcu.Pin1=PB6\nPB6.Signal=USART1_TX\nMcu.Pin2=PB7\nPB7.Signal=USART1_RX\n";
        var after="Mcu.PinsNb=1\nMcu.Pin0=PA9\nPA9.Signal=GPIO_Output\nPA9.GPIO_Label=KEEP\n";
        var project=new Stm32OfficialProject{InitialIoc=before,AutomaticPeripheralPins=[new("USART1","PB6","USART1_TX"),new("USART1","PB7","USART1_RX")]};
        Dictionary<string,Stm32PeripheralAutoPin> Auto(Stm32OfficialProject p) =>
            (Dictionary<string,Stm32PeripheralAutoPin>)Helper("ExistingAutoPins").Invoke(null,[p,before])!;
        IReadOnlyList<string> Conflicts(Stm32OfficialProject p,string next)=>
            (IReadOnlyList<string>)Helper("CheckTransition").Invoke(null,[p,device,"USART1",before,next,Auto(p)])!;
        Check(Conflicts(project,after).Count==0,"disable only releases pins assigned by the same accepted mode operation");
        Check(Conflicts(project,after.Replace("GPIO_Output","USART1_TX")).Count>0 &&
            Conflicts(project,after.Replace("KEEP","LOST")).Count>0,"reject overwrite of unrelated GPIO or its label");
        project.PinEditLocks.Add("PB6");
        Check(Conflicts(project,after).Any(e=>e.Contains("PB6")),"locked formerly automatic pin cannot be removed");
        project.PinEditLocks.Clear();project.Actions.Add(new(Stm32OfficialActionKind.Pin,"PB7","USART1_RX"));
        Check(Conflicts(project,after).Any(e=>e.Contains("PB7")),"explicit renewed pin choice is no longer disposable");
        project.Actions.Clear();
        var track=(List<Stm32PeripheralAutoPin>)Helper("TrackTransition").Invoke(null,[device,"USART1",after,before,Auto(project)])!;
        Check(track.Count==2 && track.All(x=>x.Instance=="USART1"),"track only newly allocated target peripheral pins");
        project.VerifiedIoc=before;project.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(project);
        project.ConfirmedPeripheralModes["USART1"]=["Asynchronous"];
        Check(Stm32OfficialPeripheralEditing.ActiveModes(project,"USART1").SequenceEqual(["Asynchronous"]),
            "current official mode query is visible");
        project.Actions.Add(new(Stm32OfficialActionKind.Pin,"PB6",""));
        Check(Stm32OfficialPeripheralEditing.ActiveModes(project,"USART1").Count==0,"pending edit cannot reuse stale active-mode cache");
        var virtualBefore=before.Replace("Mcu.PinsNb=3","Mcu.PinsNb=4")+"Mcu.Pin3=VP_TIM2_VS_ClockSourceINT\nVP_TIM2_VS_ClockSourceINT.Signal=TIM2_VS_ClockSourceINT\n";
        var virtualLoss=(IReadOnlyList<string>)Helper("CheckTransition").Invoke(null,[project,device,"USART1",virtualBefore,after,Auto(project)])!;
        Check(virtualLoss.Any(e=>e.Contains("VP_TIM2_VS_ClockSourceINT")),"mode changes cannot silently remove another peripheral virtual clock pin");
        var shared=after.Replace("Mcu.PinsNb=1","Mcu.PinsNb=2")+"Mcu.Pin1=PA0-WKUP\nPA0-WKUP.Signal=S_TIM2_CH1_ETR\nSH.S_TIM2_CH1_ETR.0=TIM2_CH1,PWM Generation1 CH1\nSH.S_TIM2_CH1_ETR.ConfNb=1\nSH.S_TIM2_CH1_ETR.1=WRONG,stale\n";
        var sharedConflicts=(IReadOnlyList<string>)Helper("CheckTransition").Invoke(null,[project,device,"TIM2",after,shared,new Dictionary<string,Stm32PeripheralAutoPin>()])!;
        Check(sharedConflicts.Count==0 && Stm32OfficialPeripheralEditing.ActiveModes(new Stm32OfficialProject{InitialIoc=shared},"TIM2").SequenceEqual(["PWM Generation1 CH1"]),
            "official timer shared-signal record distinguishes signal and mode columns and ignores stale tail");
        var sharedSwitch=shared.Replace("TIM2_CH1,PWM Generation1 CH1","TIM2_ETR,Trigger");
        Check(((IReadOnlyList<string>)Helper("CheckTransition").Invoke(null,[project,device,"USART1",shared,sharedSwitch,new Dictionary<string,Stm32PeripheralAutoPin>()])!).Any(e=>e.Contains("PA0-WKUP")),
            "a retained shared-group name cannot hide overwriting its previously chosen concrete signal");
        if(!official)return checks;
        var root=Stm32OfficialDatabase.DiscoverInstallation()??throw new InvalidOperationException("STM32CubeMX is required.");
        var db=Stm32OfficialDatabase.Open(root);var engine=new Stm32CubeMxEngine(db);
        var sample=Stm32OfficialProjectStore.Create(db.Entries.Single(e=>e.Id=="STM32F407VGTx"));
        sample.Actions.AddRange([new(Stm32OfficialActionKind.Pin,"PA9","GPIO_Output"),new(Stm32OfficialActionKind.GpioParameter,"PA9","GPIO_Label","KEEP"),
            new(Stm32OfficialActionKind.Pin,"PA10","GPIO_Input")]);Stm32OfficialPinEditing.SetLocked(sample,"PA9",true);
        string fingerprint=Stm32OfficialProjectStore.Fingerprint(sample);
        var internalClock=await engine.ChangePeripheralModeAsync(sample,"TIM2","Internal");
        File.WriteAllText(Path.Combine(output,"tim2-internal.log"),internalClock.Log);
        if(!internalClock.Succeeded)throw new InvalidOperationException("TIM2: "+string.Join("; ",internalClock.Errors));
        Check(Stm32OfficialPeripheralEditing.ActiveModes(internalClock.Project!,"TIM2").Contains("Internal"),
            "real internal timer mode with no physical pin is confirmed");
        var enabled=await engine.ChangePeripheralModeAsync(internalClock.Project!,"USART1","Asynchronous");
        File.WriteAllText(Path.Combine(output,"enable-usart.log"),enabled.Log);
        if(!enabled.Succeeded)throw new InvalidOperationException("Enable: "+string.Join("; ",enabled.Errors));
        var p=enabled.Project!;
        var pins=Stm32OfficialPinEditing.Assignments(p);
        File.WriteAllText(Path.Combine(output,"enabled.ioc"),p.VerifiedIoc);
        Check(pins["PB6"]=="USART1_TX"&&pins["PB7"]=="USART1_RX"&&pins["PA9"]=="GPIO_Output"&&pins["PA10"]=="GPIO_Input"&&
            Stm32OfficialPinEditing.Labels(p)["PA9"]=="KEEP"&&Stm32OfficialPinEditing.Locked(p,"PA9")&&
            p.AutomaticPeripheralPins.Count==2&&p.Actions.Count==0&&Stm32OfficialProjectStore.Fingerprint(sample)==fingerprint,
            "real F407 activates USART1 on available alternate pins while manual GPIO/lock/label survive");
        Check(Stm32OfficialPeripheralEditing.ActiveModes(p,"USART1").Contains("Asynchronous"),"real official active mode confirmed after operation");
        Check(Stm32OfficialPeripheralEditing.ActiveModes(p,"TIM2").Contains("Internal"),
            "second official transaction retains confirmed pinless timer mode");
        var saved=Path.Combine(output,"accepted-mode.stmx");Stm32OfficialProjectStore.Save(p,saved);p=Stm32OfficialProjectStore.Load(saved);
        Check(Stm32OfficialPinEditing.Assignments(p)["PB6"]=="USART1_TX"&&p.AutomaticPeripheralPins.Count==2&&
            Stm32OfficialPeripheralEditing.ActiveModes(p,"USART1").Contains("Asynchronous"),"accepted automatic pins and mode survive save/reopen");
        if(chainOnly)return checks;
        var locked=Stm32OfficialProjectStore.Clone(p);Stm32OfficialPinEditing.SetLocked(locked,"PB6",true);
        var rejected=await engine.ChangePeripheralModeAsync(locked,"USART1",null);
        File.WriteAllText(Path.Combine(output,"locked-disable.log"),rejected.Log);
        Check(!rejected.Succeeded&&rejected.Project is null && Stm32OfficialPinEditing.Assignments(locked).ContainsKey("PB6"),
            "real official disable cannot commit a loss of the locked pin");
        var disabled=await engine.ChangePeripheralModeAsync(p,"USART1",null);
        File.WriteAllText(Path.Combine(output,"disable-usart.log"),disabled.Log);
        if(!disabled.Succeeded)throw new InvalidOperationException("Disable: "+string.Join("; ",disabled.Errors));
        var q=disabled.Project!;File.WriteAllText(Path.Combine(output,"disabled.ioc"),q.VerifiedIoc);
        var remaining=Stm32OfficialPinEditing.Assignments(q);
        Check(!remaining.ContainsKey("PB6")&&!remaining.ContainsKey("PB7")&&remaining["PA9"]=="GPIO_Output"&&
            remaining["PA10"]=="GPIO_Input"&&Stm32OfficialPinEditing.Labels(q)["PA9"]=="KEEP"&&q.AutomaticPeripheralPins.Count==0&&
            Stm32OfficialPeripheralEditing.ActiveModes(q,"USART1").Count==0,
            "real reset removes only the mode's automatic pins and keeps unrelated GPIO");
        return checks;
    }
    public static async Task<int> RunPwmAsync(string output)
    {
        var db=Stm32OfficialDatabase.Open(Stm32OfficialDatabase.DiscoverInstallation()??throw new InvalidOperationException("STM32CubeMX installation required."));
        var engine=new Stm32CubeMxEngine(db);
        int checks=0;
        void Check(bool ok,string message)
        {if(!ok)throw new InvalidOperationException("FAIL: "+message);Console.WriteLine("PASS: "+message);++checks;}
        async Task<Stm32OfficialProject> Change(Stm32OfficialProject input,string name,string? mode,string tag)
        {
            var run=await engine.ChangePeripheralModeAsync(input,name,mode);
            File.WriteAllText(Path.Combine(output,tag+".log"),run.Log);
            if(!run.Succeeded)throw new InvalidOperationException(tag+": "+string.Join("; ",run.Errors));
            File.WriteAllText(Path.Combine(output,tag+".ioc"),run.Project!.VerifiedIoc);return run.Project;
        }
        var p=Stm32OfficialProjectStore.Create(db.Entries.Single(e=>e.Id=="STM32F407VGTx"));
        p=await Change(p,"USART1","Asynchronous","01-uart");
        var original=Stm32OfficialPinEditing.Assignments(p);
        Check(original["PA9"]=="USART1_TX"&&original["PA10"]=="USART1_RX","real F407 USART1 official default pins");
        p.Actions.Add(new(Stm32OfficialActionKind.IpParameter,"USART1","BaudRate","57600"));
        p=await Change(p,"TIM2","Internal","02-timer-internal");
        p=await Change(p,"TIM2","PWM Generation1 CH1","03-timer-pwm");
        var pins=Stm32OfficialPinEditing.Assignments(p);
        var vals=Stm32IocDocument.Parse(p.VerifiedIoc);
        Check(pins["PA0-WKUP"]=="S_TIM2_CH1_ETR" && vals["SH.S_TIM2_CH1_ETR.0"]=="TIM2_CH1,PWM Generation1 CH1" &&
            p.AutomaticPeripheralPins.Any(a=>a.Pin=="PA0-WKUP"&&a.Instance=="TIM2"),
            "real timer PWM shared signal maps to exact PA0-WKUP and tracks auto allocation");
        Check(Stm32OfficialPeripheralEditing.ActiveModes(p,"TIM2").ToHashSet().SetEquals(["Internal","PWM Generation1 CH1"]) &&
            Stm32OfficialPeripheralEditing.ActiveModes(p,"USART1").Contains("Asynchronous"),
            "real independent timer groups coexist and preserve another peripheral mode");
        p=await Change(p,"TIM2",null,"04-timer-off");
        pins=Stm32OfficialPinEditing.Assignments(p);
        Check(!pins.ContainsKey("PA0-WKUP")&&pins["PA9"]=="USART1_TX"&&pins["PA10"]=="USART1_RX"&&
            Stm32OfficialPeripheralEditing.ActiveModes(p,"TIM2").Count==0&&Stm32OfficialPeripheralEditing.ActiveModes(p,"USART1").Contains("Asynchronous"),
            "real multi-mode reset removes only timer automatic pin and retains USART mode/pins");
        Check(Stm32IocDocument.GetValue(Stm32IocDocument.Parse(p.VerifiedIoc),"USART1.BaudRate")=="57600","pending custom USART baud rate survives timer enable, PWM, and disable");
        return checks;
    }
    public static async Task<int> CheckDisabledReloadAsync(string output,string saved)
    {
        var db=Stm32OfficialDatabase.Open(Stm32OfficialDatabase.DiscoverInstallation()??throw new InvalidOperationException("STM32CubeMX installation required."));
        var engine=new Stm32CubeMxEngine(db);
        var p=Stm32OfficialProjectStore.Load(saved);
        if(p.Actions.Count!=0)throw new InvalidOperationException("Saved fixture must be an accepted mode transaction.");
        var disabled=await engine.QueryAsync(p,"activeModes","USART1");
        File.WriteAllText(Path.Combine(output,"reloaded-usart1.log"),disabled.Log);
        if(!disabled.Succeeded || disabled.Log.Contains("Mode: active | USART1 |",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Saved disabled USART1 became active on official reload.");
        Console.WriteLine("PASS: official config load of UI-saved project returns no active USART1");
        var enabled=await engine.QueryAsync(p,"activeModes","USART2");
        File.WriteAllText(Path.Combine(output,"reloaded-usart2.log"),enabled.Log);
        if(!enabled.Succeeded || !enabled.Log.Contains("Mode: active | USART2 | Asynchronous",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Saved USART2 was not active on official reload.");
        Console.WriteLine("PASS: official config reload retains USART2 asynchronous mode");
        var target=Path.Combine(output,"generated");
        var generation=await engine.GenerateAsync(p,target);
        File.WriteAllText(Path.Combine(output,"generated.log"),generation.Log);
        if(!generation.Succeeded)throw new InvalidOperationException("Generate: "+string.Join("; ",generation.Errors));
        File.WriteAllText(Path.Combine(output,"revalidated.ioc"),generation.Ioc);
        var active=Stm32IocDocument.ActivePins(generation.Ioc);
        if(active.Values.Any(s=>s.StartsWith("USART1_",StringComparison.OrdinalIgnoreCase)) ||
            !active.Values.Contains("USART2_TX")||!active.Values.Contains("USART2_RX"))
            throw new InvalidOperationException("Generated IOC is not the accepted active assignment.");
        Console.WriteLine("PASS: revalidated IOC excludes USART1 pins and retains USART2 TX/RX");
        var generatedSources=Directory.EnumerateFiles(target,"*.c",SearchOption.AllDirectories).Where(f=>Path.GetFileName(f)=="main.c"||Path.GetFileName(f)=="usart.c")
            .Select(File.ReadAllText).ToArray();
        if(generatedSources.Length==0||generatedSources.Any(s=>s.Contains("MX_USART1_UART_Init",StringComparison.Ordinal))||
            !generatedSources.Any(s=>s.Contains("MX_USART2_UART_Init",StringComparison.Ordinal)))
            throw new InvalidOperationException("Official generation retained USART1 code or lost USART2.");
        Console.WriteLine("PASS: newly generated official project contains USART2 UART initialization only, no USART1 initialization");
        return 4;
    }
}