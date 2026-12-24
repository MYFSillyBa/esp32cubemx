using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ESP32CubeMX.Core;

internal static class TargetSweep
{
    public static int Run(Stm32OfficialDatabase db,string path)
    {
        (string part,int[] targets)[] suite=[
            ("STM32F030C6Tx",[4,24,48]),("STM32F103C8Tx",[4,32,64,72]),
            ("STM32F407VGTx",[8,48,84,168]),("STM32F446RCTx",[8,90,180]),
            ("STM32F767ZITx",[16,108,216]),("STM32H723VGTx",[32,128,400,520,550]),
            ("STM32H743VITx",[32,100,200,400,480]),("STM32G474RETx",[8,85,170]),("STM32G071RBTx",[8,48,64]),
            ("STM32C031C4Tx",[6,12,24,48]),("STM32L051C8Tx",[1,4,16,32]),("STM32L476RGTx",[1,8,40,80]),
            ("STM32L552CCTx",[1,8,55,110]),("STM32U031C6Tx",[1,8,28,56]),("STM32U375CETx",[3,12,48,96]),
            ("STM32U575ZITx",[1,8,80,160]),("STM32WB55RGVx",[1,8,32,64]),("STM32WBA23CEUx",[8,32,64,100]),
            ("STM32WLE4C8Ux",[1,8,24,48]),("STM32MP231AAJx",[400,800]),("STM32N645A0HxQ",[200,400,800])
        ];
        var rows=new List<object>();
        foreach(var (part,targets) in suite){
            var entry=db.Entries.FirstOrDefault(e=>e.ReferenceName==part);
            if(entry==null){Console.WriteLine(part+" NOT FOUND");continue;}
            var d=db.LoadDevice(entry);var context=Stm32OfficialTrustZone.AvailableContexts(d);
            var source="Mcu.UserName="+part+"\n"+(context.Contains(Stm32OfficialTrustZone.DisabledContext)?"Mcu.ContextProject="+Stm32OfficialTrustZone.DisabledContext+"\n":"");
            var ioc=Stm32NativeClock.ApplyDefaults(db,d,source);
            var graph=db.LoadClock(d);
            var node=graph.Nodes.Where(n=>n.Kind=="activeOutput").FirstOrDefault(n=>n.Parameter is "D1CPREFreq_Value" or "HCLKFreq_Value" or "AHBFreq_Value");
            node??=graph.Nodes.FirstOrDefault(n=>n.Kind=="activeOutput"&&n.Parameter.Contains("CPU",StringComparison.OrdinalIgnoreCase));
            node??=graph.Nodes.FirstOrDefault(n=>n.Kind=="activeOutput"&&n.Parameter.Contains("SYSCLK",StringComparison.OrdinalIgnoreCase));
            if(node==null){Console.WriteLine(part+" NO MAIN TARGET NODE");continue;}
            var old=Stm32NativeClock.InspectNodes(db,d,ioc).GetValueOrDefault(node.Id);
            Console.WriteLine($"{part} {node.Id} {node.Parameter} initial={old}");
            foreach(var mhz in targets){
                var sw=Stopwatch.StartNew();
                try{
                    var result=Stm32NativeClock.ApplyTarget(db,d,ioc,node.Id,node.Parameter,mhz*1000000m);
                    var actual=Stm32NativeClock.InspectNodes(db,d,result).GetValueOrDefault(node.Id);
                    var fields=Stm32ClockReadback.Fields(result);
                    bool success=actual.HasValue&&Math.Abs(actual.Value-mhz*1000000m)<0.000001m;
                    var differences=fields.Where(k=>k.Key.StartsWith("RCC.")&&!k.Key.Contains("Freq",StringComparison.OrdinalIgnoreCase)&&!k.Key.EndsWith(".Ext")&&Stm32ClockReadback.Raw(Stm32ClockReadback.Fields(ioc),k.Key[4..])!=k.Value).ToDictionary(k=>k.Key,v=>v.Value);
                    rows.Add(new{part,template=d.ClockTree,target=mhz,node=node.Id,actual,ms=sw.Elapsed.TotalMilliseconds,success,differences});
                    Console.WriteLine($"  {mhz} => {actual} ({sw.Elapsed.TotalMilliseconds:F1} ms) {success} "+string.Join(" ",differences.Where(x=>x.Key!="RCC.IPParameters").Select(x=>x.Key+"="+x.Value).Take(8)));
                }catch(Exception ex){rows.Add(new{part,template=d.ClockTree,target=mhz,node=node.Id,ms=sw.Elapsed.TotalMilliseconds,success=false,error=ex.Message});Console.WriteLine($"  {mhz} => fail {sw.Elapsed.TotalMilliseconds:F1}ms: {ex.Message}");}
            }
        }
        File.WriteAllText(path,JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"Tested {rows.Count} target cases");
        return 0;
    }
}