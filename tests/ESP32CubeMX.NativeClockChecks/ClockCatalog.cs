using System.Diagnostics;
using System.Text.Json;
using ESP32CubeMX.Core;

internal static class ClockCatalog
{
    public static int Run(Stm32OfficialDatabase catalog,string report)
    {
        var entries=catalog.Entries.OrderBy(e=>e.Family).ThenBy(e=>e.Line).ThenBy(e=>e.DescriptorName).ToArray();
        var db=catalog; int n=0,nodes=0,known=0,outputs=0,computed=0,absent=0,failures=0;
        var pending=new List<object>();var summary=new Dictionary<string,int>();var timer=Stopwatch.StartNew();
        foreach(var entry in entries){
            if(n>0&&n%64==0){
                // Bound this exhaustive diagnostic on preview checkouts that lack the
                // production LRU. No vendor executable; the data library alone is reopened.
                db=Stm32OfficialDatabase.Open(catalog.InstallationPath);
                GC.Collect(2,GCCollectionMode.Optimized,false);
                Console.WriteLine($"{n}/{entries.Length}; unresolved outputs {outputs-computed-absent}");
            }
            n++;
            try{
                var d=db.LoadDevice(entry);
                var read=Stm32NativeClock.InspectNodes(db,d,"Mcu.UserName="+entry.ReferenceName+"\n");
                var g=db.LoadClock(d,new Dictionary<string,bool>{{"S_LPBAM_CONF",false}});
                nodes+=read.Count;known+=read.Count(x=>x.Value.HasValue);
                foreach(var output in g.Nodes.Where(o=>o.Kind is "output" or "activeOutput")){
                    outputs++;
                    if(read.TryGetValue(output.Id,out var v)&&v.HasValue){computed++;continue;}
                    // This shared L0 diagram contains USB/RNG readouts which do not exist
                    // on the value-line die; check the actual selected descriptor's IP list.
                    string? absentIp=d.ClockTree=="STM32L0"?output.Id switch{"48USBOutput"=>"USB","48RNGOutput"=>"RNG",_=>null}:d.ClockTree=="STM32F0"&&output.Id=="USBoutput"?"USB":null;
                    if(absentIp!=null&&!d.Peripherals.Any(p=>p.Name.Equals(absentIp,StringComparison.OrdinalIgnoreCase)||p.Instance.Equals(absentIp,StringComparison.OrdinalIgnoreCase))){
                        absent++;continue;
                    }
                    pending.Add(new{entry.ReferenceName,entry.DescriptorName,tree=d.ClockTree,node=output.Id,output.Parameter,output.Enable});
                    var key=d.ClockTree+"/"+output.Id;summary[key]=summary.GetValueOrDefault(key)+1;
                }
            }catch(Exception ex){failures++;pending.Add(new{entry.ReferenceName,entry.DescriptorName,error=ex.Message});}
        }
        var result=new{entries=entries.Length,nodes,known,outputs,computed,absent,unresolved=outputs-computed-absent,failures,seconds=timer.Elapsed.TotalSeconds,unknownByNode=summary,pending};
        File.WriteAllText(report,JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(JsonSerializer.Serialize(new{entries=entries.Length,nodes,known,outputs,computed,absent,unresolved=outputs-computed-absent,failures,seconds=timer.Elapsed.TotalSeconds,unknownByNode=summary}));
        return failures==0?0:2;
    }
}