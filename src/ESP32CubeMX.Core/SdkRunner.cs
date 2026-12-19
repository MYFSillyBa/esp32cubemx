using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public sealed record SdkInstallation(string Path, string Version, string? ToolsPath, string? PythonPath, string? ActivationScript);

public static class SdkRunner
{
    private sealed record Registration(string? Path, string? ToolsPath, string? PythonPath, string? ActivationScript);

    public static string? Discover() => DiscoverAll().FirstOrDefault()?.Path;

    public static IReadOnlyList<SdkInstallation> DiscoverAll()
    {
        var found = new Dictionary<string, SdkInstallation>(StringComparer.OrdinalIgnoreCase);
        var envPath = Normalize(Environment.GetEnvironmentVariable("IDF_PATH"));
        void Add(string? path, string? tools = null, string? python = null, string? activation = null)
        {
            path = Normalize(path);
            if (path is null || !File.Exists(Path.Combine(path, "tools", "idf.py"))) return;
            if (found.TryGetValue(path, out var existing))
            {
                found[path] = existing with
                {
                    ToolsPath = existing.ToolsPath ?? tools,
                    PythonPath = existing.PythonPath ?? python,
                    ActivationScript = existing.ActivationScript ?? activation
                };
                return;
            }
            string version = ReadVersion(path) ?? "未知";
            string? resolvedTools = tools ?? InferTools(path);
            string? resolvedPython = python ?? InferPython(resolvedTools, version);
            found[path] = new(path, version, resolvedTools, resolvedPython, activation ?? InferActivation(resolvedTools, version));
        }

        Add(envPath);
        foreach (string remembered in AppSettings.InstalledIdfPaths) Add(remembered);
        foreach (var registration in ReadRegistrations())
            Add(registration.Path, registration.ToolsPath, registration.PythonPath, registration.ActivationScript);
        foreach (string root in SearchRoots())
        {
            string frameworks = Path.Combine(root, "frameworks");
            if (Directory.Exists(frameworks))
            {
                foreach (string directory in SafeDirectories(frameworks))
                {
                    Add(directory);
                    Add(Path.Combine(directory, "esp-idf"));
                }
            }
            foreach (string directory in SafeDirectories(root))
            {
                Add(directory);
                Add(Path.Combine(directory, "esp-idf"));
            }
            Add(Path.Combine(root, "esp-idf"));
        }

        return found.Values
            .OrderBy(item => envPath is not null && string.Equals(item.Path, envPath, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(item => item.Version.StartsWith("5.5", StringComparison.Ordinal) ? 0 : 1)
            .ThenByDescending(item => ParseVersion(item.Version))
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static string? ReadVersion(string sdk)
    {
        try
        {
            string versionFile = Path.Combine(sdk, "tools", "cmake", "version.cmake");
            if (File.Exists(versionFile))
            {
                string text = File.ReadAllText(versionFile);
                string major = Regex.Match(text, @"IDF_VERSION_MAJOR\s+(\d+)").Groups[1].Value;
                string minor = Regex.Match(text, @"IDF_VERSION_MINOR\s+(\d+)").Groups[1].Value;
                string patch = Regex.Match(text, @"IDF_VERSION_PATCH\s+(\d+)").Groups[1].Value;
                if (major.Length > 0 && minor.Length > 0 && patch.Length > 0) return $"v{major}.{minor}.{patch}";
            }
            string simpleFile = Path.Combine(sdk, "version.txt");
            if (File.Exists(simpleFile))
            {
                string value = File.ReadAllText(simpleFile).Trim();
                if (value.Length > 0) return value.StartsWith('v') ? value : "v" + value;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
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
        var installation = DiscoverAll().FirstOrDefault(item => string.Equals(item.Path, sdk, StringComparison.OrdinalIgnoreCase));
        string? tools = installation?.ToolsPath ?? FindTools(sdk);
        if (tools is not null) psi.Environment["IDF_TOOLS_PATH"] = tools;
        if (OperatingSystem.IsWindows())
        {
            static string Q(string s) => "'" + s.Replace("'", "''") + "'";
            string? python = installation?.PythonPath ?? FindPython(tools, sdk);
            if (python is not null)
            {
                psi.Environment.TryGetValue("PATH", out var existingPath);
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
        string? inferred = InferTools(sdk);
        if (inferred is not null) return inferred;
        var roots = new[] { Environment.GetEnvironmentVariable("IDF_TOOLS_PATH"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".espressif"),
            @"C:\Espressif\tools", @"D:\Espressif\tools" };
        return roots.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path));
    }

    private static string? FindPython(string? tools, string sdk)
    {
        string? inferred = InferPython(tools, ReadVersion(sdk) ?? "");
        if (inferred is not null) return inferred;
        if (tools is null) return null;
        string environments = Path.Combine(tools, "python_env");
        if (!Directory.Exists(environments)) return null;
        return Directory.EnumerateDirectories(environments, "idf*")
            .OrderDescending().Select(path => Path.Combine(path, "Scripts", "python.exe")).FirstOrDefault(File.Exists);
    }

    private static string? InferTools(string sdk)
    {
        try
        {
            for (DirectoryInfo? directory = new DirectoryInfo(sdk).Parent; directory is not null; directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "tools");
                if (Directory.Exists(candidate)) return candidate;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        string? environment = Normalize(Environment.GetEnvironmentVariable("IDF_TOOLS_PATH"));
        if (environment is not null && Directory.Exists(environment)) return environment;
        foreach (string root in SearchRoots())
        {
            string candidate = Path.Combine(root, "tools");
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string? InferPython(string? tools, string version)
    {
        if (tools is null || !Directory.Exists(tools)) return null;
        string? normalized = version.Length > 0 && version != "未知" ? (version.StartsWith('v') ? version : "v" + version) : null;
        foreach (string folderName in new[] { "python", "python_env" })
        {
            string folder = Path.Combine(tools, folderName);
            if (normalized is null || !Directory.Exists(folder)) continue;
            string direct = Path.Combine(folder, normalized, "venv", "Scripts", "python.exe");
            if (File.Exists(direct)) return direct;
        }
        string legacy = Path.Combine(tools, "python_env");
        if (normalized is not null && Directory.Exists(legacy))
        {
            Match match = Regex.Match(normalized, @"^v(\d+)\.(\d+)");
            if (match.Success)
            {
                string prefix = $"idf{match.Groups[1].Value}.{match.Groups[2].Value}_";
                foreach (string directory in Directory.EnumerateDirectories(legacy, prefix + "*").OrderDescending())
                {
                    string candidate = Path.Combine(directory, "Scripts", "python.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        if (normalized is null)
        {
            foreach (string folderName in new[] { "python", "python_env" })
            {
                string folder = Path.Combine(tools, folderName);
                if (!Directory.Exists(folder)) continue;
                foreach (string versionDirectory in SafeDirectories(folder).OrderDescending())
                {
                    string candidate = Path.Combine(versionDirectory, "venv", "Scripts", "python.exe");
                    if (File.Exists(candidate)) return candidate;
                    candidate = Path.Combine(versionDirectory, "Scripts", "python.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        return null;
    }

    private static string? InferActivation(string? tools, string version)
    {
        if (tools is null || version.Length == 0 || version == "未知") return null;
        string candidate = Path.Combine(tools, $"Microsoft.{version}.PowerShell_profile.ps1");
        return File.Exists(candidate) ? candidate : null;
    }

    private static IEnumerable<Registration> ReadRegistrations()
    {
        var files = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "sdks", "esp-idf", "tools", "eim_idf.json"),
            Path.Combine(AppContext.BaseDirectory, "sdks", "esp-idf", "tools", "esp_idf.json"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".espressif", "tools", "eim_idf.json"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".espressif", "esp_idf.json"),
            @"C:\Espressif\tools\eim_idf.json",
            @"C:\Espressif\tools\esp_idf.json"
        };
        string? toolsVariable = Normalize(Environment.GetEnvironmentVariable("IDF_TOOLS_PATH"));
        if (toolsVariable is not null)
        {
            files.Add(Path.Combine(toolsVariable, "eim_idf.json"));
            files.Add(Path.Combine(toolsVariable, "esp_idf.json"));
        }
        var results = new List<Registration>();
        foreach (string file in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(file)) continue;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                if (!document.RootElement.TryGetProperty("idfInstalled", out JsonElement installed)) continue;
                IEnumerable<JsonElement> entries = installed.ValueKind switch
                {
                    JsonValueKind.Array => installed.EnumerateArray(),
                    JsonValueKind.Object => installed.EnumerateObject().Select(property => property.Value),
                    _ => []
                };
                foreach (JsonElement entry in entries)
                {
                    if (entry.ValueKind != JsonValueKind.Object) continue;
                    string? Text(params string[] names)
                    {
                        foreach (string name in names)
                            if (entry.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
                                return value.GetString();
                        return null;
                    }
                    results.Add(new Registration(Text("path"), Text("idfToolsPath", "idf_tools_path"),
                        Text("python"), Text("activationScript", "activation_script")));
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (JsonException) { }
        }
        return results;
    }

    private static IEnumerable<string> SearchRoots()
    {
        var roots = new List<string?>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".espressif"),
            @"D:\Espressif", @"C:\Espressif", @"C:\esp",
            Path.Combine(AppContext.BaseDirectory, "sdks", "esp-idf"),
            Path.Combine(AppContext.BaseDirectory, "sdks")
        };
        var result = new List<string>();
        foreach (string? root in roots)
        {
            string? normalized = Normalize(root);
            if (normalized is null || !Directory.Exists(normalized)) continue;
            if (!result.Contains(normalized, StringComparer.OrdinalIgnoreCase)) result.Add(normalized);
        }
        return result;
    }

    private static IEnumerable<string> SafeDirectories(string root)
    {
        try { return Directory.EnumerateDirectories(root).ToArray(); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path); }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    private static Version ParseVersion(string version)
    {
        string clean = version.TrimStart('v', 'V').Split('-')[0];
        return Version.TryParse(clean, out Version? parsed) ? parsed : new Version(0, 0);
    }
}
