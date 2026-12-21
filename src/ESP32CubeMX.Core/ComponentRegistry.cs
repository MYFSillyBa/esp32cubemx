using System.Text.Json;

namespace ESP32CubeMX.Core;

public sealed record RegistryComponent(string Name,string Version,string Description,string[] Targets,string IdfConstraint="")
{
    public bool Supports(string target)=>Targets.Length==0||Targets.Contains(target,StringComparer.OrdinalIgnoreCase);
    public string Url=>"https://components.espressif.com/components/"+Name;
    public override string ToString()=>$"{Name}   {Version} · {Description}";
}

public static class ComponentRegistry
{
    private static readonly HttpClient Http=new(){Timeout=TimeSpan.FromSeconds(15)};
    static ComponentRegistry()=>Http.DefaultRequestHeaders.UserAgent.ParseAdd("ESP32CubeMX/1.0");
    public static IReadOnlyList<RegistryComponent> Offline {get;}=
    [
        new("espressif/led_strip","*","WS2812 等可寻址 LED",[]),
        new("espressif/mqtt","*","MQTT 客户端",[]),
        new("espressif/mdns","*","mDNS 服务发现",[]),
        new("joltwallet/littlefs","*","LittleFS 文件系统",[]),
        new("lvgl/lvgl","*","LVGL 图形界面",[]),
        new("espressif/esp_tinyusb","^2.0.0","TinyUSB Device",["esp32s2","esp32s3","esp32p4"]),
        new("espressif/esp-zigbee-lib","~1.6.0","Zigbee 协议库",["esp32c6","esp32h2"]),
        new("espressif/esp-zboss-lib","~1.6.0","Zigbee ZBOSS 协议栈",["esp32c6","esp32h2"]),
        new("espressif/esp_lcd_touch","*","LCD 触摸驱动接口",[]),
        new("espressif/button","*","按键与事件处理",[]),
        new("espressif/knob","*","旋转编码器",[]),
        new("espressif/esp-dsp","*","DSP 数字信号处理",[]),
        new("espressif/esp_modem","*","AT 蜂窝通信模块",[]),
        new("espressif/esp_h264","^1.5.2","H.264 编解码",[])
    ];

    public static IReadOnlyList<RegistryComponent> SearchOffline(string query,string target)=>Offline.Where(c=>c.Supports(target)&&
        (c.Name.Contains(query,StringComparison.OrdinalIgnoreCase)||c.Description.Contains(query,StringComparison.OrdinalIgnoreCase))).ToArray();

    public static async Task<IReadOnlyList<RegistryComponent>> SearchAsync(string query,string target,CancellationToken token=default)
    {
        string url="https://components.espressif.com/api/components?per_page=50&q="+Uri.EscapeDataString(query.Trim());
        using var doc=JsonDocument.Parse(await Http.GetStringAsync(url,token));
        return doc.RootElement.EnumerateArray().Where(c=>c.TryGetProperty("latest_version",out var v)&&v.ValueKind==JsonValueKind.Object)
            .Select(c=>Read(c,c.GetProperty("latest_version"))).Where(c=>c.Supports(target)).ToArray();
    }

    public static async Task<IReadOnlyList<RegistryComponent>> VersionsAsync(string name,string target,CancellationToken token=default)
    {
        string[] segments=name.Split('/');
        if(segments.Length!=2||segments.Any(s=>s.Length==0||s.Any(ch=>!char.IsAsciiLetterOrDigit(ch)&&ch is not ('-' or '_'))))throw new ArgumentException("组件名称必须为 namespace/name。");
        string url="https://components.espressif.com/api/components/"+string.Join('/',segments.Select(Uri.EscapeDataString));
        using var doc=JsonDocument.Parse(await Http.GetStringAsync(url,token));
        var component=doc.RootElement;
        return component.GetProperty("versions").EnumerateArray().Where(v=>!v.TryGetProperty("yanked_at",out var y)||y.ValueKind==JsonValueKind.Null)
            .Select(v=>Read(component,v)).Where(v=>v.Supports(target)).ToArray();
    }

    private static RegistryComponent Read(JsonElement item,JsonElement version)
    {
        string Value(JsonElement obj,string name)=>obj.TryGetProperty(name,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString()??"":"";
        string[] targets=version.TryGetProperty("targets",out var t)&&t.ValueKind==JsonValueKind.Array?t.EnumerateArray().Select(x=>x.GetString()??"").Where(x=>x.Length>0).ToArray():[];
        string constraint=version.TryGetProperty("dependencies",out var dependencies)&&dependencies.ValueKind==JsonValueKind.Array
            ?string.Join(", ",dependencies.EnumerateArray().Where(d=>Value(d,"source")=="idf").Select(d=>Value(d,"spec"))):"";
        return new(Value(item,"namespace")+"/"+Value(item,"name"),Value(version,"version"),Value(version,"description"),targets,constraint);
    }
}
