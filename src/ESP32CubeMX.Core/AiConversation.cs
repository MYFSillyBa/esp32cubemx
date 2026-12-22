using System.Text.Json.Nodes;

namespace ESP32CubeMX.Core;

public sealed record AiActivity(string Kind,string Message,bool? Success=null);

/// <summary>A conversation with the model. Only application-provided tool functions are executed.</summary>
public sealed class AiConversation : IDisposable
{
    private AiApiClient api;
    private readonly JsonArray tools=AiToolCatalog.CreateDefinitions();
    private readonly List<JsonObject> history=[new JsonObject{{"role","system"},{"content",AiToolCatalog.SystemPrompt}}];
    private readonly Func<AiToolCall,CancellationToken,Task<AiProjectResult>> execute;
    public AiUsageCounter Usage { get; private set; }=new();
    public bool IsBusy { get; private set; }
    public event Action<AiActivity>? Activity;
    public event Action<AiUsageCounter>? UsageChanged;

    public AiConversation(AiConnectionSettings settings,Func<AiToolCall,CancellationToken,Task<AiProjectResult>> execute,HttpMessageHandler? handler=null)
    {
        settings.Validate();
        api=new AiApiClient(settings,handler);this.execute=execute;
    }

    public async Task<string> SendAsync(string input,CancellationToken token=default)
    {
        if(IsBusy)throw new InvalidOperationException("AI 正在处理上一条消息。");
        if(string.IsNullOrWhiteSpace(input))throw new ArgumentException("请输入配置需求。");
        if(input.Length>16000)throw new ArgumentException("单条消息过长，请分段发送。");
        IsBusy=true;
        // Commit conversation history only when all requested tool results have been returned to the model.
        var pending=new List<JsonObject>(history){new(){{"role","user"},{"content",input.Trim()}}};
        int executed=0;
        try
        {
            for(int round=0;round<24;round++)
            {
                token.ThrowIfCancellationRequested();
                Activity?.Invoke(new("status","正在分析工程配置…"));
                var reply=await api.CompleteAsync(pending,tools,token);
                Usage.Add(reply.Usage);UsageChanged?.Invoke(Usage);
                if(reply.FinishReason=="length")throw new InvalidOperationException("模型响应达到长度限制，请缩小本次配置范围。");
                pending.Add(reply.Message);
                if(reply.Calls.Count==0)
                {
                    string answer=reply.Message["content"]?.GetValue<string>()?.Trim()??"";
                    if(answer.Length==0)throw new InvalidDataException("模型未返回配置说明，请检查模型或 API 兼容性。");
                    history.Clear();history.AddRange(pending);return answer;
                }
                if(reply.Message["content"]?.GetValue<string>() is {Length:>0} comment)Activity?.Invoke(new("assistant",comment));
                foreach(var call in reply.Calls)
                {
                    token.ThrowIfCancellationRequested();
                    if(++executed>48)throw new InvalidOperationException("本轮工具操作数达到上限，可继续发送下一步需求。");
                    Activity?.Invoke(new("tool",ToolTitle(call.Name)));
                    AiProjectResult result;
                    try
                    {
                        if(call.Name is not ("get_catalog" or "get_project" or "inspect_hardware" or "search_datasheet" or "analyze_timing" or "design_firmware" or "simulate_firmware" or "preview_migration" or "create_project" or "apply_configuration" or "workspace_action"))result=new(false,"该操作未开放给配置助手。");
                        else result=await execute(call,token);
                    }
                    catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
                    catch(Exception ex){result=new(false,$"操作失败：{ex.Message}");}
                    Activity?.Invoke(new("result",result.Message,result.Ok));
                    pending.Add(new JsonObject{{"role","tool"},{"tool_call_id",call.Id},{"content",result.ToToolOutput()}});
                }
            }
            throw new InvalidOperationException("本轮 AI 已达到操作轮数上限，可继续提出剩余配置需求。");
        }
        finally{IsBusy=false;}
    }

    private static string ToolTitle(string name)=>name switch
    {
        "get_catalog"=>"读取芯片与 SDK 目录",
        "get_project"=>"读取当前工程",
        "inspect_hardware"=>"查阅芯片硬件资源",
        "search_datasheet"=>"检索器件手册",
        "analyze_timing"=>"分析任务时序",
        "design_firmware"=>"生成并验证业务固件",
        "simulate_firmware"=>"运行软件仿真",
        "preview_migration"=>"预览跨芯片迁移",
        "create_project"=>"创建工程",
        "apply_configuration"=>"应用并校验配置",
        "workspace_action"=>"操作配置工作台",
        _=>"检查工具调用"
    };

    public void Clear()
    {
        if(IsBusy)throw new InvalidOperationException("请先停止当前请求。");
        history.RemoveRange(1,history.Count-1);Usage=new();UsageChanged?.Invoke(Usage);
    }

    public void Reconfigure(AiConnectionSettings settings,HttpMessageHandler? handler=null)
    {
        if(IsBusy)throw new InvalidOperationException("请先停止当前请求。");
        settings.Validate();
        var next=new AiApiClient(settings,handler);
        api.Dispose();api=next;
    }

    public void Dispose()=>api.Dispose();
}
