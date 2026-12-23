using System.Globalization;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal sealed partial class Stm32OfficialWindow
{
    // CubeMX only documents an hclk frequency target in its clock CLI. Writing a
    // *_Freq_Value to the IOC can change the reported number without reprogramming a
    // divider. Instead replay actual upstream settings on an isolated official model
    // and adopt only solutions whose resulting official frequency matches the target.
    private async Task ResolveClockTargetAsync(Stm32OfficialClockGraph graph,
        IReadOnlyList<Stm32OfficialParameter> parameters, Stm32OfficialClockNode output, string parameter, double hz)
    {
        if(project is null || busy || !double.IsFinite(hz) || hz<=0)return;
        using var cancel=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        operation=cancel; SetBusy(true);
        var baseline=Stm32OfficialProjectStore.Clone(project);
        string before=Stm32OfficialProjectStore.Fingerprint(baseline);
        try
        {
            SetStatus("正在用本机 STM32CubeMX 求解 "+output.Id+"；只采纳官方验证过的频率。");
            string ioc=baseline.VerifiedIoc;
            if(string.IsNullOrWhiteSpace(ioc)||before!=baseline.VerifiedFingerprint)
            {
                var initialized=await engine.ValidateAsync(baseline,cancellationToken:cancel.Token);
                if(!initialized.Succeeded){SetStatus("当前配置尚未通过官方校验，目标频率未应用。");return;}
                ioc=initialized.Ioc;
            }
            var values=new Dictionary<string,string>(Stm32IocDocument.Parse(ioc),StringComparer.OrdinalIgnoreCase);
            if(ClockHz(values,parameter,out double current) && SameFrequency(current,hz))
            {SetStatus("官方配置已经是所需频率。");return;}
            var candidates=ClockTargetCandidates(graph,parameters,output,parameter,hz,values).ToList();
            for(int i=0;i<candidates.Count;i++)
            {
                var change=candidates[i];
                SetStatus($"正在用官方引擎验证 {output.Id}：{change.Target}={change.Value}（{i+1}/{candidates.Count}）…");
                var trial=Stm32OfficialProjectStore.Clone(baseline); trial.Actions.Add(change);
                var run=await engine.ValidateAsync(trial,cancellationToken:cancel.Token);
                if(!run.Succeeded)continue;
                var result=new Dictionary<string,string>(Stm32IocDocument.Parse(run.Ioc),StringComparer.OrdinalIgnoreCase);
                if(!ClockHz(result,parameter,out var actual)||!SameFrequency(hz,actual))continue;
                if(project is null || Stm32OfficialProjectStore.Fingerprint(project)!=before)
                {SetStatus("工程已变化，未应用先前的求解结果。");return;}
                undo.Push(Stm32OfficialProjectStore.Clone(project));redo.Clear();
                project.Actions.Add(change);
                project.VerifiedIoc=run.Ioc; project.VerifiedFingerprint=Stm32OfficialProjectStore.Fingerprint(project);
                dirty=true; lastLog=run.Log;lastErrors=run.Errors;
                SetStatus($"{output.Id} 已由官方引擎验证：{actual:0.###} Hz（{change.Target} = {change.Value}）。");
                return;
            }
            SetStatus("未找到可验证的精确频率，原配置未改。请调整本分支的时钟源或分频后再试。");
        }
        catch(OperationCanceledException){SetStatus("已停止时钟求解，原配置未改。");}
        catch(Exception ex){SetStatus("官方时钟求解失败，原配置未改："+ex.Message);}
        finally{operation=null;SetBusy(false);RefreshWorkspace();}
    }

    private static bool SameFrequency(double a,double b)=>Math.Abs(a-b)<=Math.Max(0.01,Math.Abs(b)*1e-9);
    private static string? ClockRaw(IReadOnlyDictionary<string,string> values,string key) =>
        values.TryGetValue("RCC."+key,out var raw)&&raw.Length>0?raw:
        values.TryGetValue("RCC."+key+".Ext",out raw)&&raw.Length>0?raw:null;
    private static bool ClockNumber(string? raw,out double n)=>
        double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out n)&&double.IsFinite(n);
    private static bool ClockHz(IReadOnlyDictionary<string,string> values,string key,out double hz)=>ClockNumber(ClockRaw(values,key),out hz);

    internal static IEnumerable<Stm32OfficialAction> ClockTargetCandidates(Stm32OfficialClockGraph graph,
        IReadOnlyList<Stm32OfficialParameter> parameters,Stm32OfficialClockNode output,string name,double requested,
        IReadOnlyDictionary<string,string> values)
    {
        static string Num(double v)=>v.ToString("0.#########",CultureInfo.InvariantCulture);
        static Stm32OfficialAction Hclk(double target)=>new(Stm32OfficialActionKind.Clock,"hclk","HCLKFreq_Value",Num(target/1e6),Num(target));
        if(name.Equals("HCLKFreq_Value",StringComparison.OrdinalIgnoreCase))
        {yield return Hclk(requested);yield break;}
        if(!ClockHz(values,name,out var current)||current<=0||requested<=0)yield break;
        var profiles=parameters.GroupBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.FirstOrDefault(p=>p.Conditions.Count==0)??g.First(),StringComparer.OrdinalIgnoreCase);
        var nodes=graph.Nodes.ToDictionary(n=>n.Id,StringComparer.OrdinalIgnoreCase);
        var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue=new Queue<Stm32OfficialClockNode>();queue.Enqueue(output);
        int attempts=0;
        while(queue.Count>0&&attempts<3)
        {
            var n=queue.Dequeue();if(!visited.Add(n.Id))continue;
            var refs=n.Parameter.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            var p=refs.Select(k=>profiles.GetValueOrDefault(k)).FirstOrDefault(x=>x is not null);
            string kind=n.Kind.ToLowerInvariant();
            if(p is not null && kind is "devisor" or "multiplicator" or "multiplicatorfrac")
            {
                var raw=ClockRaw(values,p.Name)??p.DefaultValue;
                var choice=p.Choices.FirstOrDefault(c=>c.Value.Equals(raw,StringComparison.OrdinalIgnoreCase));
                if(ClockNumber(choice?.Label??raw,out var old) && old>0)
                {
                    double factor=kind=="devisor"?old*current/requested:old*requested/current;
                    var opt=p.Choices.FirstOrDefault(c=>ClockNumber(c.Label,out var v)&&SameFrequency(v,factor));
                    bool allowed=p.Choices.Count==0||opt is not null;
                    if(p.Type.Contains("int",StringComparison.OrdinalIgnoreCase)&&Math.Abs(factor-Math.Round(factor))>1e-7)allowed=false;
                    if((ClockNumber(p.Minimum,out var min)&&factor<min)||(ClockNumber(p.Maximum,out var max)&&factor>max))allowed=false;
                    if(allowed&&double.IsFinite(factor)&&factor>0)
                    {
                        attempts++;yield return new(Stm32OfficialActionKind.Clock,p.Name,p.Name,Num(factor),opt?.Value??Num(factor));
                    }
                }
            }
            var inputs=n.Inputs.Where(i=>i.From.Length>0).ToArray();
            if(inputs.Length>1)
            {
                var selected=p is null?null:ClockRaw(values,p.Name)??p.DefaultValue;
                inputs=inputs.Where(i=>i.RefValue.Length>0&&i.RefValue.Equals(selected,StringComparison.OrdinalIgnoreCase)).ToArray();
            }
            foreach(var input in inputs)if(nodes.TryGetValue(input.From,out var prev))queue.Enqueue(prev);
        }
        // Some direct outputs share HCLK but have no divider of their own.
        // A trial can only be committed after the official model recomputes this output.
        if(visited.Any(id=>nodes.TryGetValue(id,out var n)&&n.Parameter.Split(',').Any(p=>p.Trim().Equals("HCLKFreq_Value",StringComparison.OrdinalIgnoreCase)))
            && ClockHz(values,"HCLKFreq_Value",out var oldHclk) && oldHclk>0)
            yield return Hclk(oldHclk*requested/current);
    }
}
