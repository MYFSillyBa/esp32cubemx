using System.Reflection;
using ESP32CubeMX.Core;

internal static class OfficialClockLockChecks
{
    public static int Run(Stm32OfficialDatabase db)
    {
        int checks=0;
        void Check(bool pass,string what){if(!pass)throw new InvalidOperationException("FAIL: "+what);Console.WriteLine("PASS: "+what);checks++;}
        Stm32OfficialDevice Device(string reference)=>db.LoadDevice(db.Entries.First(e=>e.ReferenceName==reference));
        var u=Device("STM32U575ZITxQ"); var n=Device("STM32N645A0HxQ");
        var graph=db.LoadClock(u); var ngraph=db.LoadClock(n);
        var profile=db.LoadProfile(u.Peripherals.First(i=>i.Instance=="RCC")).Parameters;
        var nprofile=db.LoadProfile(n.Peripherals.First(i=>i.Instance=="RCC")).Parameters;
        var div=graph.Nodes.First(x=>x.Id=="PLLM"); var apb=graph.Nodes.First(x=>x.Id=="APB1Prescaler");
        var hclk=graph.Nodes.First(x=>x.Id=="AHBOutput");
        var ndiv=ngraph.Nodes.First(x=>x.Id=="FBDIV2");
        var hgraph=db.LoadClock(Device("STM32H743VIHx"));
        var wide=ngraph.Nodes.First(x=>x.Parameter.Contains("/16777216",StringComparison.Ordinal));
        var mpGraph=db.LoadClock(Device("STM32MP231AAJx"));
        var composite=mpGraph.Nodes.First(x=>x.Parameter.Contains("FBDIV2/FBDIV2Frac",StringComparison.Ordinal));
        var standard=hgraph.Nodes.First(x=>x.Kind.Equals("fractional",StringComparison.OrdinalIgnoreCase));
        var wideField=wide.Parameter.Split(',').First(x=>x.Contains("/16777216",StringComparison.Ordinal)).Split('/')[0].Trim();
        Check(Stm32ClockReadback.HasUnverifiedCompositeWrite(wide,wideField)&&Stm32ClockReadback.HasUnverifiedCompositeWrite(composite,"FBDIV2")&&
            !Stm32ClockReadback.HasUnverifiedCompositeWrite(standard,standard.Parameter.Split(',', '/')[0]),"official N6 wide/MP2 composite stays read-only, verified H743 encodings not blocked");
        Check(div.LockParameter=="PLLIsSecureLocked"&&apb.LockParameter=="APB1TrustZoneEnable"&&ndiv.LockParameter=="PLL2IsSecureLocked"&&hgraph.Nodes.All(x=>x.LockParameter.Length==0),"real local U575/N6/H743 official lock references and their absence");
        Dictionary<string,string> Fields(params (string Key,string Value)[] pairs) => new(pairs.Select(x=>new KeyValuePair<string,string>(x.Key,x.Value)),StringComparer.OrdinalIgnoreCase);
        bool Locked(Stm32OfficialClockNode node,IReadOnlyDictionary<string,string> fields,bool confirmed=true,IEnumerable<Stm32OfficialParameter>? defs=null)=>Stm32ClockReadback.IsEditLocked(node,fields,defs??profile,confirmed,out _);
        Check(Locked(div,Fields(("RCC.PLLIsSecureLocked","true"))),"explicit true lock blocks all clock edits");
        Check(!Locked(div,Fields(("RCC.PLLIsSecureLocked","false"))),"confirmed official direct false unlocks");
        Check(!Locked(div,Fields(("RCC.PLLIsSecureLocked.Ext","0"))),"confirmed official Ext zero unlocks");
        Check(Locked(div,Fields(("RCC.PLLIsSecureLocked","false"),("RCC.PLLIsSecureLocked.Ext","true"))),"conflicting direct/Ext lock state fails closed");
        Check(Locked(div,Fields(("RCC.PLLIsSecureLocked","unknown")))&&Locked(div,Fields())&&Locked(div,Fields(("RCC.PLLIsSecureLocked","false")),false),"unknown, missing, or unverified state remains locked");
        Check(Locked(ndiv,Fields(("Mcu.ContextProject","FullSecure")),true,nprofile)&&Locked(ndiv,Fields(("RCC.PLL2IsSecureLocked","true")),true,nprofile),"actual N6 lock is conservative in secure context");
        var plain=Fields(("Mcu.ContextProject","TrustZoneDisabled"));
        Check(!Locked(div,plain)&&!Locked(apb,plain),"confirmed non-TrustZone U575 with official unconditional false declaration allows omitted locks");
        Check(Locked(div,plain,false)&&Locked(div,plain,true,[])&&Locked(div,Fields(("Mcu.ContextProject","TrustZoneEnabled"))),"non-TZ exception requires verified context and real unconditioned declaration");
        Check(Locked(div,Fields(("Mcu.ContextProject","TrustZoneDisabled"),("Mcu.ContextProject.Ext","TrustZoneEnabled")))&&Locked(div,Fields(("Mcu.ContextProject","TrustZoneDisabled"),("RCC.PLLIsSecureLocked","true"))),"contradictory or explicit locked non-TZ fails closed");
        var multiple=div with {LockParameter="PLLIsSecureLocked,APB1TrustZoneEnable"};
        Check(Locked(multiple,Fields(("RCC.PLLIsSecureLocked","false"),("RCC.APB1TrustZoneEnable","true")))&&!Locked(multiple,Fields(("RCC.PLLIsSecureLocked","false"),("RCC.APB1TrustZoneEnable","false"))),"every selected lock reference must be explicitly open");
        var unlocked=graph.Nodes.SelectMany(x=>x.LockParameter.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(x=>"RCC."+x,x=>"false",StringComparer.OrdinalIgnoreCase);
        unlocked["Mcu.ContextProject"]="TrustZoneDisabled";
        Check(!Stm32ClockReadback.IsTargetLocked(graph,hclk,unlocked,profile,true,out _),"target solver allowed when all reachable lock fields are verified open");
        var upstream=new Dictionary<string,string>(unlocked,StringComparer.OrdinalIgnoreCase){["RCC.PLLIsSecureLocked"]="true"};
        Check(Stm32ClockReadback.IsTargetLocked(graph,hclk,upstream,profile,true,out _),"HCLK solver is disallowed when real upstream PLL route is locked");
        upstream.Remove("RCC.PLLIsSecureLocked");
        upstream.Remove("Mcu.ContextProject");
        Check(Stm32ClockReadback.IsTargetLocked(graph,hclk,upstream,profile,true,out _),"unknown upstream PLL lock disallows target solve");
        var flags=BindingFlags.NonPublic|BindingFlags.Static;
        var gate=typeof(Stm32ClockReadback).GetMethod("CheckActionLocks",flags)!;
        string? Gate(Stm32OfficialAction a,IReadOnlyDictionary<string,string> v)=>(string?)gate.Invoke(null,[graph,a,v,profile]);
        Check(Gate(new(Stm32OfficialActionKind.IpParameter,"RCC","PLLIsSecureLocked","false"),unlocked)!=null,"transaction cannot write lock parameter even when currently unlocked");
        var directLocked=new Dictionary<string,string>(unlocked,StringComparer.OrdinalIgnoreCase){["RCC.PLLIsSecureLocked"]="true",["RCC.PLLM"]="2"};
        Check(Gate(new(Stm32OfficialActionKind.Clock,"PLLM","PLLM","3","3"),directLocked)!=null
              &&Gate(new(Stm32OfficialActionKind.ClockResolve,"RCC",""),directLocked)!=null,"direct and automatic-resolve actions fail safe for actual locked path");
        var verify=typeof(Stm32ClockReadback).GetMethod("VerifyLockedFields",flags)!;
        string? Verify(IReadOnlyDictionary<string,string> a,IReadOnlyDictionary<string,string> b)=>(string?)verify.Invoke(null,[graph,a,b,profile]);
        var attempted=new Dictionary<string,string>(directLocked,StringComparer.OrdinalIgnoreCase){["RCC.PLLM"]="3"};
        var weakened=new Dictionary<string,string>(directLocked,StringComparer.OrdinalIgnoreCase){["RCC.PLLIsSecureLocked"]="false"};
        Check(Verify(directLocked,attempted)!=null&&Verify(directLocked,weakened)!=null,"readback rejects modified locked parameters or changed lock state");
        Check(Verify(directLocked,new Dictionary<string,string>(directLocked,StringComparer.OrdinalIgnoreCase))==null,"unchanged original security state passes readback");
        var h5graph=db.LoadClock(Device("STM32H563ZITx"));
        var tzSource=graph.Nodes.First(x=>x.IsTrustZoneResource);
        var secureMux=graph.Nodes.First(x=>x.SecureParameter.Length>0);
        var secureKey=secureMux.SecureParameter.Split(',')[0].Trim();
        Check(h5graph.Nodes.Any(x=>x.SecureParameter=="RTCTZClockEnable")&&tzSource.IsTrustZoneResource&&secureKey.Length>0&&
            graph.Nodes.Any(x=>(x.OutputConnections??[]).Any(o=>o.Signal.Length>0)),
            "official H5/U5 security resource and output signal metadata retained");
        Check(Locked(secureMux,Fields())&&Locked(secureMux,Fields(("Mcu.ContextProject","TrustZoneEnabled")))&&
            Locked(secureMux,Fields(("Mcu.ContextProject","TrustZoneDisabled"),("RCC."+secureKey,"true"))),
            "secure resource is not an unlocked edit when context or security access remains unknown");
        Check(!Locked(secureMux,Fields(("Mcu.ContextProject","TrustZoneDisabled")))&&
            !Locked(tzSource,Fields(("Mcu.ContextProject","TrustZoneDisabled"))),
            "explicit verified non-TrustZone context keeps ordinary resources editable");
        var securityBefore=new Dictionary<string,string>(unlocked,StringComparer.OrdinalIgnoreCase){["RCC."+secureKey]="false"};
        var securityAfter=new Dictionary<string,string>(securityBefore,StringComparer.OrdinalIgnoreCase){["RCC."+secureKey]="true"};
        Check(Gate(new(Stm32OfficialActionKind.IpParameter,"RCC",secureKey,"false"),securityBefore)!=null&&Verify(securityBefore,securityAfter)!=null,
            "security metadata may not be written or altered by a clock transaction");
        return checks;
    }
}
