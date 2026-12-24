using ESP32CubeMX.Core;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
// Data-only audit of the installed, official source. The product condition evaluator selects active variants; the separate XML projection compares their topology. It does not claim to replace official GUI/CLI tests.
var install=Stm32OfficialDatabase.DiscoverInstallation(); if(install is null){Console.Error.WriteLine("STM32CubeMX database not installed; no audit was run."); return 2;} var db=Stm32OfficialDatabase.Open(install);
int lockChecks=OfficialClockLockChecks.Run(db);Console.WriteLine($"{lockChecks} clock security-lock checks passed.");if(args.Contains("--locks-only",StringComparer.Ordinal)){return 0;}
string path=Path.GetFullPath(args.FirstOrDefault()??Path.Combine(Path.GetTempPath(),"ESP32CubeMX-clock-audit-"+Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(path);
string Hash(IEnumerable<string> lines)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",lines))))[..24];
string A(XElement e,string n)=>((string?)e.Attribute(n)??"").Trim();
int Position(XElement e,string n)=>int.TryParse(A(e,n),System.Globalization.NumberStyles.Integer,System.Globalization.CultureInfo.InvariantCulture,out var v)?v:0;
bool Flag(XElement e,string n)=>A(e,n).Equals("true",StringComparison.OrdinalIgnoreCase)||A(e,n)=="1";
string C(XElement e)=>string.Join("&",e.Elements().Where(x=>x.Name.LocalName=="Condition").Select(x=>A(x,"Expression")).Where(x=>x.Length>0));
var sourceCache=new Dictionary<string,XDocument>();
var cond=typeof(Stm32OfficialDatabase).GetMethod("EvaluateClockCondition",BindingFlags.NonPublic|BindingFlags.Static)!;
bool? Eval(string expression,Stm32OfficialDevice d,IReadOnlyDictionary<string,bool>? flags=null)=>expression==""?true:(bool?)cond.Invoke(null,[expression,d,flags]);
var models=new List<string>{"reference\tfamily\tline\tpackage\tdie\ttemplate\tnodes\tlabels\tedges\tbuttons\tlayers\tclockHash\tparameterHash\tmissingRefs\tunknownConditionCount\tstructuralFlags"};
var errors=new List<string>();var advisories=new Dictionary<string,(int Count,string Example)>();
void Add(string key,string sample){if(advisories.TryGetValue(key,out var x))advisories[key]=(x.Count+1,x.Example);else advisories[key]=(1,sample);}
var variants=new Dictionary<string,List<string>>();var templateSet=new HashSet<string>();var missingBindings=new Dictionary<string,(int,string)>();
var allRefs=new HashSet<string>();var ctxVariants=new List<string>{"reference\tscope\tclockHash\tnodes\tlabels\tlayers"};
long nodesTotal=0,labelsTotal=0,edgesTotal=0,lockTotal=0;int ok=0,contexts=0,lockDevices=0;
foreach(var entry in db.Entries){
 try {
 var d=db.LoadDevice(entry);var g=db.LoadClock(d);var refname=entry.ReferenceName; var flags=new List<string>();
 if(!File.Exists(g.SourceFile)||!File.Exists(g.BackgroundImagePath)||g.Nodes.Count==0||g.Labels?.Count==0){errors.Add(refname+" missing template/art/nodes");continue;}
 if(!sourceCache.TryGetValue(g.SourceFile,out var xml))sourceCache[g.SourceFile]=xml=XDocument.Load(g.SourceFile);
 templateSet.Add(Path.GetFileName(g.SourceFile));
 var parts=xml.Root!.Descendants().Where(x=>x.Name.LocalName is "Element" or "Label" or "BButton" or "Background").ToArray();
 var predicates=parts.Select(C).Distinct().ToDictionary(c=>c,c=>Eval(c,d));
 var unknown=predicates.Where(x=>x.Value==null).Select(x=>x.Key).ToArray();
 foreach(var u in unknown)Add("unknownCondition:"+u,refname);
 var rawNodes=parts.Where(x=>x.Name.LocalName=="Element" && A(x,"id").Length>0 && predicates[C(x)]!=false).ToArray();
 var rawMap=rawNodes.GroupBy(n=>A(n,"id"),StringComparer.OrdinalIgnoreCase).ToDictionary(x=>x.Key,x=>x.ToArray(),StringComparer.OrdinalIgnoreCase);
 var byId=g.Nodes.ToDictionary(n=>n.Id,StringComparer.OrdinalIgnoreCase); if(g.Nodes.Any(n=>n.LockParameter.Length>0))lockDevices++;
 if(!byId.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(rawMap.Keys))flags.Add("nodeIdSet");
 foreach(var n in g.Nodes){
   if(!rawMap.TryGetValue(n.Id,out var rs))continue;
   if(!rs.Any(r=>A(r,"type").Equals(n.Kind,StringComparison.OrdinalIgnoreCase) && A(r,"refParameter")==n.Parameter && A(r,"refEnable")==n.Enable && int.TryParse(A(r,"x"),out var x)&&int.TryParse(A(r,"y"),out var y)&&x==n.X&&y==n.Y&&A(r,"orientation")==n.Orientation&&Flag(r,"isKey")==n.IsKey))flags.Add("nodeProjection:"+n.Id);
   var ri=rs.SelectMany(r=>r.Elements().Where(x=>x.Name.LocalName=="Input")).Select(x=>(A(x,"signalId"),A(x,"from"),A(x,"refValue"))).ToHashSet();
   var gi=n.Inputs.Select(x=>(x.Signal,x.From,x.RefValue)).ToHashSet();
   if(!ri.SetEquals(gi))flags.Add("inputEdges:"+n.Id);
   var ro=rs.SelectMany(r=>r.Elements().Where(x=>x.Name.LocalName=="Output")).Select(x=>A(x,"to")).Where(x=>x.Length>0).ToHashSet();
   if(!ro.SetEquals(n.Outputs))flags.Add("outputEdges:"+n.Id);
   var rawLocks=rs.SelectMany(r=>A(r,"refLock").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)).ToHashSet(StringComparer.OrdinalIgnoreCase);
   if(!rawLocks.SetEquals(n.LockParameter.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)))flags.Add("refLock:"+n.Id);
   if(rawLocks.Count>0)lockTotal++;
   if(rs.Any(r=>Flag(r,"isTZRes"))!=n.IsTrustZoneResource)flags.Add("isTZRes:"+n.Id);
   var rawSecure=rs.SelectMany(r=>A(r,"refSecure").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)).ToHashSet(StringComparer.OrdinalIgnoreCase);
   if(!rawSecure.SetEquals(n.SecureParameter.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)))flags.Add("refSecure:"+n.Id);
   var rawConnections=rs.SelectMany(r=>r.Elements().Where(x=>x.Name.LocalName=="Output")).Where(x=>A(x,"to").Length>0).Select(x=>(A(x,"signalId"),A(x,"to"))).ToHashSet();
   if(!rawConnections.SetEquals((n.OutputConnections??[]).Select(x=>(x.Signal,x.To))))flags.Add("outputSignal:"+n.Id);
   foreach(var i in n.Inputs.Where(i=>i.From.Length>0&&!byId.ContainsKey(i.From)))Add("inputToFiltered:"+Path.GetFileName(g.SourceFile)+":"+n.Id+"<-"+i.From,refname);
   foreach(var o in n.Outputs.Where(o=>!byId.ContainsKey(o)))Add("outputToFiltered:"+Path.GetFileName(g.SourceFile)+":"+n.Id+"->"+o,refname);
 }
 var rawLabel=parts.Where(x=>x.Name.LocalName=="Label" && predicates[C(x)]!=false).ToArray();
 var rawButton=parts.Where(x=>x.Name.LocalName=="BButton"&&predicates[C(x)]!=false).ToArray();
 var rawBg=parts.Where(x=>x.Name.LocalName=="Background"&&predicates[C(x)]==true).ToArray();
 if(rawLabel.Length!=(g.Labels?.Count??0)||rawButton.Length!=(g.Buttons?.Count??0)||rawBg.Length!=(g.Backgrounds?.Count??0))flags.Add("visualCounts");
   var sourceLabels=rawLabel.Select(x=>(A(x,"id"),A(x,"type"),A(x,"text"),Position(x,"posX"),Position(x,"posY"),A(x,"refEnable"),C(x))).ToArray();
   var parsedLabels=(g.Labels??[]).Select(x=>(x.Id,x.Kind,x.Text,x.X,x.Y,x.Enable,x.Condition)).ToArray();
   if(!sourceLabels.SequenceEqual(parsedLabels))flags.Add("labelProjection");
   var sourceButtons=rawButton.Select(x=>(A(x,"id"),A(x,"text"),A(x,"refParameter"),Position(x,"x"),Position(x,"y"),C(x))).ToArray();
   var parsedButtons=(g.Buttons??[]).Select(x=>(x.Id,x.Text,x.Parameter,x.X,x.Y,x.Condition)).ToArray();
   if(!sourceButtons.SequenceEqual(parsedButtons))flags.Add("buttonProjection");
   var sourceLayers=rawBg.Select(x=>(A(x,"name"),A(x,"imageName"),Position(x,"x"),Position(x,"y"),C(x))).ToArray();
   var parsedLayers=(g.Backgrounds??[]).Select(x=>(x.Name,x.ImageName,x.X,x.Y,x.Condition)).ToArray();
   if(!sourceLayers.SequenceEqual(parsedLayers))flags.Add("layerProjection");
 foreach(var bg in (g.Backgrounds??[]))if(!File.Exists(bg.ImagePath))flags.Add("badArtwork:"+bg.ImageName);
 if(flags.Count>0)errors.Add(refname+" "+string.Join(",",flags.Distinct()));
 var profile=d.Peripherals.FirstOrDefault(x=>x.Instance=="RCC") is { } rcc?db.LoadProfile(rcc):null;
 var parNames=(profile?.Parameters??[]).Select(x=>x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
 var bindings=g.Nodes.SelectMany(n=>n.Parameter.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Select(p=>(n.Kind,n.Id,Name:p))).ToArray();
 int absent=0;
 foreach(var b in bindings){allRefs.Add(b.Name);if(parNames.Contains(b.Name))continue;absent++;var key=Path.GetFileName(g.SourceFile)+":"+b.Kind+":"+b.Id+":"+b.Name; if(missingBindings.TryGetValue(key,out var z))missingBindings[key]=(z.Item1+1,z.Item2);else missingBindings[key]=(1,refname);}
 string GraphHash(Stm32OfficialClockGraph v)=>Hash(v.Nodes.Select(n=>$"N|{n.Id}|{n.Kind}|{n.Parameter}|{n.Enable}|{n.X}|{n.Y}|{n.Orientation}|{n.IsKey}|{n.Condition}|{n.LockParameter}|{n.IsTrustZoneResource}|{n.SecureParameter}|{string.Join(';',(n.OutputConnections??[]).Select(c=>$"{c.Signal}:{c.To}"))}|{string.Join(';',n.Inputs.Select(i=>$"{i.Signal}:{i.From}:{i.RefValue}"))}|{string.Join(';',n.Outputs)}").Concat((v.Labels??[]).Select(l=>$"L|{l.Id}|{l.Kind}|{l.Text}|{l.X}|{l.Y}|{l.Enable}|{l.Condition}")).Concat((v.Buttons??[]).Select(b=>$"B|{b.Id}|{b.Parameter}|{b.X}|{b.Y}|{b.Condition}")).Concat((v.Backgrounds??[]).Select(b=>$"V|{b.Name}|{b.ImageName}|{b.X}|{b.Y}|{b.Condition}")));
 var gh=GraphHash(g);
 var ph=Hash((profile?.Parameters??[]).Where(p=>bindings.Any(b=>b.Name.Equals(p.Name,StringComparison.OrdinalIgnoreCase))).Select(p=>$"{p.Name}|{p.Type}|{p.DefaultValue}|{p.Minimum}|{p.Maximum}|{p.Unit}|{p.Display}|{string.Join(';',p.Conditions)}|{string.Join(';',p.Choices.Select(c=>$"{c.Value}:{c.Label}:{c.Condition}"))}"));
 var vkey=Path.GetFileName(g.SourceFile)+"|"+gh+"|"+ph;
 if(!variants.TryGetValue(vkey,out var v))variants[vkey]=v=[];v.Add(refname);
 int edges=g.Nodes.Sum(n=>n.Inputs.Count+n.Outputs.Count);nodesTotal+=g.Nodes.Count;labelsTotal+=g.Labels?.Count??0;edgesTotal+=edges;ok++;
 models.Add(string.Join("\t",new object?[]{refname,entry.Family,entry.Line,entry.Package,d.Properties.GetValueOrDefault("Die"),Path.GetFileName(g.SourceFile),g.Nodes.Count,g.Labels?.Count,edges,g.Buttons?.Count,g.Backgrounds?.Count,gh,ph,absent,unknown.Length,string.Join(',',flags.Distinct())}));
 // Explicitly enumerate alternate context flag variants when source uses them, and fingerprint the actual loaded graphs separately.
 foreach(var scope in new[]{("secure", "S_SECURE"),("lpbam","S_LPBAM_CONF")})if(predicates.Keys.Any(k=>k.Contains(scope.Item2,StringComparison.Ordinal))){
 var scoped=db.LoadClock(d,new Dictionary<string,bool>{{scope.Item2,true},{scope.Item2=="S_SECURE"?"S_LPBAM_CONF":"S_SECURE",false}});contexts++;
 ctxVariants.Add(string.Join("\t",refname,scope.Item1,GraphHash(scoped),scoped.Nodes.Count,scoped.Labels?.Count,scoped.Backgrounds?.Count));
 }
 }catch(Exception ex){errors.Add(entry.ReferenceName+": "+ex.GetType().Name+" "+ex.Message);}
}
File.WriteAllLines(Path.Combine(path,"per-device.tsv"),models);
File.WriteAllLines(Path.Combine(path,"context-variants.tsv"),ctxVariants);
File.WriteAllLines(Path.Combine(path,"groups.tsv"),new[]{"template|graphHash|parameterHash\tcount\trepresentative\tdevices"}.Concat(variants.OrderBy(x=>x.Key).Select(x=>$"{x.Key}\t{x.Value.Count}\t{x.Value[0]}\t{string.Join(',',x.Value)}")));
File.WriteAllLines(Path.Combine(path,"structural-flags.txt"),errors);
File.WriteAllLines(Path.Combine(path,"advisory.tsv"),advisories.OrderByDescending(x=>x.Value.Count).Select(x=>$"{x.Value.Count}\t{x.Value.Example}\t{x.Key}"));
File.WriteAllLines(Path.Combine(path,"binding-gaps.tsv"),missingBindings.OrderByDescending(x=>x.Value.Item1).Select(x=>$"{x.Value.Item1}\t{x.Value.Item2}\t{x.Key}"));
Console.WriteLine($"Total models={db.Entries.Count}, loaded={ok}, templates={templateSet.Count}, nodes={nodesTotal}, labels={labelsTotal}, input+output edge records={edgesTotal}, topology+parameter signature groups={variants.Count}, context variants examined={contexts}, structural flagged records={errors.Count}, advisory classes={advisories.Count}, unique refParameter names={allRefs.Count}, raw reference names without exact profile names={missingBindings.Count}, devices with actual locks={lockDevices}, resolved lock-node rows={lockTotal}");
foreach(var e in errors.Take(12))Console.WriteLine("STRUCTURAL "+e);
foreach(var a in advisories.Where(x=>x.Key.StartsWith("unknownCondition:")).OrderByDescending(x=>x.Value.Count).Take(12))Console.WriteLine($"UNKNOWN {a.Value.Count} {a.Value.Example}: {a.Key}");

return errors.Count==0&&ok==db.Entries.Count?0:1;
