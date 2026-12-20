using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public sealed record KconfigOption(string Name,string Prompt,string Type,string Default,string Dependencies,string Source);

public static class KconfigCatalog
{
    public static IReadOnlyList<KconfigOption> Read(string sdkPath,string target)
    {
        if(string.IsNullOrWhiteSpace(sdkPath)||!Directory.Exists(Path.Combine(sdkPath,"components")))return [];
        var result=new Dictionary<string,KconfigOption>();
        var otherTargets=HardwareDatabase.Socs.Keys.Where(t=>t!=target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(string file in Directory.EnumerateFiles(Path.Combine(sdkPath,"components"),"Kconfig*",SearchOption.AllDirectories))
        {
            if(!file.EndsWith("Kconfig")&&!file.EndsWith("Kconfig.projbuild"))continue;
            string relative=Path.GetRelativePath(sdkPath,file);
            if(relative.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar).Any(otherTargets.Contains))continue;
            string[] lines=File.ReadAllLines(file);
            for(int i=0;i<lines.Length;i++)
            {
                var match=Regex.Match(lines[i].Trim(),@"^(?:menuconfig|config)\s+([A-Z0-9_]+)$");
                if(!match.Success)continue;
                string name="CONFIG_"+match.Groups[1].Value,type="",prompt="",fallback="",depends="";
                for(int j=i+1;j<lines.Length;j++)
                {
                    string line=lines[j].Trim();
                    if(Regex.IsMatch(line,@"^(config|menuconfig|choice|endchoice|menu|endmenu|if|endif|source|rsource)\b"))break;
                    var property=Regex.Match(line,"^(bool|int|hex|string|tristate)\\s*(?:\"([^\"]*)\")?");
                    if(property.Success){type=property.Groups[1].Value;prompt=property.Groups[2].Value;}
                    if(line.StartsWith("default ")&&fallback.Length==0)fallback=line[8..];
                    if(line.StartsWith("depends on "))depends+=(depends.Length>0?" && ":"")+line[11..];
                }
                if(prompt.Length>0 && !name.StartsWith("CONFIG_SOC_") && !name.StartsWith("CONFIG_ESP_DEFAULT_CPU_FREQ_MHZ") && !name.StartsWith("CONFIG_ESPTOOLPY_FLASHSIZE")&&!name.StartsWith("CONFIG_PARTITION_TABLE_"))
                    result.TryAdd(name,new(name,prompt,type,fallback,depends,relative));
            }
        }
        return result.Values.OrderBy(o=>o.Name).ToArray();
    }
}
