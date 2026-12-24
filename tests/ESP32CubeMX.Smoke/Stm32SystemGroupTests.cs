using System.Reflection;
using ESP32CubeMX.Core;

internal static class Stm32SystemGroupTests
{
    public static int Run()
    {
        int checks=0;
        void Check(bool ok,string text){if(!ok)throw new InvalidOperationException("FAIL: "+text);Console.WriteLine("PASS: "+text);++checks;}
        var timebase=new Stm32OfficialModeGroup("TimeBase","Timebase Source",true,false,
            [new("SysTick","SysTick",[],[]),new("TIM6","TIM6",["!TIM6_Exist"],[]),
             new("TIM7","TIM7",["!TIM7_Exist"],[]),new("SomeContextMode","Context-dependent",["!UNKNOWN_CONTEXT"],[])]);
        var ip=new Stm32OfficialIp("SYS","SYS","v","");
        var d=new Stm32OfficialDevice(new("fixture","fixture","fixture","fixture","family","line","pkg"),"",
            [],[ip,new("TIM","TIM6","v","")],new Dictionary<string,string>());
        var prof=new Stm32OfficialIpProfile(ip,[],[],[],"",null,null,[timebase]);
        var projected=Stm32OfficialSystemModes.Groups(d,prof).Single();
        Check(projected.Exclusive&&!projected.AllowDisable&&projected.Options.Select(x=>x.Name).ToHashSet().SetEquals(["SysTick","TIM6","SomeContextMode"]),
            "system group preserves required selection, filters nonexistent timer, leaves unknown context to official engine");
        var beforeAfter=typeof(Stm32CubeMxEngine).GetMethod("TryBeforeAfterModeResponse",BindingFlags.Static|BindingFlags.NonPublic)!;
        bool Parse(string[] lines,out IReadOnlyList<string>? before,out IReadOnlyList<string>? after)
        {
            var args=new object?[]{lines,"RCC",new[]{"HSE-External-Oscillator","LSE-External-Oscillator"},null,null};
            bool ok=(bool)beforeAfter.Invoke(null,args)!;before=(IReadOnlyList<string>?)args[3];after=(IReadOnlyList<string>?)args[4];return ok;
        }
        string beforeLine="Mode: active | RCC | LSE-External-Oscillator | LSE:Crystal";
        string afterLine="Mode: active | RCC | HSE-External-Oscillator | HSE:Crystal";
        var lines=new[]{"get mode active RCC",beforeLine,"OK","set mode RCC HSE-External-Oscillator","OK","get mode active RCC",afterLine,beforeLine,"OK"};
        Check(Parse(lines,out var first,out var last)&&first!.Count==1&&last!.Count==2&&last.Contains("LSE-External-Oscillator"),
            "one script has independently parsed before/after system mode reports");
        Check(!Parse(lines[..5],out _,out _)&&!Parse(lines[..^1],out _,out _),
            "missing pre/post report or final success marker cannot certify a system transaction");
        return checks;
    }

    public static async Task<int> RunOfficialAsync(string output,bool execute)
    {
        int checks=0;
        void Check(bool ok,string text){if(!ok)throw new InvalidOperationException("FAIL: "+text);Console.WriteLine("PASS: "+text);++checks;}
        var db=Stm32OfficialDatabase.Open(Stm32OfficialDatabase.DiscoverInstallation()??throw new InvalidOperationException("CubeMX installation required."));
        var f407=db.LoadDevice("STM32F407VGTx");var h743=db.LoadDevice("STM32H743VIHx");
        IReadOnlyList<Stm32OfficialModeGroup> Groups(Stm32OfficialDevice d,string instance)=>
            Stm32OfficialSystemModes.Groups(d,db.LoadProfile(d.Peripherals.Single(p=>p.Instance==instance)));
        foreach(var d in new[]{f407,h743})
        {
            var rcc=Groups(d,"RCC");
            Check(rcc.Single(g=>g.Name=="OSC").Options.Select(x=>x.Name).ToHashSet().SetEquals(["HSE-External-Clock-Source","HSE-External-Oscillator"])&&
                rcc.Single(g=>g.Name=="OSC32").Options.Select(x=>x.Name).ToHashSet().SetEquals(["LSE-External-Clock-Source","LSE-External-Oscillator"])&&
                rcc.Single(g=>g.Name=="OSC").Exclusive&&rcc.Single(g=>g.Name=="OSC32").AllowDisable,
                d.Entry.Id+": separate official HSE/LSE XOR system mode groups");
            var time=Groups(d,"SYS").Single(g=>g.Name=="TimeBase");
            Check(!time.AllowDisable&&time.Options.Any(x=>x.Name=="SysTick")&&time.Options.Where(o=>o.Name.StartsWith("TIM",StringComparison.Ordinal))
                .All(o=>d.Peripherals.Any(ip=>ip.Instance==o.Name)),d.Entry.Id+": only device-present timers in required system timebase selection");
        }
        Check(Groups(f407,"SYS").Any(g=>g.Name=="Debug"&&g.Options.Any(o=>o.Name=="Serial_Wire"))&&
            !Groups(h743,"SYS").Any(g=>g.Name=="Debug")&&Groups(h743,"DEBUG").Any(g=>g.Name=="Debug"),
            "older SYS debug versus H7 independent DEBUG model is accurately represented");
        var engine=new Stm32CubeMxEngine(db);
        var f=Stm32OfficialProjectStore.Create(f407.Entry);var h=Stm32OfficialProjectStore.Create(h743.Entry);
        var bad=await engine.ChangePeripheralGroupAsync(f,"SYS","TimeBase",null);
        var wrong=await engine.ChangePeripheralGroupAsync(h,"RCC","OSC","LSE-External-Oscillator");
        Check(!bad.Succeeded&&bad.Project is null&&!wrong.Succeeded&&wrong.Project is null,
            "required SysTick/timer group cannot be disabled; HSE cannot accept LSE mode");
        if(!execute)return checks;
        async Task<Stm32OfficialProject> Ready(Stm32OfficialProject p)
        {
            var r=await engine.ValidateAsync(p);
            if(!r.Succeeded)throw new InvalidOperationException(string.Join("; ",r.Errors));
            p.InitialIoc=r.Ioc;p.Actions.Clear();p.VerifiedIoc=r.Ioc;p.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(p);return p;
        }
        async Task<Stm32OfficialProject> Change(Stm32OfficialProject p,string ip,string group,string? mode,string tag)
        {
            var r=await engine.ChangePeripheralGroupAsync(p,ip,group,mode);
            File.WriteAllText(Path.Combine(output,tag+".log"),r.Log);
            if(!r.Succeeded)throw new InvalidOperationException(tag+": "+string.Join("; ",r.Errors));
            File.WriteAllText(Path.Combine(output,tag+".ioc"),r.Project!.VerifiedIoc);return r.Project;
        }
        f=await Ready(f);
        f=await Change(f,"SYS","Debug","Serial_Wire","01-f407-debug");
        var fpins=Stm32OfficialPinEditing.Assignments(f);
        Check(Stm32OfficialPeripheralEditing.ActiveModes(f,"SYS").Contains("Serial_Wire")&&
            Stm32OfficialPeripheralEditing.ActiveModes(f,"SYS").Contains("SysTick")&&fpins.Values.Any(s=>s.Contains("SWCLK",StringComparison.OrdinalIgnoreCase)),
            "F407 first system debug mode confirmed alongside default SysTick and actual SWD pads");
        var firstLog=File.ReadAllLines(Path.Combine(output,"01-f407-debug.log")).Select(l=>l.Trim()).ToArray();
        Check(firstLog.Count(l=>l.StartsWith("config load ",StringComparison.OrdinalIgnoreCase))==1&&
            firstLog.Count(l=>l.Equals("get mode active SYS",StringComparison.OrdinalIgnoreCase))==2,
            "first system group query before and after in one process with verified baseline");
        f=await Change(f,"SYS","TimeBase","TIM6","02-f407-timebase");
        Check(Stm32OfficialPeripheralEditing.ActiveModes(f,"SYS").Contains("Serial_Wire")&&Stm32OfficialPeripheralEditing.ActiveModes(f,"SYS").Contains("TIM6")&&
            !Stm32OfficialPeripheralEditing.ActiveModes(f,"SYS").Contains("SysTick"),"SYS timebase switch retains debug mode");
        f=await Change(f,"SYS","Debug",null,"03-f407-debug-off");
        Check(!Stm32OfficialPeripheralEditing.ActiveModes(f,"SYS").Contains("Serial_Wire")&&
            Stm32OfficialPeripheralEditing.ActiveModes(f,"SYS").Contains("TIM6"),"disable debug group only leaves actual timer timebase mode");

        f=await Change(f,"RCC","OSC","HSE-External-Oscillator","04-f407-hse-crystal");
        Check(Stm32OfficialPinEditing.Assignments(f).Values.Contains("RCC_OSC_IN")&&Stm32OfficialPinEditing.Assignments(f).Values.Contains("RCC_OSC_OUT")&&
            Stm32OfficialPeripheralEditing.ActiveModes(f,"RCC").Contains("HSE-External-Oscillator"),"F407 crystal activates both actual HSE pins");
        f=await Change(f,"RCC","OSC32","LSE-External-Oscillator","05-f407-lse-crystal");
        f=await Change(f,"RCC","OSC","HSE-External-Clock-Source","06-f407-hse-bypass");
        var modes=Stm32OfficialPeripheralEditing.ActiveModes(f,"RCC");var actual=Stm32IocDocument.ActivePins(f.VerifiedIoc);
        Console.WriteLine("Official F407 bypass actual HSE pins: "+string.Join(", ",actual.Where(k=>k.Value is "RCC_OSC_IN" or "RCC_OSC_OUT").Select(k=>k.Key+"="+k.Value)));
        var hseExpected=ModeSignals(db.LoadProfile(f407.Peripherals.Single(p=>p.Instance=="RCC")),"HSE-External-Clock-Source");
        Check(modes.Contains("LSE-External-Oscillator")&&modes.Contains("HSE-External-Clock-Source")&&!modes.Contains("HSE-External-Oscillator")&&
            actual.Values.Where(v=>v.StartsWith("RCC_OSC_",StringComparison.Ordinal)).ToHashSet().SetEquals(hseExpected),
            "F407 HSE crystal to bypass matches this MCU's official signal definition and preserves LSE crystal");
        f=await Change(f,"RCC","OSC",null,"07-f407-hse-off");
        Check(Stm32OfficialPeripheralEditing.ActiveModes(f,"RCC").Contains("LSE-External-Oscillator")&&
            !Stm32OfficialPeripheralEditing.ActiveModes(f,"RCC").Any(m=>m.StartsWith("HSE-",StringComparison.Ordinal))&&
            Stm32OfficialPinEditing.Assignments(f).Values.Contains("RCC_OSC32_IN")&&
            !Stm32OfficialPinEditing.Assignments(f).Values.Any(v=>v is "RCC_OSC_IN" or "RCC_OSC_OUT"),
            "F407 HSE group alone disables; LSE pins and timer timebase continue");
        h=await Ready(h);
        h=await Change(h,"RCC","OSC32","LSE-External-Oscillator","08-h743-lse-crystal");
        h=await Change(h,"DEBUG","Debug","Serial_Wire","09-h743-debug");
        Check(Stm32OfficialPeripheralEditing.ActiveModes(h,"DEBUG").Contains("Serial_Wire")&&
            Stm32OfficialPeripheralEditing.ActiveModes(h,"RCC").Contains("LSE-External-Oscillator"),
            "independent H743 DEBUG mode preserves RCC group state");
        return checks;
    }
    private static HashSet<string> ModeSignals(Stm32OfficialIpProfile profile,string mode)
    {
        // Test the actual installed mode definition, not a cross-family assumption:
        // STM32F417 RCC source XML declares both OSC_IN/OUT even for F407 bypass,
        // whereas the installed H743 RCC mode declares only OSC_IN.
        var doc=System.Xml.Linq.XDocument.Load(profile.SourceFile);
        var node=doc.Descendants().Single(n=>n.Name.LocalName=="Mode"&&
            string.Equals((string?)n.Attribute("Name"),mode,StringComparison.Ordinal));
        return node.Descendants().Where(n=>n.Name.LocalName=="Signal")
            .Select(n=>"RCC_"+(string?)n.Attribute("Name")).ToHashSet(StringComparer.Ordinal);
    }

    public static async Task<int> RunRemainingAsync(string output)
    {
        int checks=0;
        void Check(bool ok,string text){if(!ok)throw new InvalidOperationException("FAIL: "+text);Console.WriteLine("PASS: "+text);++checks;}
        var db=Stm32OfficialDatabase.Open(Stm32OfficialDatabase.DiscoverInstallation()!);
        var engine=new Stm32CubeMxEngine(db);
        var f407=db.LoadDevice("STM32F407VGTx");var h743=db.LoadDevice("STM32H743VIHx");
        var fProfile=db.LoadProfile(f407.Peripherals.Single(p=>p.Instance=="RCC"));
        var hProfile=db.LoadProfile(h743.Peripherals.Single(p=>p.Instance=="RCC"));
        var fSignals=ModeSignals(fProfile,"HSE-External-Clock-Source");
        var hSignals=ModeSignals(hProfile,"HSE-External-Clock-Source");
        Check(fSignals.SetEquals(["RCC_OSC_IN","RCC_OSC_OUT"])&&hSignals.SetEquals(["RCC_OSC_IN"]),
            "installed official XML explicitly differs: F407 bypass requires both pins, H743 only input");
        async Task<Stm32OfficialProject> Ready(Stm32OfficialDevice device)
        {
            var p=Stm32OfficialProjectStore.Create(device.Entry);var a=await engine.ValidateAsync(p);
            if(!a.Succeeded)throw new InvalidOperationException(string.Join("; ",a.Errors));
            p.InitialIoc=a.Ioc;p.VerifiedIoc=a.Ioc;p.Actions.Clear();p.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(p);return p;
        }
        async Task<Stm32OfficialProject> Change(Stm32OfficialProject p,string ip,string group,string? mode,string tag)
        {
            var a=await engine.ChangePeripheralGroupAsync(p,ip,group,mode);
            File.WriteAllText(Path.Combine(output,tag+".log"),a.Log);
            if(!a.Succeeded)throw new InvalidOperationException(tag+": "+string.Join("; ",a.Errors));
            File.WriteAllText(Path.Combine(output,tag+".ioc"),a.Project!.VerifiedIoc);return a.Project;
        }
        var f=await Ready(f407);
        f=await Change(f,"RCC","OSC","HSE-External-Clock-Source","01-f407-clean-bypass");
        Check(Stm32IocDocument.ActivePins(f.VerifiedIoc).Values.Where(s=>s.StartsWith("RCC_OSC_",StringComparison.Ordinal)).ToHashSet().SetEquals(fSignals)&&
            Stm32OfficialPeripheralEditing.ActiveModes(f,"RCC").Contains("HSE-External-Clock-Source"),
            "clean F407 bypass actual pin assignments match installed official definition");
        f=await Change(f,"RCC","OSC32","LSE-External-Oscillator","02-f407-lse");
        f=await Change(f,"RCC","OSC",null,"03-f407-hse-off");
        var actual=Stm32IocDocument.ActivePins(f.VerifiedIoc);
        Check(!actual.Values.Any(s=>s.StartsWith("RCC_OSC_",StringComparison.Ordinal))&&
            actual.Values.Contains("RCC_OSC32_IN")&&actual.Values.Contains("RCC_OSC32_OUT")&&
            Stm32OfficialPeripheralEditing.ActiveModes(f,"RCC").Contains("LSE-External-Oscillator"),
            "actual F407 HSE disable releases both HSE pins only and retains LSE pair");
        var h=await Ready(h743);
        h=await Change(h,"RCC","OSC32","LSE-External-Oscillator","04-h743-lse");
        h=await Change(h,"DEBUG","Debug","Serial_Wire","05-h743-debug");
        Check(Stm32OfficialPeripheralEditing.ActiveModes(h,"DEBUG").Contains("Serial_Wire")&&
            Stm32OfficialPeripheralEditing.ActiveModes(h,"RCC").Contains("LSE-External-Oscillator")&&
            Stm32OfficialPinEditing.Assignments(h).Values.Any(v=>v.Contains("SWCLK",StringComparison.OrdinalIgnoreCase)),
            "independent H743 DEBUG mode retains real LSE and actual SWD pins");
        return checks;
    }
}