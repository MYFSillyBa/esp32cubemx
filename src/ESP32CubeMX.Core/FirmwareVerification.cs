using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Text.Json;
using System.Security.Cryptography;

namespace ESP32CubeMX.Core;

public sealed record SourceDiagnostic(string Tool,string Severity,string File,int Line,int Column,string Message);
public sealed record FirmwareBuildReport(string Target,string Project,string Fingerprint,bool Succeeded,int ExitCode,double Seconds,string Artifact,IReadOnlyList<SourceDiagnostic> Diagnostics,string LogPath,string SourceHash="");
public sealed record StaticAnalysisReport(string Tool,bool Completed,int ExitCode,IReadOnlyList<SourceDiagnostic> Diagnostics,string Message);

public static class FirmwareVerification
{
    public static async Task<FirmwareBuildReport> BuildAsync(string directory,Action<string>? progress=null,CancellationToken token=default)
    {
        directory=Path.GetFullPath(directory);
        var project=ProjectStore.Load(Path.Combine(directory,"project.espmx"));
        if(project.Framework!=ProjectFrameworks.EspIdf)throw new InvalidOperationException("此验证入口使用官方 ESP-IDF；PlatformIO 工程仍可由 PlatformIO 构建。");
        var errors=ConfigValidator.Validate(project).Where(d=>d.Severity=="错误").ToArray();if(errors.Length>0)throw new InvalidOperationException(string.Join("\n",errors.Select(d=>d.Message)));
        string reportDir=Path.Combine(directory,".esp32mx");Directory.CreateDirectory(reportDir);
        string logPath=Path.Combine(reportDir,"build.log"),reportPath=Path.Combine(reportDir,"build-report.json");
        // Invalidate an old successful report before the next attempt.
        if(File.Exists(reportPath))File.Delete(reportPath);
        var diagnostics=new List<SourceDiagnostic>();var output=new StringBuilder();object gate=new();
        var elapsed=Stopwatch.StartNew();
        string sourceHash=HashSources(directory);
        void Log(string line)
        {
            lock(gate)
            {
                output.AppendLine(line);
                if(ParseDiagnostic("ESP-IDF",line) is { } diagnostic)diagnostics.Add(diagnostic);
            }
            progress?.Invoke(line);
        }
        int exit;
        try{exit=await SdkRunner.RunAsync(project.SdkPath,directory,["-B","build","build"],Log,token);}
        finally{ProjectStore.WriteAtomically(logPath,output.ToString());}
        string binary=Path.Combine(directory,"build",project.Name+".bin");
        var report=new FirmwareBuildReport(project.Target,project.Name,HardwareVerification.Fingerprint(project),exit==0&&File.Exists(binary)&&sourceHash==HashSources(directory),exit,elapsed.Elapsed.TotalSeconds,
            File.Exists(binary)?binary:"",diagnostics.Distinct().ToArray(),logPath,sourceHash);
        ProjectStore.WriteAtomically(reportPath,JsonSerializer.Serialize(report,ProjectStore.Json));
        return report;
    }

    public static FirmwareBuildReport? LoadReport(string directory)
    {
        string path=Path.Combine(directory,".esp32mx","build-report.json");
        if(!File.Exists(path))return null;
        try{return JsonSerializer.Deserialize<FirmwareBuildReport>(File.ReadAllText(path),ProjectStore.Json);}
        catch(JsonException){return null;}
    }

    public static async Task<int> FlashAsync(string directory,string port,Action<string>? progress=null,CancellationToken token=default)
    {
        if(!System.IO.Ports.SerialPort.GetPortNames().Contains(port,StringComparer.OrdinalIgnoreCase))throw new ArgumentException("指定端口当前不可用。");
        var project=ProjectStore.Load(Path.Combine(directory,"project.espmx"));
        var report=LoadReport(directory);
        if(report?.Succeeded!=true||report.Fingerprint!=HardwareVerification.Fingerprint(project)||report.SourceHash!=HashSources(directory)||!File.Exists(report.Artifact))
            throw new InvalidOperationException("请先成功编译当前工程。");
        return await SdkRunner.RunAsync(project.SdkPath,directory,["-B","build","-p",port,"flash"],line=>progress?.Invoke(line),token);
    }

    private static string HashSources(string directory)
    {
        var files=new List<string>();
        foreach(string folder in new[]{"main","components"})
        {
            string path=Path.Combine(directory,folder);
            if(Directory.Exists(path))files.AddRange(Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories));
        }
        foreach(string name in new[]{"CMakeLists.txt","sdkconfig.defaults","partitions.csv","project.espmx"})
            if(File.Exists(Path.Combine(directory,name)))files.Add(Path.Combine(directory,name));
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(string file in files.Order(StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(directory,file)+"\0"));
            using var stream=File.OpenRead(file);hash.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static string? FindTool(string tool)
    {
        string executable=OperatingSystem.IsWindows()?tool+".exe":tool;
        return (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries).Select(s=>Path.Combine(s.Trim('"'),executable)).FirstOrDefault(File.Exists);
    }

    public static async Task<StaticAnalysisReport> AnalyzeAsync(string directory,string tool,string? executable=null,Action<string>? progress=null,CancellationToken token=default)
    {
        if(tool is not ("cppcheck" or "clang-tidy"))throw new ArgumentException("未知静态检查工具。");
        directory=Path.GetFullPath(directory);
        executable=string.IsNullOrWhiteSpace(executable)?FindTool(tool):Path.GetFullPath(executable);
        if(executable is null||!File.Exists(executable))return new(tool,false,-1,[],$"未找到 {tool}，请安装后选择其可执行文件。");
        string database=Path.Combine(directory,"build","compile_commands.json");
        if(!File.Exists(database))return new(tool,false,-1,[],"请先编译工程生成编译数据库。");
        var sources=new List<string>();
        foreach(string folder in new[]{"main","components"})
        {
            string path=Path.Combine(directory,folder);
            if(Directory.Exists(path))sources.AddRange(Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories).Where(p=>Path.GetExtension(p).ToLowerInvariant() is ".c" or ".cpp" or ".cc" or ".cxx"));
        }
        if(sources.Count==0)return new(tool,false,-1,[],"没有可分析的工程 C 文件。");
        var diagnostics=new List<SourceDiagnostic>();int exit=0;
        if(tool=="cppcheck")
        {
            var args=new List<string>{"--project="+database,"--enable=warning,style,performance,portability","--xml","--xml-version=2","--error-exitcode=2"};
            foreach(string source in sources)args.Add("--file-filter="+source.Replace('\\','/'));
            var result=await RunProcessAsync(executable,args,directory,progress,token);exit=result.ExitCode;
            string xml=result.Error;int begin=xml.IndexOf("<?xml",StringComparison.Ordinal),end=xml.LastIndexOf("</results>",StringComparison.Ordinal);
            if(begin>=0&&end>=begin)
            {
                var doc=XDocument.Parse(xml[begin..(end+"</results>".Length)]);
                foreach(var error in doc.Descendants("error"))
                {
                    var location=error.Element("location");
                    int N(string name)=>int.TryParse((string?)location?.Attribute(name),out int n)?n:0;
                    diagnostics.Add(new(tool,(string?)error.Attribute("severity")??"warning",(string?)location?.Attribute("file")??"",N("line"),N("column"),(string?)error.Attribute("msg")??""));
                }
            }
            else if(exit!=0)return new(tool,false,exit,[], "Cppcheck 运行失败，未获得有效的 XML 诊断。");
        }
        else
        {
            foreach(string source in sources)
            {
                var result=await RunProcessAsync(executable,["-p",Path.GetDirectoryName(database)!,source],directory,progress,token);
                if(result.ExitCode!=0)exit=result.ExitCode;
                foreach(string line in (result.Output+"\n"+result.Error).Split('\n'))if(ParseDiagnostic(tool,line) is { } diagnostic)diagnostics.Add(diagnostic);
            }
        }
        var report=new StaticAnalysisReport(tool,tool=="cppcheck"?exit is 0 or 2:exit==0,exit,diagnostics.Distinct().ToArray(),$"扫描 {sources.Count} 个 C/C++ 文件。");
        ProjectStore.WriteAtomically(Path.Combine(directory,".esp32mx","static-report.json"),JsonSerializer.Serialize(report,ProjectStore.Json));
        return report;
    }

    private static SourceDiagnostic? ParseDiagnostic(string tool,string line)
    {
        var m=Regex.Match(line,@"^(.*?):(\d+)(?::(\d+))?:\s*(fatal error|error|warning|note):\s*(.*)$",RegexOptions.IgnoreCase);
        if(!m.Success)return null;
        return new(tool,m.Groups[4].Value,m.Groups[1].Value,int.Parse(m.Groups[2].Value),m.Groups[3].Success?int.Parse(m.Groups[3].Value):0,m.Groups[5].Value);
    }

    public static async Task<(int ExitCode,string Output,string Error)> RunProcessAsync(string executable,IEnumerable<string> arguments,string directory,Action<string>? progress=null,CancellationToken token=default)
    {
        var info=new ProcessStartInfo(executable){WorkingDirectory=directory,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        foreach(string argument in arguments)info.ArgumentList.Add(argument);
        using var process=new Process{StartInfo=info};if(!process.Start())throw new InvalidOperationException("工具启动失败。");
        using var cancellation=token.Register(()=>{try{if(!process.HasExited)process.Kill(true);}catch(InvalidOperationException){}});
        async Task<string> Read(StreamReader reader)
        {
            var data=new StringBuilder();while(await reader.ReadLineAsync() is string line){data.AppendLine(line);progress?.Invoke(line);}return data.ToString();
        }
        var output=Read(process.StandardOutput);var error=Read(process.StandardError);
        await process.WaitForExitAsync(CancellationToken.None);
        await Task.WhenAll(output,error);token.ThrowIfCancellationRequested();
        return (process.ExitCode,output.Result,error.Result);
    }
}
