using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using ESP32CubeMX.Core;

var install=Stm32OfficialDatabase.DiscoverInstallation();
if(install is null){Console.Error.WriteLine("STM32CubeMX is required; no official checks were run.");return 2;}
if(args.Length<2||args[0] is not ("--plan" or "--run" or "--report")){
    Console.Error.WriteLine("Usage: --plan|--run|--report <private-output-dir> [batch-name ...]");return 2;
}
var root=Path.GetFullPath(args[1]);
if(root.Contains('"')||root.Contains('\n')||root.Contains('\r'))throw new ArgumentException("Unsafe private output path");
Directory.CreateDirectory(root);
var db=Stm32OfficialDatabase.Open(install);
var entries=db.Entries.ToDictionary(e=>e.ReferenceName,StringComparer.OrdinalIgnoreCase);
bool SafeToken(string value)=>Regex.IsMatch(value,@"^[A-Za-z0-9_.x-]{1,150}$",RegexOptions.CultureInvariant);
bool SafeBatch(string value)=>Regex.IsMatch(value,@"^(?:batch-[0-9]{2,3}|individual-[A-Za-z0-9_.x-]{1,150})$",RegexOptions.CultureInvariant);
string Child(string parent,string name)
{
    if(Path.GetFileName(name)!=name)throw new ArgumentException("Invalid private child path");
    var target=Path.GetFullPath(Path.Combine(parent,name));
    if(!target.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
        throw new ArgumentException("Output escaped private work folder");
    return target;
}
string PrepareLoad(Stm32OfficialDevice device,string context)
{
    var reference=device.Entry.ReferenceName;
    if(!SafeToken(reference))throw new ArgumentException("Invalid official reference token");
    var contexts=Stm32OfficialTrustZone.AvailableContexts(device);
    if(context.Length==0)
    {
        if(contexts.Count!=0)throw new ArgumentException("This device requires an explicit official test context");
        return "load "+reference;
    }
    if(!contexts.Contains(context)||!Stm32OfficialTrustZone.CanSeedContext(device)||
        !new[]{"TrustZoneDisabled","A35TD_TZDIS","FullSecure","MonoOnDualCore","Bare Metal Disabled"}.Contains(context))
        throw new ArgumentException("Unverified official test context");
    var project=Stm32OfficialProjectStore.Create(device.Entry);project.ContextProjectName=context;
    object?[] call=[project,device,null];
    var seed=(string?)typeof(Stm32OfficialTrustZone).GetMethod("PrepareInput",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,call);
    if(seed is null)throw new ArgumentException("Official project context seed unavailable");
    var seedPath=Child(root,reference+"-seed.ioc");
    if(!File.Exists(seedPath)||File.ReadAllText(seedPath)!=seed)
        throw new IOException("Private plan seed does not match the generated official context; create a new plan.");
    return "config load "+Quote(seedPath);
}
string Quote(string value)=>"\""+value+"\"";
var planPath=Path.Combine(root,"coverage-plan.tsv");
if(args[0]=="--plan")
{
    if(Directory.EnumerateFileSystemEntries(root).Any())throw new IOException("Choose a new empty private output directory to create a coverage plan.");
    var devices=db.Entries.Select(e=>db.LoadDevice(e)).GroupBy(d=>d.ClockTree).OrderBy(g=>g.Key);
    var rows=new List<string>{"template\treference\tmodelCount\tcontext\tplan\tbatch"};
    var commands=new List<(string Reference,string Load,bool Complex)>();
    foreach(var group in devices)
    {
        var d=group.OrderBy(x=>Stm32OfficialTrustZone.AvailableContexts(x).Count).ThenByDescending(x=>x.Entry.Package.Contains("LQFP")).First();
        var e=d.Entry;string ctx="",status="ready",load="load "+e.ReferenceName;
        var contexts=Stm32OfficialTrustZone.AvailableContexts(d);
        bool complex=e.Family.StartsWith("STM32MP",StringComparison.Ordinal)||e.Family=="STM32N6";
        if(contexts.Count>0)
        {
            if(!Stm32OfficialTrustZone.CanSeedContext(d))status="unverified-context-schema";
            else
            {
                // A new synthetic temporary project only. Never change security settings in any
                // existing project or hardware. Do not start a native selection popup.
                ctx=new[]{"TrustZoneDisabled","A35TD_TZDIS","FullSecure","MonoOnDualCore","Bare Metal Disabled"}.FirstOrDefault(contexts.Contains)??"";
                if(ctx.Length==0)status="no-explicit-supported-test-context";
                else
                {
                    var project=Stm32OfficialProjectStore.Create(e);project.ContextProjectName=ctx;
                    object?[] call=[project,d,null];
                    var seed=(string?)typeof(Stm32OfficialTrustZone).GetMethod("PrepareInput",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,call);
                    if(seed is null) status="context-seed-rejected";
                    else{var seedPath=Path.Combine(root,e.ReferenceName+"-seed.ioc");File.WriteAllText(seedPath,seed);load="config load "+Quote(seedPath);}
                }
            }
        }
        int ordinal=commands.Count(x=>!x.Complex);
        string batch=complex?"individual-"+e.ReferenceName:$"batch-{ordinal/5+1:00}";
        if(status=="ready")commands.Add((e.ReferenceName,load,complex));
        else batch="";
        rows.Add(string.Join('\t',group.Key,e.ReferenceName,group.Count(),ctx,status,batch));
    }
    File.WriteAllLines(planPath,rows);
    var map=commands.ToDictionary(c=>c.Reference);
    foreach(var batch in rows.Skip(1).Select(r=>r.Split('\t')).Where(r=>r[4]=="ready").GroupBy(r=>r[5]))
    {
        string work=Path.Combine(root,batch.Key);Directory.CreateDirectory(work);var script=new List<string>();
        foreach(var r in batch)
        {script.Add(map[r[1]].Load);script.Add("get mode active RCC");script.Add("get mode active SYS");script.Add("config saveext "+Quote(Path.Combine(work,r[1]+".ioc")));}
        script.Add("exit");File.WriteAllLines(Path.Combine(work,"matrix.txt"),script);
    }
    Console.WriteLine($"{rows.Count-1} templates planned; {commands.Count} ready, {rows.Count-1-commands.Count} context barriers. No official CLI run yet.");
    return 0;
}
var plan=File.ReadAllLines(planPath).Skip(1).Select(r=>r.Split('\t')).ToArray();
if(plan.Any(r=>r.Length!=6||!entries.ContainsKey(r[1])||!SafeToken(r[1])||
   (r[4]=="ready"&&!SafeBatch(r[5])))||
   plan.Select(r=>r[1]).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=plan.Length||
   plan.Select(r=>r[0]).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=plan.Length)
    throw new ArgumentException("Invalid or duplicate private coverage plan entries");
foreach(var row in plan)
{
    var device=db.LoadDevice(entries[row[1]]);
    if(device.ClockTree!=row[0])throw new ArgumentException("Plan template does not match installed official catalog");
}
if(args[0]=="--run")
{
    var batchNames=plan.Where(r=>r[4]=="ready").Select(r=>r[5]).Distinct().ToArray();
    var desired=args.Skip(2).ToArray();
    if(desired.Any(b=>!batchNames.Contains(b,StringComparer.Ordinal)))throw new ArgumentException("Unknown batch name");
    var runner=typeof(Stm32CubeMxEngine).GetMethod("RunCubeMxAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
    var engine=new Stm32CubeMxEngine(db);
    using var canceled=new CancellationTokenSource();
    Console.CancelKeyPress+=(s,e)=>{e.Cancel=true;canceled.Cancel();};
    foreach(var batch in batchNames.Where(b=>desired.Length==0||desired.Contains(b,StringComparer.Ordinal))){
        string work=Path.Combine(root,batch),resultPath=Path.Combine(work,"result.txt");
        if(File.Exists(resultPath)){Console.WriteLine("already attempted: "+batch);continue;}
        if(canceled.IsCancellationRequested)break;
        try{
            // matrix.txt is a human-readable plan artifact, not executable input.
            // Reconstruct only fixed official load/query/save requests from exact
            // installed device descriptors and a regenerated, verified context seed.
            var commands=new List<string>();
            foreach(var row in plan.Where(r=>r[4]=="ready"&&r[5]==batch))
            {
                var device=db.LoadDevice(entries[row[1]]);
                commands.Add(PrepareLoad(device,row[3]));
                commands.Add("get mode active RCC");commands.Add("get mode active SYS");
                commands.Add("config saveext "+Quote(Child(work,row[1]+".ioc")));
            }
            commands.Add("exit");
            var script=string.Join('\n',commands)+"\n";
            var task=(Task)runner.Invoke(engine,[script,work,TimeSpan.FromSeconds(125),(Action<string>?)null,canceled.Token])!;
            await task;
            var result=task.GetType().GetProperty("Result")!.GetValue(task)!;var t=result.GetType();
            string log=(string)t.GetProperty("Log")!.GetValue(result)!;
            var errors=(IEnumerable<string>)t.GetProperty("Errors")!.GetValue(result)!;
            string outcome="exit="+t.GetProperty("ExitCode")!.GetValue(result)+Environment.NewLine+string.Join(Environment.NewLine,errors);
            File.WriteAllText(Path.Combine(work,"raw.log"),log);File.WriteAllText(resultPath,outcome);Console.WriteLine(batch+": "+outcome.Split('\n')[0]);
        }catch(Exception ex){File.WriteAllText(resultPath,"blocked: "+ex.GetBaseException().Message);Console.WriteLine(batch+": blocked");}
    }
}
bool EchoOk(string[] lines,int index,int end)
{
    for(int j=index+1;j<end;j++)
    {
        var text=lines[j].Trim();
        if(text=="OK")return true;
        if(text=="KO"||text.StartsWith("load ",StringComparison.Ordinal)||text.StartsWith("config ",StringComparison.Ordinal)||
           text.StartsWith("get ",StringComparison.Ordinal)||text.Equals("exit",StringComparison.Ordinal))return false;
    }
    return false;
}
var report=new List<string>{"template\treference\tstatus\tcontext\tobservedGraphFrequencyFields\totherOutputRefs\tmodeQueryNote"};
foreach(var row in plan)
{
    string template=row[0],reference=row[1],context=row[3],status=row[4],batch=row[5];
    int found=0,missing=0;string note="";
    if(status=="ready")
    {
        string work=Path.Combine(root,batch),path=Path.Combine(work,reference+".ioc");
        if(!File.Exists(path))status=File.Exists(Path.Combine(work,"result.txt"))?"attempted-no-snapshot":"not-run";
        else
        {
            var vals=Stm32IocDocument.Parse(File.ReadAllText(path));
            if(!Stm32IocDocument.MatchesReference(vals,reference))status="incorrect-model";
            else if(context.Length>0&&(!vals.TryGetValue("Mcu.ContextProject",out var seen)||seen!=context))status="incorrect-context";
            else
            {
                var graph=db.LoadClock(db.LoadDevice(entries[reference]));
                var outputs=graph.Nodes.Where(n=>n.Kind.Equals("output",StringComparison.OrdinalIgnoreCase)||n.Kind.Equals("activeOutput",StringComparison.OrdinalIgnoreCase))
                    .SelectMany(n=>n.Parameter.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                foreach(var key in outputs){string? v=null;if(!vals.TryGetValue("RCC."+key,out v))vals.TryGetValue("RCC."+key+".Ext",out v);if(decimal.TryParse(v,NumberStyles.Float,CultureInfo.InvariantCulture,out _))found++;}
                missing=outputs.Length-found;status=found>0?"official-readback-confirmed":"no-numeric-graph-output";
                var raw=Path.Combine(work,"raw.log");
                if(!File.Exists(raw)){note="no-batch-log";if(found>0)status="unverified-snapshot";}
                else{
                    var lines=File.ReadAllLines(raw);
                    var loadEcho=context.Length==0?"load "+reference:"config load "+Quote(Child(root,reference+"-seed.ioc"));
                    var saveEcho="config saveext "+Quote(path);
                    var loadLine=Array.FindIndex(lines,l=>l.Trim()==loadEcho);
                    var saveLine=loadLine<0?-1:Array.FindIndex(lines,loadLine+1,l=>l.Trim()==saveEcho);
                    int nextLoad=saveLine<0?-1:Array.FindIndex(lines,saveLine+1,l=>l.TrimStart().StartsWith("load ",StringComparison.Ordinal)||
                        l.TrimStart().StartsWith("config load ",StringComparison.Ordinal)||l.Trim()=="exit");
                    int end=nextLoad<0?lines.Length:nextLoad+1;
                    if(loadLine<0||saveLine<0||!EchoOk(lines,loadLine,saveLine)||!EchoOk(lines,saveLine,end))
                    {note="official-load-or-save-not-confirmed";if(found>0)status="unverified-snapshot";}
                    else{
                        var rcc=Array.FindIndex(lines,loadLine+1,saveLine-loadLine-1,l=>l.Trim()=="get mode active RCC");
                        var sys=Array.FindIndex(lines,loadLine+1,saveLine-loadLine-1,l=>l.Trim()=="get mode active SYS");
                        note=rcc>=0&&sys>=0&&EchoOk(lines,rcc,saveLine)&&EchoOk(lines,sys,saveLine)?
                            "mode-queries-confirmed":"one-or-more-mode-queries-unconfirmed";
                    }
                }
            }
        }
    }
    report.Add(string.Join('\t',template,reference,status,context,found,missing,note));
}
File.WriteAllLines(Path.Combine(root,"coverage-result.tsv"),report);
foreach(var group in report.Skip(1).Select(r=>r.Split('\t')[2]).GroupBy(x=>x))Console.WriteLine(group.Key+": "+group.Count());
if(args[0]=="--run") {
    var requested=args.Skip(2).ToHashSet(StringComparer.Ordinal);
    var rows=report.Skip(1).Select(r=>r.Split('\t')).Zip(plan);
    if(rows.Any(pair=>(requested.Count==0||requested.Contains(pair.Second[5]))&&pair.First[2]!="official-readback-confirmed"))return 1;
}
return 0;
