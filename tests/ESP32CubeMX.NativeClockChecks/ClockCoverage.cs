using System.Text.Json;
using System.Xml;
using ESP32CubeMX.Core;

internal static class ClockCoverage
{
    public static int Run(Stm32OfficialDatabase db,string report)
    {
        // Only MCU root attributes are needed to partition the catalog. Load one full
        // representative per actual graph, not thousands of duplicated pin graphs.
        var groups=new Dictionary<string,List<Stm32DeviceEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach(var group in db.Entries.GroupBy(e=>e.DescriptorName,StringComparer.OrdinalIgnoreCase)){
            string path=Path.Combine(db.InstallationPath,"db","mcu",group.Key+".xml");
            if(!File.Exists(path))continue;
            using var r=XmlReader.Create(path,new(){DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null});r.MoveToContent();
            string tree=r.GetAttribute("ClockTree")??"";if(tree.Length==0)continue;
            if(!groups.TryGetValue(tree,out var entries))groups[tree]=entries=[];entries.AddRange(group);
        }
        var rows=new List<object>();var audits=new Dictionary<string,IReadOnlyList<Stm32NativeClock.AuditNode>>();int totalNodes=0,knownNodes=0,totalOut=0,knownOut=0,full=0,reps=0,pop=0;
        foreach(var (tree,entries) in groups.OrderBy(g=>g.Key,StringComparer.OrdinalIgnoreCase)){
            var d=db.LoadDevice(entries[0]);var g=db.LoadClock(d,new Dictionary<string,bool>{{"S_LPBAM_CONF",false}});
            int nKnown=0,nAll=0,oKnown=0,oAll=0;string[] missing=[];string[] omittedOutputs=[];string? error=null;
            try{
                audits[tree]=Stm32NativeClock.Audit(db,d,$"Mcu.UserName={d.Entry.ReferenceName}\n");
                var read=Stm32NativeClock.InspectNodes(db,d,$"Mcu.UserName={d.Entry.ReferenceName}\n");
                var byId=g.Nodes.GroupBy(n=>n.Id,StringComparer.OrdinalIgnoreCase).ToDictionary(a=>a.Key,a=>a.First(),StringComparer.OrdinalIgnoreCase);
                nAll=read.Count;nKnown=read.Count(x=>x.Value.HasValue);
                var outputs=read.Where(x=>byId.TryGetValue(x.Key,out var n)&&(n.Kind.Equals("output",StringComparison.OrdinalIgnoreCase)||n.Kind.Equals("activeOutput",StringComparison.OrdinalIgnoreCase))).ToArray();
                oAll=outputs.Length;oKnown=outputs.Count(x=>x.Value.HasValue);
                missing=read.Where(x=>x.Value==null).Select(x=>x.Key+"["+byId.GetValueOrDefault(x.Key)?.Kind+"]").ToArray();
                omittedOutputs=outputs.Where(x=>x.Value==null).Select(x=>x.Key).ToArray();
            }catch(Exception ex){error=ex.Message;nAll=g.Nodes.Count;oAll=g.Nodes.Count(n=>n.Kind is "output" or "activeOutput");}
            totalNodes+=nAll;knownNodes+=nKnown;knownOut+=oKnown;totalOut+=oAll;if(oAll>0&&oAll==oKnown)full++;
            pop+=entries.Count;reps++;
            Console.WriteLine($"{tree} {d.Entry.ReferenceName} {nKnown}/{nAll} nodes {oKnown}/{oAll} outputs {(error??"")}");
            rows.Add(new{tree,representative=d.Entry.ReferenceName,catalogEntries=entries.Count,nodes=nAll,knownNodes=nKnown,outputs=oAll,knownOutputs=oKnown,unknownNodes=missing,unknownOutputs=omittedOutputs,error});
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
        File.WriteAllText(report,JsonSerializer.Serialize(new{catalogEntries=pop,representatives=reps,totalNodes,knownNodes,totalOut,knownOut,completeOutputGraphs=full,rows},new JsonSerializerOptions{WriteIndented=true}));
        File.WriteAllText(report+".audit",JsonSerializer.Serialize(audits,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"Catalog={pop}, graphs={reps}, native default nodes={knownNodes}/{totalNodes}, outputs={knownOut}/{totalOut}, complete output graphs={full}/{reps}.");
        return 0;
    }
}