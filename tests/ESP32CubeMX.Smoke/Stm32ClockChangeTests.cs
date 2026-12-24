using System.Reflection;
using ESP32CubeMX.Core;

internal static class Stm32ClockChangeTests
{
    private static BindingFlags Flags=>BindingFlags.NonPublic|BindingFlags.Static;
    public static int Run()
    {
        int checks=0;
        void Check(bool ok,string description){if(!ok)throw new InvalidOperationException("FAIL: "+description);Console.WriteLine("PASS: "+description);++checks;}
        var values=Stm32ClockReadback.Fields("RCC.DIVM1.Ext=8\nRCC.DIVN1=50\nRCC.DIVN1.Ext=129\nRCC.HCLKFreq_Value=100000000\nRCC.APB1Freq_Value=50000000\nRCC.USART16Freq_Value=64000000\nMcu.UserName=STM32H743VIHx\n");
        Check(Stm32ClockReadback.Raw(values,"DIVM1")=="8"&&Stm32ClockReadback.Raw(values,"DIVN1")=="50","official direct input overrides Ext default; missing direct input uses saved Ext");
        Check(Stm32ClockReadback.Raw(values,"HCLKFreq_Value")=="100000000"&&Stm32ClockReadback.Raw(values,"APB1Freq_Value")=="50000000"&&Stm32ClockReadback.Raw(values,"USART16Freq_Value")=="64000000"&&Stm32ClockReadback.Raw(values,"MissingFreq_Value")==null,
            "retain full official downstream bus and peripheral values, never synthesize missing frequencies");
        string? Verify(Stm32OfficialAction a,IReadOnlyDictionary<string,string> v)=>(string?)typeof(Stm32ClockReadback).GetMethod("Verify",Flags)!.Invoke(null,[a,v]);
        var m=new Stm32OfficialAction(Stm32OfficialActionKind.Clock,"DIVM1","DIVM1","8","8");
        Check(Verify(m,values)==null && Verify(m with {Extra="9"},values)!=null,"a successful clock command still needs exact official input readback");
        var hz=new Stm32OfficialAction(Stm32OfficialActionKind.Clock,"hclk","HCLKFreq_Value","100","100000000");
        Check(Verify(hz,values)==null && Verify(hz with {Extra="100000001"},values)!=null,"target Hz is exact, not silently rounded by relative tolerance");
        var p=new Stm32OfficialParameter("DIVM1","M","integer","32","1","63","","",true,[],[]);
        var mux=new Stm32OfficialParameter("SysClkSource","SYS","list","HSI","","","","",true,[new("HSI","HSI",""),new("PLL","PLL1","")],[]);
        bool Declared(string field,string raw)=> (bool)typeof(Stm32ClockReadback).GetMethod("IsDeclaredValue",Flags)!.Invoke(null,[new[]{p,mux},field,raw])!;
        Check(Declared("DIVM1","8")&&!Declared("DIVM1","0")&&!Declared("DIVM1","64")&&!Declared("DIVM1","1.5"),
            "official integer declaration rejects out-of-range or fractional divisors");
        Check(Declared("SysClkSource","PLL")&&!Declared("SysClkSource","UNKNOWN")&&!Declared("WrongKey","1"),
            "only official mux choices and exact declared fields qualify");
        var lseGeneric=new Stm32OfficialParameter("LSE_VALUE","LSE","integer","32768","0","1000000","","",true,[],[]);
        var lseCrystal=lseGeneric with {Minimum="32768",Maximum="32768",Conditions=new[]{"LSEOscillator"}};
        var lseBypass=lseGeneric with {Conditions=new[]{"LSEBypass"}};
        var defs=new[]{lseGeneric,lseCrystal,lseBypass};
        var crystal=Stm32ClockReadback.ActiveOscillatorDefinitions(defs,"LSE_VALUE",Stm32ClockReadback.Fields("RCC.LSEState.Ext=RCC_LSE_ON"));
        var bypass=Stm32ClockReadback.ActiveOscillatorDefinitions(defs,"LSE_VALUE",Stm32ClockReadback.Fields("RCC.LSEState=RCC_LSE_BYPASS"));
        Check(crystal.SequenceEqual(new[]{lseCrystal})&&bypass.SequenceEqual(new[]{lseBypass}),
            "active official oscillator condition selects crystal versus bypass range");
        bool ValueAllowed(IReadOnlyList<Stm32OfficialParameter> variants,string value)=>(bool)typeof(Stm32ClockReadback)
            .GetMethod("IsDeclaredValue",Flags)!.Invoke(null,[variants,"LSE_VALUE",value])!;
        Check(!ValueAllowed(crystal,"32000")&&ValueAllowed(crystal,"32768")&&ValueAllowed(bypass,"32000"),
            "fixed crystal value cannot be changed via broader unconditional or bypass declaration");
        var rtcDefault=new Stm32OfficialParameter("RTCClockSelection","RTC","list","RCC_RTCCLKSOURCE_LSI","","","","",false,
            [new("RCC_RTCCLKSOURCE_LSI","LSI",""),new("RCC_RTCCLKSOURCE_LSE","LSE","")],[]);
        var rtcAction=new Stm32OfficialAction(Stm32OfficialActionKind.Clock,"RTCClkSource","RTCClockSelection","2","RCC_RTCCLKSOURCE_LSI");
        string[] goodQuery=["get ip parameters RCC RTCClockSelection","RCC: RTCClockSelection=\"RCC_RTCCLKSOURCE_LSI\"","OK"];
        var omitted=Stm32ClockReadback.Fields("RCC.RTCEnable.Ext=true\nRCC.RTCFreq_Value=32000\nRCC.LSE_VALUE.Ext=32768");
        bool Accept(IReadOnlyList<Stm32OfficialParameter> defs,IReadOnlyDictionary<string,string> fields,IReadOnlyList<string> q)=>
            (bool)typeof(Stm32ClockReadback).GetMethod("AcceptOmittedRtcDefault",Flags)!.Invoke(null,[rtcAction,defs,fields,q])!;
        Check(Accept([rtcDefault],omitted,goodQuery),"canonical omitted enabled RTC default is confirmed by exact official parameter query");
        Check(!Accept([rtcDefault],omitted,[])&&!Accept([rtcDefault],omitted,["get ip parameters RCC RTCClockSelection","OK"])&&
            !Accept([rtcDefault],omitted,["get ip parameters RCC RTCClockSelection","RCC: RTCClockSelection=\"RCC_RTCCLKSOURCE_LSE\"","OK"])&&
            !Accept([rtcDefault],omitted,goodQuery.Concat(goodQuery).ToArray()),"omission never guesses from derived frequency, missing, duplicate or contradictory query");
        Check(!Accept([rtcDefault with {Conditions=new[]{"RTC_Enabled"}}],omitted,goodQuery)&&
            !Accept([rtcDefault,rtcDefault],omitted,goodQuery)&&
            !Accept([rtcDefault],Stm32ClockReadback.Fields("RCC.RTCEnable=false"),goodQuery)&&
            !Accept([rtcDefault],Stm32ClockReadback.Fields("RCC.RTCEnable=true\nRCC.RTCClockSelection=RCC_RTCCLKSOURCE_LSE"),goodQuery),
            "conditional/ambiguous defaults, disabled RTC, or contradictory canonical selector all fail closed");
        return checks;
    }
    public static async Task<int> RunOfficialAsync(string output,string fixture)
    {
        var root=Stm32OfficialDatabase.DiscoverInstallation()??throw new InvalidOperationException("Official STM32CubeMX installation required.");
        var db=Stm32OfficialDatabase.Open(root);var engine=new Stm32NativeEngine(db);
        var original=Stm32OfficialProjectStore.ImportIoc(fixture,db);
        var initialized=await engine.ValidateAsync(original);
        if(!initialized.Succeeded)throw new InvalidOperationException(string.Join("; ",initialized.Errors));
        original.VerifiedIoc=initialized.Ioc;
        original.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(original);
        int checks=0;
        void Check(bool ok,string description){if(!ok)throw new InvalidOperationException("FAIL: "+description);Console.WriteLine("PASS: "+description);++checks;}
        var raw=Stm32ClockReadback.Fields(original.VerifiedIoc);
        decimal Hz(string key,IReadOnlyDictionary<string,string> fields)=>decimal.Parse(Stm32ClockReadback.Raw(fields,key)!,System.Globalization.CultureInfo.InvariantCulture);
        decimal oldSys=Hz("SYSCLKFreq_VALUE",raw),oldHclk=Hz("HCLKFreq_Value",raw),oldApb=Hz("APB1Freq_Value",raw);
        Check(oldSys>0&&oldHclk==oldSys/2&&oldApb==oldHclk/2,"official reloaded H743 starting snapshot with PLL and divided buses");
        async Task<Stm32OfficialProject> Change(Stm32OfficialProject input,Stm32OfficialAction action,string tag)
        {
            var run=await engine.ChangeClockAsync(input,action);
            File.WriteAllText(Path.Combine(output,tag+".log"),run.Log);
            if(!run.Succeeded)throw new InvalidOperationException(tag+": "+string.Join("; ",run.Errors));
            File.WriteAllText(Path.Combine(output,tag+".ioc"),run.Project!.VerifiedIoc);return run.Project;
        }
        var before=Stm32OfficialProjectStore.Fingerprint(original);
        var changed=await Change(original,new(Stm32OfficialActionKind.Clock,"HPRE","HPRE","4","RCC_HCLK_DIV4"),"01-hpre");
        raw=Stm32ClockReadback.Fields(changed.VerifiedIoc);
        Check(Stm32ClockReadback.Raw(raw,"HPRE")=="RCC_HCLK_DIV4"&&Hz("SYSCLKFreq_VALUE",raw)==oldSys&&
              Hz("HCLKFreq_Value",raw)==oldHclk/2&&Hz("APB1Freq_Value",raw)==oldApb/2&&
              changed.Actions.Count==0&&Stm32OfficialProjectStore.Fingerprint(original)==before,
            "HPRE changes every dependent AHB/APB readback but leaves PLL SYSCLK and input unchanged");
        changed=await Change(changed,new(Stm32OfficialActionKind.Clock,"DIVN1","DIVN1","60","60"),"02-plln");
        raw=Stm32ClockReadback.Fields(changed.VerifiedIoc);
        Check(Stm32ClockReadback.Raw(raw,"DIVN1")=="60"&&Hz("SYSCLKFreq_VALUE",raw)==oldSys*60/50&&
              Hz("HCLKFreq_Value",raw)==oldHclk*60/100&&Hz("APB1Freq_Value",raw)==oldApb*60/100,
            "PLL multiplier recalculates the whole selected clock chain from official values");
        var invalid=await engine.ChangeClockAsync(changed,new(Stm32OfficialActionKind.Clock,"DIVM1","DIVM1","0","0"));
        Check(!invalid.Succeeded&&invalid.Project is null&&Stm32ClockReadback.Raw(Stm32ClockReadback.Fields(changed.VerifiedIoc),"DIVM1")=="8",
            "out-of-range PLL divider is rejected before modifying the accepted project");
        var path=Path.Combine(output,"clock-change.stmx");
        Stm32OfficialProjectStore.Save(changed,path);var reloaded=Stm32OfficialProjectStore.Load(path);
        var check=await engine.ValidateAsync(reloaded);
        if(!check.Succeeded)throw new InvalidOperationException("reload: "+string.Join("; ",check.Errors));
        var confirmed=Stm32ClockReadback.Fields(check.Ioc);
        Check(Hz("SYSCLKFreq_VALUE",confirmed)==oldSys*60/50&&Hz("HCLKFreq_Value",confirmed)==oldHclk*60/100&&
            Hz("APB1Freq_Value",confirmed)==oldApb*60/100,"accepted clock chain survives save/reopen and actual official reload");
        return checks;
    }
    public static async Task<int> RunHsiAsync(string output,string fixture)
    {
        var db=Stm32OfficialDatabase.Open(Stm32OfficialDatabase.DiscoverInstallation()!);
        var engine=new Stm32NativeEngine(db);
        var p=Stm32OfficialProjectStore.ImportIoc(fixture,db);
        var baseline=await engine.ValidateAsync(p);
        if(!baseline.Succeeded)throw new Exception(string.Join("; ",baseline.Errors));
        p.VerifiedIoc=baseline.Ioc;p.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(p);
        Console.WriteLine("BASE: "+Stm32ClockReadback.Raw(Stm32ClockReadback.Fields(p.VerifiedIoc),"HSIDiv")+
             "; HCLK="+Stm32ClockReadback.Raw(Stm32ClockReadback.Fields(p.VerifiedIoc),"HCLKFreq_Value"));
        string unchanged=Stm32OfficialProjectStore.Fingerprint(p);
        var run=await engine.ChangeClockAsync(p,new(Stm32OfficialActionKind.IpParameter,"RCC","HSIDiv","RCC_PLLSAIDIVR_1"));
        File.WriteAllText(Path.Combine(output,"hsi1.log"),run.Log);
        if(!run.Succeeded)
        {
            if(run.Project is not null || Stm32OfficialProjectStore.Fingerprint(p)!=unchanged)
                throw new Exception("Unconfirmed HSI edit modified the previously accepted project.");
            Console.WriteLine("PASS: official HSI default restore not confirmed; transaction rejected with original project retained: "+string.Join("; ",run.Errors));return 1;
        }
        var fields=Stm32ClockReadback.Fields(run.Project!.VerifiedIoc);
        File.WriteAllText(Path.Combine(output,"hsi1.ioc"),run.Project.VerifiedIoc);
        Console.WriteLine("AFTER: "+Stm32ClockReadback.Raw(fields,"HSIDiv")+"; HCLK="+Stm32ClockReadback.Raw(fields,"HCLKFreq_Value"));
        if(Stm32ClockReadback.Raw(fields,"HSIDiv")!="RCC_PLLSAIDIVR_1"||Stm32ClockReadback.Raw(fields,"HCLKFreq_Value")!="64000000")
            throw new Exception("HSI raw and official active HCLK are inconsistent.");
        Console.WriteLine("PASS: HSI direct official setter and reload restore divider1 and 64MHz HCLK");return 1;
    }
}
