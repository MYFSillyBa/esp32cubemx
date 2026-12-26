using ESP32CubeMX.Core;
using System.Text.Json;

// This fixture is invented, not copied from a vendor DFP. It checks default
// tokens, independently recomputed readouts, ambiguous data and fractional PLL.
const string fixture="""
{"tree":{"id":"synthetic","schema_version":"1.0.0","elements":[
{"id":"src","type":"fixedSource","default":16000000,"value":16000000,"outputTargets":["div","mux"]},
{"id":"ext","type":"variableSource","default":8000000,"value":8000000,"outputTargets":["mux"],"actions":[{"type":"enable","condition":"externalReady"}]},
{"id":"div","type":"divider","default":2,"value":4,"oneOf":[{"const":2},{"const":4}],"outputTargets":["mult"]},
{"id":"frac","type":"fractionalValue","default":4096,"value":4096,"max":8191,"fracDivisor":{"base":2,"power":13},"multiplicatorFactor":["mult"],"outputTargets":["mult"]},
{"id":"mult","type":"multiplier","default":10,"value":10,"outputTargets":["pllOut"]},
{"id":"pllOut","type":"editableValue","default":123,"value":456},
{"id":"mux","type":"multiplexor","default":"ext-id","value":0,"possible_Input":[{"input_Id":"src-id","from":"src"},{"input_Id":"ext-id","from":"ext","available":false}],"outputTargets":["muxOut"]},
{"id":"muxOut","type":"editableValue","default":8000000,"value":8000000},
{"id":"missing","type":"editableValue","default":54321,"value":54321},
{"id":"unknown","type":"unverifiedFutureOperation","default":1,"value":1},
{"id":"orphan","type":"multiplexor","default":"fake","value":0,"possible_Input":[{"input_Id":"fake","from":"src"}]},
{"id":"cycle1","type":"divider","default":2,"value":2,"outputTargets":["cycle2"]},
{"id":"cycle2","type":"divider","default":2,"value":2,"outputTargets":["cycle1"]}
]}}
""";
using var doc=JsonDocument.Parse(fixture);
var snapshot=Stm32Hal2Clock.Parse(doc.RootElement);
int checks=0;void Check(bool pass,string label){if(!pass)throw new InvalidDataException(label);checks++;}
var n=snapshot.Nodes.ToDictionary(x=>x.Id);
Check(n["div"].ComputedHz==8_000_000m&&n["div"].RequiresContext,"prefer real declared default; record disagreement with stale value");
Check(n["frac"].Fraction==0.5m&&n["frac"].ComputedHz==null,"fraction is not frequency");
Check(n["pllOut"].ComputedHz==84_000_000m&&n["pllOut"].DeclaredHz==123&&n["pllOut"].RecordedHz==456&&n["pllOut"].MatchesDeclaredFrequency==false,"derive fractional PLL independently; keep both inconsistent recorded values");
Check(n["muxOut"].ComputedHz==8_000_000&&n["muxOut"].RequiresContext,"default selector token beats stale index and conditional source remains nominal");
Check(snapshot.Edges.Count(e=>e.To=="mux"&&e.DefaultSelected==true)==1&&snapshot.Edges.Single(e=>e.To=="mux"&&e.DefaultSelected==true).From=="ext","selected edge exactly matches token");
Check(n["missing"].ComputedHz==null&&n["unknown"].ComputedHz==null&&n["orphan"].ComputedHz==null,"never use default output value as input or invent missing graph connection");
Check(n["cycle1"].ComputedHz==null&&n["cycle2"].ComputedHz==null,"cycle rejected, no recursion leak");
Check(!snapshot.CanEdit&&snapshot.Nodes.All(x=>!x.CanEdit),"unverified HAL2 writes always disabled");
Check(snapshot.Diagnostics.Any(x=>x.Code=="DeclaredFrequencyConflict")&&snapshot.Diagnostics.Any(x=>x.Code=="DefaultValueConflict")&&snapshot.Diagnostics.Any(x=>x.Code=="UnpairedMuxInput"),"explicit useful diagnostics");
var inlineTree=System.Text.Json.Nodes.JsonNode.Parse(fixture)!;
var divider=inlineTree["tree"]!["elements"]!.AsArray().Single(x=>x?["id"]?.GetValue<string>()=="div")!;
divider["outputTargets"]![0]="frac";
using var inlineDoc=JsonDocument.Parse(inlineTree.ToJsonString());
var inline=Stm32Hal2Clock.Parse(inlineDoc.RootElement).Nodes.ToDictionary(x=>x.Id);
Check(inline["frac"].Fraction==0.5m&&inline["frac"].ComputedHz==8_000_000m&&inline["pllOut"].ComputedHz==84_000_000m,"HAL2 inline M -> FRACN -> N carries input frequency and exact fraction");
var actionFixture = n["muxOut"] with {
    ComputedHz=32000m, DeclaredHz=32768m, RecordedHz=32768m, Maximum=33000m,
    Actions=[new("enable","$get('peripheral.isBound','DAC1')||$get('peripheral.isBound','DAC2')","Original source note",[])],
    ClockedInstances=["DAC1SH"]};
var detail=ESP32CubeMX.Desktop.Stm32Hal2ClockUiText.Describe(actionFixture);
Check(detail.Contains("32 kHz（32000 Hz）")&&detail.Contains("32.768 kHz（32768 Hz）")&&detail.Contains("资料频率范围")&&detail.Contains("上限 33 kHz"),"desktop clock detail separates computed/declared/limits and shows unit");
Check(detail.Contains("绑定DAC1 或 DAC2")&&detail.Contains("未判定是否满足")&&detail.Contains("$get(")&&detail.Contains("具体订货号可能裁剪"),"desktop clock detail describes guard without declaring active");
var complex=actionFixture with{Actions=[new("enable","notEvaluated() && opaque()","",[])]};
Check(ESP32CubeMX.Desktop.Stm32Hal2ClockUiText.Describe(complex).Contains("条件原文：notEvaluated() && opaque()")&&!ESP32CubeMX.Desktop.Stm32Hal2ClockUiText.Describe(complex).Contains("先在外设配置中绑定"),"opaque guard remains uninterpreted");
Check(ESP32CubeMX.Desktop.Stm32Hal2ClockUiText.Diagnostic(new("X","DeclaredLimitConflict","raw")).Contains("名义频率超出资料声明的上下限。 [DeclaredLimitConflict]"),"Chinese diagnostic retains underlying identifier");
Console.WriteLine($"Synthetic HAL2 checks: {checks} passed");

if(args.Length==0)return 0;
int graphs=0,exceptions=0,nodes=0,frequency=0,matched=0,mismatched=0,unresolved=0,computedNodes=0,structuralErrors=0,mainMismatches=0;var notes=new Dictionary<string,int>();
var rows=new List<object>();
foreach(var file in Directory.EnumerateFiles(args[0],"*_clock.json",SearchOption.AllDirectories).Order()){
    try{
        var g=Stm32Hal2Clock.Load(file);graphs++;nodes+=g.Nodes.Count;
        var outputs=g.Nodes.Where(x=>x.IsFrequencyOutput).ToArray();frequency+=outputs.Length;computedNodes+=g.Nodes.Count(x=>x.ComputedHz.HasValue);
        int m=outputs.Count(x=>x.MatchesDeclaredFrequency==true),d=outputs.Count(x=>x.MatchesDeclaredFrequency==false),u=outputs.Count(x=>!x.ComputedHz.HasValue);matched+=m;mismatched+=d;unresolved+=u;
        foreach(var note in g.Diagnostics)notes[note.Code]=notes.GetValueOrDefault(note.Code)+1;
        var distinct=g.Diagnostics.GroupBy(x=>x.Code).ToDictionary(x=>x.Key,x=>x.Count());
        structuralErrors+=g.Diagnostics.Count(x=>x.Code is "MissingOutputTarget" or "UnpairedMuxInput" or "UnpairedMuxTarget" or "UnresolvedMuxDefault" or "Cycle" or "UnsupportedNodeType" or "UnresolvedFraction");
        var main=g.Nodes.Where(x=>x.Id is "System_Clock_Frequency" or "CPU_Input_Clock" or "HCLK_Frequency" or "HCLKM_Input_Clock")
            .Select(x=>new{x.Id,x.ComputedHz,x.DeclaredHz,x.RecordedHz,x.RequiresContext}).ToArray();
        mainMismatches+=main.Count(x=>!x.ComputedHz.HasValue||x.ComputedHz!=x.DeclaredHz);
        rows.Add(new{file=Path.GetFileName(file),g.SchemaVersion,NodeCount=g.Nodes.Count,OutputCount=outputs.Length,matched=m,mismatched=d,unresolved=u,main,diagnostics=g.Diagnostics});
        Console.WriteLine($"{Path.GetFileName(file)} nodes={g.Nodes.Count} outputs={outputs.Length} matched={m} mismatch={d} unresolved={u} "+string.Join(",",distinct.Select(x=>x.Key+":"+x.Value)));
    }catch(Exception ex){exceptions++;Console.WriteLine("ERROR "+Path.GetFileName(file)+": "+ex.Message);rows.Add(new{file=Path.GetFileName(file),error=ex.Message});}
}
Console.WriteLine($"graphs={graphs} nodes={nodes} computedNodes={computedNodes} outputNodes={frequency} matched={matched} mismatched={mismatched} unresolved={unresolved} exceptions={exceptions} structuralErrors={structuralErrors} mainMismatches={mainMismatches}");
Console.WriteLine(string.Join(" ",notes.OrderBy(x=>x.Key).Select(x=>x.Key+"="+x.Value)));
if(args.Length>1)File.WriteAllText(args[1],JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));
return graphs==0||exceptions!=0||structuralErrors!=0||unresolved!=0||mainMismatches!=0?2:0;