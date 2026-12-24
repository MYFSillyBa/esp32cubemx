using System.Reflection;
using ESP32CubeMX.Core;

internal static class Stm32BatchModeTests
{
    public static int Run()
    {
        int checks=0;
        void Check(bool ok,string message){if(!ok)throw new InvalidOperationException("FAIL: "+message);Console.WriteLine("PASS: "+message);++checks;}
        var targets=new HashSet<string>(["FDCAN1","FDCAN2"],StringComparer.OrdinalIgnoreCase);
        static Stm32OfficialPin Pad(string name,string position,params string[] signals)=>new(name,position,"I/O",
            signals.Select(s=>new Stm32OfficialSignal(s,s=="GPIO"?"Input,Output":"",null)).ToArray());
        var device=new Stm32OfficialDevice(new("fixture","fixture","fixture","fixture","family","line","pkg"),"",
            [Pad("PA0","1","GPIO","FDCAN1_RX"),
             Pad("PA1","2","FDCAN1_RX","FDCAN2_RX"),Pad("PA2","3","FDCAN1_TX"),
             Pad("PB1","4","FDCAN2_RX"),Pad("PB2","5","FDCAN2_TX","USART1_TX")],[],new Dictionary<string,string>());
        string before="Mcu.PinsNb=2\nMcu.Pin0=PA0\nPA0.Signal=GPIO_Output\nPA0.GPIO_Label=KEEP\nMcu.Pin1=VP_SYS_VS_Systick\nVP_SYS_VS_Systick.Signal=SYS_VS_Systick\n"+
            "Mcu.IPNb=2\nMcu.IP0=SYS\nMcu.IP1=USART1\nMcu.IP2=STALE\nUSART1.IPParameters=BaudRate\nUSART1.BaudRate=57600\n";
        string after=before.Replace("Mcu.PinsNb=2","Mcu.PinsNb=6")+
            "Mcu.Pin2=PA1\nPA1.Signal=FDCAN1_RX\nMcu.Pin3=PA2\nPA2.Signal=FDCAN1_TX\nMcu.Pin4=PB1\nPB1.Signal=FDCAN2_RX\nMcu.Pin5=PB2\nPB2.Signal=FDCAN2_TX\n";
        var p=new Stm32OfficialProject{InitialIoc=before};
        p.PinEditLocks.Add("PA0");
        var empty=new Dictionary<string,Stm32PeripheralAutoPin>(StringComparer.OrdinalIgnoreCase);
        MethodInfo Method(string name)=>typeof(Stm32OfficialPeripheralEditing).GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic)!;
        IReadOnlyList<string> Conflicts(string initial,string final,IReadOnlyDictionary<string,Stm32PeripheralAutoPin>? owned=null)=>
            (IReadOnlyList<string>)Method("CheckBatchTransition").Invoke(null,[p,device,targets,initial,final,owned??empty])!;
        var tracked=(List<Stm32PeripheralAutoPin>)Method("TrackBatchTransition").Invoke(null,[device,targets,before,after,empty])!;
        Check(Conflicts(before,after).Count==0&&tracked.Count==4&&tracked.Count(x=>x.Instance=="FDCAN1")==2&&tracked.Count(x=>x.Instance=="FDCAN2")==2,
            "one batch retains manual GPIO and tracks each target's own automatic pins");
        Check(Conflicts(before,after.Replace("PA0.Signal=GPIO_Output","PA0.Signal=FDCAN1_RX")).Any(e=>e.Contains("PA0")),
            "a target cannot claim previously locked manual pin");
        Check(Conflicts(before,after.Replace("PB2.Signal=FDCAN2_TX","PB2.Signal=USART1_TX")).Any(e=>e.Contains("outside")),
            "batch rejects new physical assignment outside selected targets");
        Check(Conflicts(before,after.Replace("VP_SYS_VS_Systick.Signal=SYS_VS_Systick","VP_SYS_VS_Systick.Signal=OTHER")).Any(e=>e.Contains("virtual pin")),
            "batch cannot silently remove or change other peripheral virtual pin");
        Check(Conflicts(before,after.Replace("USART1.BaudRate=57600","USART1.BaudRate=115200")).Any(e=>e.Contains("BaudRate")),
            "batch must preserve serialized non-target peripheral input even after action-history rebase");
        Check(Conflicts(before,after.Replace("Mcu.IPNb=2","Mcu.IPNb=1")).Any(e=>e.Contains("USART1 would be removed")),"non-target pseudo/system IP presence protected independently of mode query");
        var counted=(IReadOnlyList<string>)Method("ActiveInstances").Invoke(null,[Stm32IocDocument.Parse(before)])!;
        Check(counted.ToHashSet().SetEquals(["SYS","USART1"]),"non-target mode discovery ignores stale IP index after Mcu.IPNb");
        // A generic validate/generate saveext is not an active-mode query. Stale tail properties
        // can remain after an official mode disappears, so an unrelated prior query is unsafe.
        var active=after+"PA1.Mode=FDCAN_Activate\nPA2.Mode=FDCAN_Activate\n";
        var inactive=active.Replace("Mcu.PinsNb=6","Mcu.PinsNb=2");
        var confirmed=new Stm32OfficialProject{InitialIoc=active,VerifiedIoc=active};
        confirmed.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(confirmed);
        confirmed.ConfirmedPeripheralModes["FDCAN1"]=["FDCAN_Activate"];
        Check(!Stm32OfficialProjectStore.AdoptUnqueriedSnapshot(confirmed,active,confirmed.VerifiedFingerprint)&&
            Stm32OfficialPeripheralEditing.ActiveModes(confirmed,"FDCAN1").Contains("FDCAN_Activate")&&confirmed.ConfirmedPeripheralModes.Count==1,
            "unchanged generic snapshot retains confirmed mode query cache");
        Check(Stm32OfficialProjectStore.AdoptUnqueriedSnapshot(confirmed,inactive,confirmed.VerifiedFingerprint)&&
            confirmed.ConfirmedPeripheralModes.Count==0&&Stm32OfficialPeripheralEditing.ActiveModes(confirmed,"FDCAN1").Count==0,
            "new generic snapshot invalidates obsolete confirmed modes even when inactive pin tail fields remain");
        confirmed.ConfirmedPeripheralModes["SYS"]=["SysTick"];
        confirmed.Name="NewRevision";
        Check(Stm32OfficialProjectStore.AdoptUnqueriedSnapshot(confirmed,inactive,Stm32OfficialProjectStore.Fingerprint(confirmed))&&
            confirmed.ConfirmedPeripheralModes.Count==0,
            "new project revision cannot reuse a generic snapshot's previous mode query cache");
        var previousAuto=tracked.ToDictionary(x=>x.Pin,x=>x,StringComparer.OrdinalIgnoreCase);
        Check(Conflicts(after,after.Replace("PA1.Signal=FDCAN1_RX","PA1.Signal=FDCAN2_RX"),previousAuto).Count==0,
            "a batch may move an old auto pin when both its owners are selected");
        Check(Conflicts(after+"PA1.GPIO_Label=USER_ASSIGNED\n",after.Replace("PA1.Signal=FDCAN1_RX","PA1.Signal=FDCAN2_RX"),previousAuto).Any(e=>e.Contains("PA1")),
            "an explicit saved label on a formerly auto-routed pin prevents replacement");
        Check(Stm32CubeMxEngine.CanBatchMode(new("FDCAN","FDCAN1","v",""))&&
            !Stm32CubeMxEngine.CanBatchMode(new("SYS","SYS_S","v",""))&&
            !Stm32CubeMxEngine.CanBatchMode(new("DEBUG","DEBUG","v",""))&&
            !Stm32CubeMxEngine.CanBatchMode(new("RCC","RCC","v",""))&&
            !Stm32CubeMxEngine.CanBatchMode(new("MDMA","MDMA","v",""))&&!Stm32CubeMxEngine.CanBatchMode(new("GTZC","GTZC","v",""))&&
            !Stm32CubeMxEngine.CanBatchMode(new("MEMORYMAP","MEMORYMAP","v",""))&&!Stm32CubeMxEngine.CanBatchMode(new("ICACHE","ICACHE","v",""))&&!Stm32CubeMxEngine.CanBatchMode(new("FREERTOS","FREERTOS","v",""))&&
            Stm32CubeMxEngine.CanBatchMode(new("DMA2D","DMA2D","v","")),
            "ordinary batch predicate excludes actual system core and context variants");
        return checks;
    }

    public static async Task<int> RunOfficialAsync(string output)
    {
        int checks=0;
        void Check(bool ok,string message){if(!ok)throw new InvalidOperationException("FAIL: "+message);Console.WriteLine("PASS: "+message);++checks;}
        var db=Stm32OfficialDatabase.Open(Stm32OfficialDatabase.DiscoverInstallation()??throw new InvalidOperationException("CubeMX installation required."));
        var entry=db.Entries.Single(e=>e.Id=="STM32H723VGTx");var device=db.LoadDevice(entry);var engine=new Stm32CubeMxEngine(db);
        var p=Stm32OfficialProjectStore.Create(entry);
        p.Actions.AddRange([new(Stm32OfficialActionKind.Pin,"PA0","GPIO_Input"),new(Stm32OfficialActionKind.GpioParameter,"PA0","GPIO_Label","KEEP")]);
        Stm32OfficialPinEditing.SetLocked(p,"PA0",true);
        async Task<Stm32OfficialProject> Ready(Stm32OfficialProject input)
        {
            var run=await engine.ValidateAsync(input);
            if(!run.Succeeded)throw new InvalidOperationException(string.Join("; ",run.Errors));
            input.InitialIoc=run.Ioc;input.Actions.Clear();input.VerifiedIoc=run.Ioc;
            input.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(input);return input;
        }
        p=await Ready(p); Stm32OfficialProjectStore.Save(p,Path.Combine(output,"batch-baseline.stmx"));
        var baseline=Stm32OfficialProjectStore.Fingerprint(p);
        var request=new Stm32PeripheralModeRequest[]{new("FDCAN1","FDCAN_Activate"),new("FDCAN2","FDCAN_Activate")};
        var duplicate=await engine.ChangePeripheralModesAsync(p,[new("FDCAN1","FDCAN_Activate"),new("fdcan1","FDCAN_Activate")]);
        var system=await engine.ChangePeripheralModesAsync(p,[new("RCC","HSE-External-Oscillator")]);
        var invalid=await engine.ChangePeripheralModesAsync(p,[new("FDCAN2","not-a-real-mode")]);
        Check(!duplicate.Succeeded&&!system.Succeeded&&!invalid.Succeeded&&duplicate.Project is null&&system.Project is null&&invalid.Project is null&&
              Stm32OfficialProjectStore.Fingerprint(p)==baseline,"duplicate, system and undeclared requests rejected without backend");
        var started=System.Diagnostics.Stopwatch.StartNew();
        var batch=await engine.ChangePeripheralModesAsync(p,request);
        File.WriteAllText(Path.Combine(output,"fdcan-batch.log"),batch.Log);
        Console.WriteLine($"Real two-peripheral official transaction elapsed {started.Elapsed.TotalSeconds:0.0}s.");
        if(!batch.Succeeded)throw new InvalidOperationException("Batch: "+string.Join("; ",batch.Errors));
        var q=batch.Project!;File.WriteAllText(Path.Combine(output,"fdcan-batch.ioc"),q.VerifiedIoc);
        var pins=Stm32OfficialPinEditing.Assignments(q);
        Check(pins.Values.Contains("FDCAN1_RX")&&pins.Values.Contains("FDCAN1_TX")&&pins.Values.Contains("FDCAN2_RX")&&pins.Values.Contains("FDCAN2_TX")&&
              q.AutomaticPeripheralPins.Count(x=>x.Instance=="FDCAN1")==2&&q.AutomaticPeripheralPins.Count(x=>x.Instance=="FDCAN2")==2,
            "real H723 FDCAN1/2 select both RX/TX pairs with independent provenance");
        Check(Stm32OfficialPeripheralEditing.ActiveModes(q,"FDCAN1").Contains("FDCAN_Activate")&&
            Stm32OfficialPeripheralEditing.ActiveModes(q,"FDCAN2").Contains("FDCAN_Activate")&&pins["PA0"]=="GPIO_Input"&&
            Stm32OfficialPinEditing.Labels(q)["PA0"]=="KEEP"&&Stm32OfficialPinEditing.Locked(q,"PA0")&&q.Actions.Count==0,
            "both active modes are confirmed and manual GPIO/label/lock survive");
        var lines=batch.Log.Split('\n').Select(l=>l.Trim()).ToArray();
        Check(lines.Count(l=>l.StartsWith("config load ",StringComparison.OrdinalIgnoreCase))==1&&
            lines.Count(l=>l.Equals("set mode FDCAN1 FDCAN_Activate",StringComparison.OrdinalIgnoreCase))==1&&
            lines.Count(l=>l.Equals("set mode FDCAN2 FDCAN_Activate",StringComparison.OrdinalIgnoreCase))==1,
            "verified baseline executes both requests in one official load/script");
        Check(Stm32OfficialProjectStore.Fingerprint(p)==baseline&&Stm32OfficialPinEditing.Assignments(p).Values.All(x=>!x.StartsWith("FDCAN",StringComparison.Ordinal)),
            "original project is untouched before atomic adoption of the returned project");
        var file=Path.Combine(output,"fdcan-batch.stmx");Stm32OfficialProjectStore.Save(q,file);q=Stm32OfficialProjectStore.Load(file);
        Check(Stm32OfficialPinEditing.Assignments(q).Values.Contains("FDCAN1_TX")&&Stm32OfficialPinEditing.Assignments(q).Values.Contains("FDCAN2_TX"),
            "both confirmed peripheral modes and assignments persist through project save/reopen");
        var reloaded=await engine.ValidateAsync(q);
        if(!reloaded.Succeeded)throw new InvalidOperationException("Official reopen: "+string.Join("; ",reloaded.Errors));
        var reopenedPins=Stm32IocDocument.ActivePins(reloaded.Ioc);
        Check(reopenedPins.Values.Contains("FDCAN1_RX")&&reopenedPins.Values.Contains("FDCAN1_TX")&&
            reopenedPins.Values.Contains("FDCAN2_RX")&&reopenedPins.Values.Contains("FDCAN2_TX"),
            "actual official load of the saved batch retains both FDCAN channels");
        // First request can succeed, while all FDCAN1 TX candidates are occupied: never commit the first half.
        var blocked=Stm32OfficialProjectStore.Create(entry);
        foreach(var pin in device.Pins.Where(pin=>!pin.IsVirtual&&pin.IsIo&&Stm32OfficialPinEditing.Choices(pin).Any(c=>c.Value=="FDCAN1_TX")&&
            Stm32OfficialPinEditing.Choices(pin).Any(c=>c.Value=="GPIO_Output")&&Stm32OfficialPinAliases.Addressable(device,pin.Name,"GPIO_Output")))
        {
            blocked.Actions.Add(new(Stm32OfficialActionKind.Pin,pin.Name,"GPIO_Output"));
            Stm32OfficialPinEditing.SetLocked(blocked,pin.Name,true);
        }
        if(blocked.Actions.Count==0)throw new InvalidOperationException("H723 FDCAN1 TX blocking fixture missing.");
        blocked=await Ready(blocked);var blockedId=Stm32OfficialProjectStore.Fingerprint(blocked);
        var fail=await engine.ChangePeripheralModesAsync(blocked,[request[1],request[0]]);
        File.WriteAllText(Path.Combine(output,"fdcan-conflict.log"),fail.Log);
        Check(!fail.Succeeded&&fail.Project is null&&Stm32OfficialProjectStore.Fingerprint(blocked)==blockedId&&
            Stm32OfficialPinEditing.Assignments(blocked).Values.All(x=>!x.StartsWith("FDCAN",StringComparison.Ordinal)),
            "real conflict rejects the whole batch, including the mode attempted before the conflict");
        return checks;
    }
}
