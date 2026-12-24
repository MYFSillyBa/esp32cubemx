using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ESP32CubeMX.Core;

public sealed record AiConnectionSettings(string Endpoint="https://api.openai.com/v1",string Model="",string ApiKey="")
{
    public Uri CompletionUri()
    {
        if(!Uri.TryCreate(Endpoint.Trim(),UriKind.Absolute,out var uri)||uri.Scheme is not ("http" or "https")||uri.UserInfo.Length>0||uri.Query.Length>0||uri.Fragment.Length>0)
            throw new ArgumentException("请输入有效的 HTTP/HTTPS OpenAI 兼容 API 地址。");
        string endpoint=uri.AbsoluteUri.TrimEnd('/');
        return new Uri(endpoint.EndsWith("/chat/completions",StringComparison.OrdinalIgnoreCase)?endpoint:endpoint+"/chat/completions");
    }

    public Uri ModelsUri()
    {
        string completion=CompletionUri().AbsoluteUri;
        return new Uri(completion[..^"/chat/completions".Length]+"/models");
    }

    public bool IsConfigured=>!string.IsNullOrWhiteSpace(Model)&&Uri.TryCreate(Endpoint,UriKind.Absolute,out var uri)&&uri.Scheme is "http" or "https"&&uri.UserInfo.Length==0&&uri.Query.Length==0&&uri.Fragment.Length==0;
    public void Validate(){_ = CompletionUri();if(string.IsNullOrWhiteSpace(Model))throw new ArgumentException("请填写支持工具调用的模型名称。");}
}

public static class AiSettingsStore
{
    private static readonly byte[] Entropy=Encoding.UTF8.GetBytes("ESP32CubeMX.AI.Settings.v1");
    private sealed record SavedSettings(string Endpoint,string Model,string EncryptedKey);
    private static string SettingsPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),ProductIdentity.DataDirectoryName,"ai-settings.json");

    public static AiConnectionSettings Load()
    {
        try
        {
            if(!File.Exists(SettingsPath))return new();
            var stored=JsonSerializer.Deserialize<SavedSettings>(File.ReadAllText(SettingsPath),ProjectStore.Json);
            if(stored is null)return new();
            string key="";
            if(OperatingSystem.IsWindows()&&!string.IsNullOrEmpty(stored.EncryptedKey))
            {
                try
                {
                    byte[] clear=ProtectedData.Unprotect(Convert.FromBase64String(stored.EncryptedKey),Entropy,DataProtectionScope.CurrentUser);
                    try{key=Encoding.UTF8.GetString(clear);}
                    finally{CryptographicOperations.ZeroMemory(clear);}
                }
                catch(CryptographicException){}
                catch(FormatException){}
            }
            return new(stored.Endpoint??"",stored.Model??"",key);
        }
        catch(IOException){return new();}
        catch(UnauthorizedAccessException){return new();}
        catch(JsonException){return new();}
    }

    public static void Save(AiConnectionSettings settings)
    {
        settings.Validate();
        string encrypted="";
        if(settings.ApiKey.Length>0)
        {
            if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("当前平台不支持本机密钥加密存储。");
            byte[] clear=Encoding.UTF8.GetBytes(settings.ApiKey);
            try{encrypted=Convert.ToBase64String(ProtectedData.Protect(clear,Entropy,DataProtectionScope.CurrentUser));}
            finally{CryptographicOperations.ZeroMemory(clear);}
        }
        ProjectStore.WriteAtomically(SettingsPath,JsonSerializer.Serialize(new SavedSettings(settings.Endpoint.Trim(),settings.Model.Trim(),encrypted),ProjectStore.Json));
    }
}

public sealed record AiTokenUsage(long InputTokens,long? CachedTokens,long OutputTokens)
{
    public double? CacheRate => CachedTokens.HasValue&&InputTokens>0?100.0*CachedTokens.Value/InputTokens:null;

    public static AiTokenUsage Read(JsonElement response)
    {
        static long? Number(JsonElement obj,string name)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(name,out var value)&&value.TryGetInt64(out long n)&&n>=0?n:null;
        if(!response.TryGetProperty("usage",out var usage)||usage.ValueKind!=JsonValueKind.Object)return new(0,null,0);
        long? input=Number(usage,"prompt_tokens")??Number(usage,"input_tokens");
        long? cached=Number(usage,"prompt_cache_hit_tokens");
        if(usage.TryGetProperty("prompt_tokens_details",out var details))cached??=Number(details,"cached_tokens");
        if(usage.TryGetProperty("input_tokens_details",out var inputDetails))cached??=Number(inputDetails,"cached_tokens");
        if(input is null&&cached.HasValue&&Number(usage,"prompt_cache_miss_tokens") is long miss)input=cached.Value+miss;
        if(input is null||cached>input)cached=null;
        return new(input??0,cached,Number(usage,"completion_tokens")??Number(usage,"output_tokens")??0);
    }
}

public sealed class AiUsageCounter
{
    public long InputTokens { get; private set; }
    public long OutputTokens { get; private set; }
    public long CacheMeasuredInput { get; private set; }
    public long CachedTokens { get; private set; }
    public int Requests { get; private set; }
    public int MeasuredRequests { get; private set; }
    public AiTokenUsage? Last { get; private set; }
    public double? CacheRate=>CacheMeasuredInput>0?100.0*CachedTokens/CacheMeasuredInput:null;
    public void Add(AiTokenUsage usage)
    {
        Requests++;Last=usage;InputTokens+=usage.InputTokens;OutputTokens+=usage.OutputTokens;
        if(usage.CachedTokens is long cached){MeasuredRequests++;CacheMeasuredInput+=usage.InputTokens;CachedTokens+=cached;}
    }
}

public sealed record AiToolCall(string Id,string Name,string Arguments);
public sealed record AiReply(JsonObject Message,IReadOnlyList<AiToolCall> Calls,AiTokenUsage Usage,string FinishReason);

public sealed class AiApiClient : IDisposable
{
    private readonly AiConnectionSettings settings;
    private readonly HttpClient client;

    public AiApiClient(AiConnectionSettings settings,HttpMessageHandler? handler=null)
    {
        _=settings.CompletionUri();this.settings=settings;
        client=new HttpClient(handler??new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromMinutes(3),MaxResponseContentBufferSize=8*1024*1024};
        if(settings.ApiKey.Length>0)client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",settings.ApiKey.Trim());
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ESP32CubeMX-AI/1.0");
    }

    public async Task<AiReply> CompleteAsync(IReadOnlyList<JsonObject> messages,JsonArray? tools,CancellationToken token=default)
    {
        settings.Validate();
        var payload=new JsonObject{{"model",settings.Model.Trim()},{"messages",new JsonArray(messages.Select(message=>message.DeepClone()).ToArray())},{"stream",false}};
        if(tools is {Count:>0}){payload["tools"]=tools.DeepClone();payload["tool_choice"]="auto";}
        using var response=await client.PostAsJsonAsync(settings.CompletionUri(),payload,cancellationToken:token);
        string raw=await ReadResponseAsync(response,token);
        using var json=JsonDocument.Parse(raw);
        var root=json.RootElement;
        if(!root.TryGetProperty("choices",out var choices)||choices.ValueKind!=JsonValueKind.Array||choices.GetArrayLength()==0||!choices[0].TryGetProperty("message",out var reply))throw new InvalidDataException("AI 服务未返回有效 Chat Completions 消息。");
        var messageNode=new JsonObject{{"role","assistant"},{"content",reply.TryGetProperty("content",out var content)&&content.ValueKind==JsonValueKind.String?content.GetString():null}};
        if(reply.TryGetProperty("reasoning_content",out var reasoning)&&reasoning.ValueKind==JsonValueKind.String)messageNode["reasoning_content"]=reasoning.GetString();
        var calls=new List<AiToolCall>();
        if(reply.TryGetProperty("tool_calls",out var toolCalls)&&toolCalls.ValueKind==JsonValueKind.Array)
        {
            foreach(var call in toolCalls.EnumerateArray())
            {
                if(call.GetProperty("type").GetString()!="function")throw new InvalidDataException("AI 返回了不支持的工具调用类型。");
                var function=call.GetProperty("function");
                calls.Add(new(call.GetProperty("id").GetString()??throw new InvalidDataException("工具调用缺少 ID。"),function.GetProperty("name").GetString()??"",function.GetProperty("arguments").GetString()??"{}"));
            }
            if(calls.Count>0)messageNode["tool_calls"]=JsonNode.Parse(toolCalls.GetRawText());
        }
        string finish=choices[0].TryGetProperty("finish_reason",out var reason)&&reason.ValueKind==JsonValueKind.String?reason.GetString()??"": "";
        return new(messageNode,calls,AiTokenUsage.Read(root),finish);
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken token=default)
    {
        using var response=await client.GetAsync(settings.ModelsUri(),token);
        string raw=await ReadResponseAsync(response,token);
        using var json=JsonDocument.Parse(raw);
        if(!json.RootElement.TryGetProperty("data",out var models)||models.ValueKind!=JsonValueKind.Array)
            throw new InvalidDataException("AI 服务没有返回有效的模型列表。");
        return models.EnumerateArray().Where(m=>m.ValueKind==JsonValueKind.Object&&m.TryGetProperty("id",out var id)&&id.ValueKind==JsonValueKind.String)
            .Select(m=>m.GetProperty("id").GetString()!).Where(id=>!string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private async Task<string> ReadResponseAsync(HttpResponseMessage response,CancellationToken token)
    {
        string raw=await response.Content.ReadAsStringAsync(token);
        if(response.IsSuccessStatusCode)return raw;
        string detail="";
        try{using var doc=JsonDocument.Parse(raw);if(doc.RootElement.TryGetProperty("error",out var error)&&error.ValueKind==JsonValueKind.Object&&error.TryGetProperty("message",out var message)&&message.ValueKind==JsonValueKind.String)detail=message.GetString()??"";}catch(JsonException){}
        if(settings.ApiKey.Trim().Length>0)detail=detail.Replace(settings.ApiKey.Trim(),"[已隐藏密钥]",StringComparison.Ordinal);
        throw new HttpRequestException($"AI 服务返回 HTTP {(int)response.StatusCode}。"+(detail.Length>0?" "+detail[..Math.Min(detail.Length,400)]:""));
    }

    public async Task<bool> TestToolSupportAsync(CancellationToken token=default)
    {
        var tool=JsonNode.Parse("""[{"type":"function","function":{"name":"connection_probe","description":"Verify this tool-capable connection","parameters":{"type":"object","properties":{},"additionalProperties":false}}}]""")!.AsArray();
        var reply=await CompleteAsync([new JsonObject{{"role","user"},{"content","请调用 connection_probe 工具验证连接，不要输出其他内容。"}}],tool,token);
        return reply.Calls.Any(call=>call.Name=="connection_probe");
    }

    public void Dispose()=>client.Dispose();
}
