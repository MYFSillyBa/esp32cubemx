using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public sealed record FirmwareSourceChange(string File,string State,string Detail);

public static class FirmwareSourceMigration
{
    private sealed record SourceFile(string Relative,string FullPath,bool Managed,string? Known);

    private static IReadOnlyList<SourceFile> Files(string directory)
    {
        string root=Path.GetFullPath(directory);
        string manifest=Path.Combine(root,".esp32mx-generated.json");
        if(!File.Exists(manifest)||!File.Exists(Path.Combine(root,"project.espmx")))throw new IOException("请选择 ESP32CubeMX 已生成的工程目录。");
        var known=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(manifest))??[];
        var files=new List<SourceFile>();
        foreach(string sub in new[]{"main","components"})
        {
            string folder=Path.Combine(root,sub);if(!Directory.Exists(folder))continue;
            if(File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))throw new IOException("源工程含文件夹链接。");
            foreach(string path in Directory.EnumerateFiles(folder,"*",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint}))
            {
                string relative=Path.GetRelativePath(root,path).Replace('\\','/');
                known.TryGetValue(relative,out string? value);
                files.Add(new(relative,path,value is not null,value));
            }
        }
        if(files.Count>2000||files.Sum(f=>new FileInfo(f.FullPath).Length)>100*1024*1024)throw new IOException("待迁移的用户源码与资源过多，请先整理工程。");
        return files;
    }
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string TargetPath(string directory,string relative)
    {
        string root=Path.GetFullPath(directory),path=Path.GetFullPath(Path.Combine(root,relative));
        if(!path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("迁移文件路径无效。");
        return path;
    }
    private static bool IsText(SourceFile file)=>Path.GetExtension(file.Relative).ToLowerInvariant() is ".c" or ".h" or ".cpp" or ".cc" or ".hpp" or ".s" or ".txt" or ".cmake" or ".yml" or ".yaml";
    private static bool Matches(SourceFile file,string text,UserCodeMerger merger)=>file.Known?.StartsWith("user-v1:",StringComparison.Ordinal)==true?file.Known=="user-v1:"+Hash(merger.Skeleton):file.Known==Hash(text);

    private static string Remap(string text,EspMigrationResult plan)
    {
        var pins=new Dictionary<int,int>();var instances=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var map in plan.Mappings)
        {
            var match=Regex.Match(map.Item,@"^GPIO(\d+)$");
            var target=Regex.Match(map.Destination,@"^GPIO(\d+)\s*/");
            if(match.Success&&target.Success)pins[int.Parse(match.Groups[1].Value)]=int.Parse(target.Groups[1].Value);
            if(map.Item=="外设"&&map.State=="已迁移")instances[map.Source]=map.Destination;
        }
        // Skip comments and literals, replacing only exact recognized SDK identifiers in code.
        return Regex.Replace(text,@"(?s)/\*.*?\*/|//[^\r\n]*|""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|(?<gpio>\bGPIO_NUM_(?<n>\d+)\b)|(?<bus>\b(?<prefix>UART|I2C)_NUM_(?<b>\d+)\b)|(?<spi>\bSPI(?<s>\d+)_HOST\b)|(?<handle>\bmx_(?<h>[a-z]+\d+)(?=\b|_))",m=>
        {
            if(m.Groups["gpio"].Success&&int.TryParse(m.Groups["n"].Value,out int n)&&pins.TryGetValue(n,out int mapped))return "GPIO_NUM_"+mapped;
            if(m.Groups["bus"].Success)
            {
                string prefix=m.Groups["prefix"].Value;
                if(instances.TryGetValue(prefix+m.Groups["b"].Value,out string? target))return prefix+"_NUM_"+target[prefix.Length..];
            }
            if(m.Groups["spi"].Success&&instances.TryGetValue("SPI"+m.Groups["s"].Value,out string? spi))return spi+"_HOST";
            if(m.Groups["handle"].Success&&instances.TryGetValue(m.Groups["h"].Value.ToUpperInvariant(),out string? handle))return "mx_"+handle.ToLowerInvariant();
            return m.Value;
        });
    }

    public static IReadOnlyList<FirmwareSourceChange> Preview(string sourceDirectory,EspMigrationResult? plan=null)
    {
        var changes=new List<FirmwareSourceChange>();
        foreach(var file in Files(sourceDirectory))
        {
            if(!file.Managed){changes.Add(new(file.Relative,"保留","用户自定义源码或资源。"));continue;}
            if(!IsText(file))continue;
            string text=File.ReadAllText(file.FullPath);var merger=new UserCodeMerger(text);
            if(merger.HasContent)
            {
                var sections=merger.Sections.Where(p=>!string.IsNullOrWhiteSpace(p.Value)).ToArray();
                int remapped=plan is null?0:sections.Count(p=>Remap(p.Value,plan)!=p.Value);
                changes.Add(new(file.Relative,"保留 USER CODE",$"{sections.Length} 个用户块，{remapped} 个块有目标 GPIO/外设标识调整。"));
            }
            if(!Matches(file,text,merger))changes.Add(new(file.Relative,"需核对","源文件生成区或整文件被修改，保留完整原件。"));
        }
        return changes;
    }

    public static IReadOnlyList<FirmwareSourceChange> ExportEsp(string sourceDirectory,EspMigrationResult plan,string targetDirectory)
    {
        var files=Files(sourceDirectory);string destination=Path.GetFullPath(targetDirectory);
        Directory.CreateDirectory(destination);if(Directory.EnumerateFileSystemEntries(destination).Any())throw new IOException("请选择空的迁移工程输出目录。");
        ProjectGenerator.Generate(plan.Project,destination);
        var changes=new List<FirmwareSourceChange>();
        foreach(var file in files)
        {
            string target=TargetPath(destination,file.Relative);
            if(!file.Managed&&!File.Exists(target))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if(IsText(file))ProjectStore.WriteAtomically(target,Remap(File.ReadAllText(file.FullPath),plan));else File.Copy(file.FullPath,target);
                changes.Add(new(file.Relative,"已复制","保留用户自定义源码或资源；已更新已知 SDK 标识。"));continue;
            }
            if(file.Managed&&IsText(file))
            {
                string text=File.ReadAllText(file.FullPath);var old=new UserCodeMerger(text);
                if(file.Relative=="main/CMakeLists.txt"&&!Matches(file,text,old))
                {
                    ProjectStore.WriteAtomically(target,text);
                    changes.Add(new(file.Relative,"保留用户构建配置","保留自定义应用源文件和组件依赖。"));
                    continue;
                }
                if(Matches(file,text,old))
                {
                    if(!old.HasContent)continue;
                    if(File.Exists(target))
                    {
                        try
                        {
                            var template=new UserCodeMerger(File.ReadAllText(target));
                            var translated=new UserCodeMerger(old.TransformUserCode(body=>Remap(body,plan)));
                            if(!template.HasBlocks)throw new IOException("目标模板无对应区块。");
                            ProjectStore.WriteAtomically(target,template.Merge(translated));
                            changes.Add(new(file.Relative,"用户代码已迁移","保留标记区块及已知 GPIO/外设标识。"));continue;
                        }
                        catch(IOException){}
                    }
                }
            }
            string preserved=TargetPath(destination,"migration-user-sources/"+file.Relative);
            Directory.CreateDirectory(Path.GetDirectoryName(preserved)!);File.Copy(file.FullPath,preserved);
            changes.Add(new(file.Relative,"保留待合并","目标模板不兼容或源生成区有修改，原件放入 migration-user-sources。"));
        }
        ProjectStore.WriteAtomically(Path.Combine(destination,"migration-source-report.json"),JsonSerializer.Serialize(changes,ProjectStore.Json));
        return changes;
    }

    public static IReadOnlyList<FirmwareSourceChange> PreserveForStm32(string sourceDirectory,string targetDirectory)
    {
        var files=Files(sourceDirectory);var changes=new List<FirmwareSourceChange>();
        foreach(var file in files)
        {
            if(file.Managed)
            {
                if(!IsText(file))continue;
                string text=File.ReadAllText(file.FullPath);var merger=new UserCodeMerger(text);
                if(Matches(file,text,merger)&&!merger.HasContent)continue;
            }
            string target=TargetPath(targetDirectory,"migration-user-sources/"+file.Relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file.FullPath,target);
            changes.Add(new(file.Relative,"保留待迁移","源 ESP-IDF 用户代码已归档，可移植业务程序由目标 HAL 适配。"));
        }
        ProjectStore.WriteAtomically(Path.Combine(targetDirectory,"migration-source-report.json"),JsonSerializer.Serialize(changes,ProjectStore.Json));
        return changes;
    }
}
