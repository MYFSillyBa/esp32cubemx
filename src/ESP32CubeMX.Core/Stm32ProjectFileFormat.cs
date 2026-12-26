using System.Text.Json;

namespace ESP32CubeMX.Core;

public enum Stm32ProjectFormat { Unknown, Legacy, Official, Hal2 }

/// <summary>Content-based routing for the single STM32 project extension. Never
/// fall back from unsupported/corrupt versions to a default device.</summary>
public static class Stm32ProjectFileFormat
{
    internal const string Hal2Format = "SECubemx.HAL2.PinRouting/1";
    public static Stm32ProjectFormat Detect(string path)
    {
        using var fs=File.OpenRead(path);
        if(fs.Length>64L*1024*1024) throw new InvalidDataException("STM32 project file exceeds the supported size.");
        try
        {
            using var d=JsonDocument.Parse(fs,new JsonDocumentOptions{MaxDepth=64});
            if(d.RootElement.ValueKind!=JsonValueKind.Object) throw new InvalidDataException("Expected a STM32 project object.");
            var fields=new Dictionary<string,JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach(var p in d.RootElement.EnumerateObject())
                if(!fields.TryAdd(p.Name,p.Value)) throw new InvalidDataException("Ambiguous duplicate project field: "+p.Name);
            string? Text(string key)=>fields.TryGetValue(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
            bool Has(string key)=>fields.ContainsKey(key);
            bool Of(string key,JsonValueKind kind)=>fields.TryGetValue(key,out var v)&&v.ValueKind==kind;
            if(Has("Format"))
            {
                if(Text("Format")!=Hal2Format || Has("FormatVersion") || Has("Target") || Has("DeviceId") ||
                    Text("Device") is not {Length:>0} || Text("OrderCode") is not {Length:>0} ||
                    Text("Context") is not {Length:>0} || Text("Package") is not {Length:>0} ||
                    Text("Die") is not {Length:>0} || Text("DescriptorFingerprint") is not {Length:64} ||
                    !Of("Routes",JsonValueKind.Array))
                    throw new InvalidDataException("Unsupported or invalid STM32 pin-routing project format.");
                return Stm32ProjectFormat.Hal2;
            }
            if(!Has("FormatVersion")) return Stm32ProjectFormat.Unknown;
            if(!Of("FormatVersion",JsonValueKind.Number)||!fields["FormatVersion"].TryGetInt32(out int version))
                throw new InvalidDataException("Invalid STM32 project version.");
            if(version==2 && !Has("Target") && Text("DeviceId") is {Length:>0} && Text("ReferenceName") is {Length:>0})
                return Stm32ProjectFormat.Official;
            if(version==1 && !Has("DeviceId") && !Has("ReferenceName") && !Has("Framework") &&
                Text("Target") is {} target && Stm32Catalog.Mcus.ContainsKey(target) &&
                (Of("Pins",JsonValueKind.Array)||Of("Clock",JsonValueKind.Object)))
                return Stm32ProjectFormat.Legacy;
            throw new InvalidDataException("Unknown, ambiguous or unsupported STM32 project version.");
        }
        catch(JsonException ex){throw new InvalidDataException("Malformed STM32 project JSON.",ex);}
    }
    public static void Require(string path,Stm32ProjectFormat expected)
    {
        if(Detect(path)!=expected)throw new InvalidDataException("The file is not a project of the expected STM32 format.");
    }
}
