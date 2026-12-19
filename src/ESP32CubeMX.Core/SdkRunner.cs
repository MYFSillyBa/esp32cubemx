using System.Diagnostics;
using System.Text;

namespace ESP32CubeMX.Core;

public static class SdkRunner
{
    public static string? Discover()
    {
        var candidates = new List<string?> { Environment.GetEnvironmentVariable("IDF_PATH") };
        foreach (string root in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".espressif"), @"D:\Espressif", @"C:\Espressif" })
        {
            string frameworks = Path.Combine(root, "frameworks");
            if (Directory.Exists(frameworks))
                candidates.AddRange(Directory.EnumerateDirectories(frameworks, "esp-idf*").OrderDescending());
        }
        return candidates.FirstOrDefault(p => p is not null && File.Exists(Path.Combine(p, "tools", "idf.py")));
    }

    public static async Task<int> RunAsync(string sdk, string projectDirectory, IEnumerable<string> arguments,
        Action<string> log, CancellationToken token = default)
    {
        sdk = Path.GetFullPath(sdk);
        string export = Path.Combine(sdk, OperatingSystem.IsWindows() ? "export.ps1" : "export.sh");
        if (!File.Exists(export)) throw new FileNotFoundException("找不到 ESP-IDF 环境脚本。", export);
        if (!Directory.Exists(projectDirectory)) throw new DirectoryNotFoundException(projectDirectory);
        // Arguments are shell-quoted individually. Only the SDK's own activation and idf.py are invoked.
        string[] args = arguments.ToArray();
        var psi = new ProcessStartInfo
        {
            WorkingDirectory = Path.GetFullPath(projectDirectory),
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        string? tools = FindTools(sdk);
        if (tools is not null) psi.Environment["IDF_TOOLS_PATH"] = tools;
        if (OperatingSystem.IsWindows())
        {
            static string Q(string s) => "'" + s.Replace("'", "''") + "'";
            string? python = FindPython(tools, sdk);
            if (python is not null)
            {
                psi.Environment.TryGetValue("PATH",out var existingPath);
                psi.Environment["PATH"] = Path.GetDirectoryName(python) + Path.PathSeparator + existingPath;
                psi.Environment["IDF_PYTHON_ENV_PATH"] = Directory.GetParent(Path.GetDirectoryName(python)!)!.FullName;
            }
            string command = "$ErrorActionPreference='Stop'; . " + Q(export) +
                "; if (!$env:IDF_PATH) { exit 1 }; & " + (python is null ? "python" : Q(python)) + " " +
                Q(Path.Combine(sdk, "tools", "idf.py")) + " " + string.Join(" ", args.Select(Q)) + "; exit $LASTEXITCODE";
            psi.FileName = "powershell.exe";
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)) })
                psi.ArgumentList.Add(arg);
        }
        else
        {
            static string Q(string s) => "'" + s.Replace("'", "'\"'\"'") + "'";
            psi.FileName = "/bin/bash";
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("set -e; source " + Q(export) + "; idf.py " + string.Join(" ", args.Select(Q)));
        }
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        using var process = new Process { StartInfo = psi };
        if (!process.Start()) throw new InvalidOperationException("ESP-IDF 启动失败。");
        using var cancellation = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
        var output = Pump(process.StandardOutput, log);
        var errors = Pump(process.StandardError, log);
        await process.WaitForExitAsync(CancellationToken.None);
        await Task.WhenAll(output, errors);
        token.ThrowIfCancellationRequested();
        return process.ExitCode;
    }

    private static async Task Pump(StreamReader reader, Action<string> log)
    {
        while (await reader.ReadLineAsync() is string line) log(line);
    }

    private static string? FindTools(string sdk)
    {
        var roots = new[] { Directory.GetParent(sdk)?.Parent is DirectoryInfo parent ? Path.Combine(parent.FullName, "tools") : null, Environment.GetEnvironmentVariable("IDF_TOOLS_PATH"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".espressif") };
        return roots.FirstOrDefault(p => p is not null && Directory.Exists(Path.Combine(p, "tools")));
    }

    private static string? FindPython(string? tools, string sdk)
    {
        if (tools is null) return null;
        string versionFile = Path.Combine(sdk,"tools","cmake","version.cmake");
        if (!File.Exists(versionFile)) return null;
        string version = File.ReadAllText(versionFile);
        string major = System.Text.RegularExpressions.Regex.Match(version, @"IDF_VERSION_MAJOR\s+(\d+)").Groups[1].Value;
        string minor = System.Text.RegularExpressions.Regex.Match(version, @"IDF_VERSION_MINOR\s+(\d+)").Groups[1].Value;
        string environments = Path.Combine(tools, "python_env");
        if (!Directory.Exists(environments)) return null;
        return Directory.EnumerateDirectories(environments, $"idf{major}.{minor}_*")
            .OrderDescending().Select(p => Path.Combine(p,"Scripts","python.exe")).FirstOrDefault(File.Exists);
    }
}
