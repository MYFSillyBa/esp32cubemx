using System.Text.Json;
using System.Xml;

namespace ESP32CubeMX.Core;

public sealed partial class Stm32Hal2Catalog
{
    private readonly Dictionary<string,Stm32Hal2Catalog> owners=new(Eq);

    // New projects display the active version of each family only; existing
    // projects resolve their exact pack-version ID without silent migration.
    public Stm32Hal2DeviceEntry? ResolveEntry(string id) => byId.GetValueOrDefault(id);
    private static bool IsUnreadableSource(Exception ex) => ex is IOException or UnauthorizedAccessException
        or InvalidDataException or JsonException or XmlException or FormatException;
    public static Stm32Hal2Catalog? OpenInstalled(string bundledRoot,IEnumerable<string> installedRoots,IEnumerable<string>? verifiedExternalRoots=null)
    {
        List<Stm32Hal2Catalog> sources=[]; List<string> errors=[];
        foreach(var path in installedRoots.Concat(verifiedExternalRoots??[]).Append(bundledRoot).Where(Directory.Exists).Distinct(Eq))
        {
            try{sources.Add(Open(path));}
            catch(Exception ex) when(IsUnreadableSource(ex))
            {errors.Add($"器件包未加载：{Path.GetFileName(path)} ({ex.GetType().Name})");}
        }
        if(sources.Count==0)return null;
        if(sources.Count==1 && errors.Count==0 && sources[0].Entries.All(e=>e.Complete && Version.TryParse(e.PackVersion,out _)))return sources[0];
        Dictionary<string,(Stm32Hal2Catalog Source,Stm32Hal2DeviceEntry[] Models,Version Version)> editions=new(Eq);
        foreach(var source in sources)
        foreach(var series in source.Entries.GroupBy(x=>x.PackName,Eq))
        {
            var models=series.ToArray();string v=models[0].PackVersion;
            if(!Version.TryParse(v,out var version)||models.Any(x=>!x.Complete||x.PackVersion!=v))
            {errors.Add($"器件包版本或描述数据不完整：{series.Key} {v}");continue;}
            // Explicitly managed copy, then verified read-only external copy, then bundled fallback for identical versions.
            editions.TryAdd(series.Key+"@"+v,(source,models,version));
        }
        if(editions.Count==0)return null;
        var active=editions.Values.GroupBy(x=>x.Models[0].PackName,Eq)
            .SelectMany(g=>g.OrderByDescending(s=>s.Version).First().Models)
            .OrderBy(x=>x.Family,Eq).ThenBy(x=>x.ReferenceName,Eq).ToArray();
        var combined=new Stm32Hal2Catalog(sources[0].Root,active,new(Eq),
            sources.SelectMany(s=>s.Diagnostics).Concat(errors).Distinct().ToArray());
        foreach(var edition in editions.Values)
        foreach(var model in edition.Models)
        {
            combined.byId.TryAdd(model.Id,model);
            combined.owners.TryAdd(model.Id,edition.Source);
        }
        return combined;
    }
}
