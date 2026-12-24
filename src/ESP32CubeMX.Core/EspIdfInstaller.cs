using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public sealed record EspIdfDownloadSource(
    string Key,
    string Name,
    string EimCliUrl,
    string DownloadPageUrl,
    string ToolsMirror,
    string IdfMirror,
    string PypiMirror);

public sealed record EspIdfVersionOption(string Version, string Description, bool Compatible)
{
    public override string ToString() => $"{Version}  ·  {Description}";
}

public static class EspIdfInstaller
{
    public const string DefaultIdfVersion = "v5.5.4";
    public const string EimVersion = "v0.23.4";
    public const long EimCliSize = 23386936;
    public const string EimCliSha256 = "9e64ca9903ff0480cc3a6a121e001012f063e42025c9d02de489a5f6b0a7f65c";

    public static readonly EspIdfDownloadSource Official = new(
        "official",
        "官方源",
        "https://github.com/espressif/idf-im-ui/releases/download/v0.23.4/eim-cli-windows-x64.exe",
        "https://dl.espressif.com/dl/eim/",
        "https://github.com",
        "https://github.com",
        "https://pypi.org/simple");

    public static readonly EspIdfDownloadSource Mirror = new(
        "mirror",
        "国内镜像",
        "https://dl.espressif.cn/github_assets/espressif/idf-im-ui/releases/download/v0.23.4/eim-cli-windows-x64.exe",
        "https://dl.espressif.cn/dl/eim/",
        "https://dl.espressif.cn/github_assets",
        "https://git.espressif.com.cn",
        "https://pypi.tuna.tsinghua.edu.cn/simple");

    public static readonly IReadOnlyList<EspIdfVersionOption> VersionOptions =
    [
        new("v5.5.4", "推荐 · 当前生成器基准版本", true),
        new("v5.5.7", "ESP-IDF 5.5 最新补丁", true),
        new("v6.0.3", "6.0 系列", true),
        new("v6.1.1", "6.1 系列", true),
        new("v5.4.5", "5.4 系列", true),
        new("v5.3.6", "5.3 系列", true),
        new("v5.2.8", "5.2 系列", true)
    ];

    public static string DefaultBasePath => Path.Combine(AppContext.BaseDirectory, "sdks", "esp-idf");
    public static string EimCliCachePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ProductIdentity.DataDirectoryName, "tools", $"eim-cli-{EimVersion}.exe");
    public static string ToolsDirectory(string basePath) => Path.Combine(basePath, "tools");
    public static string ConfigPath(string basePath) => Path.Combine(basePath, "eim-install.toml");
    public static string ExpectedIdfPath(string basePath, string version) => Path.Combine(basePath, version, "esp-idf");

    public static string NormalizeVersion(string? version)
    {
        string value = (version ?? "").Trim();
        if (value.Length == 0) throw new ArgumentException("ESP-IDF 版本不能为空。");
        if (char.IsDigit(value[0])) value = "v" + value;
        if (!Regex.IsMatch(value, @"^(v\d+\.\d+(\.\d+)?(-[A-Za-z0-9]+)?|release/v\d+\.\d+|master|latest)$"))
            throw new ArgumentException("ESP-IDF 版本格式无效。");
        return value;
    }

    public static bool IsCompatibleVersion(string version) => IdfVersionSupport.IsSupported(version);

    public static async Task<EspIdfDownloadSource> SelectSourceAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var ping = new Ping();
            PingReply reply = await ping.SendPingAsync("www.google.com", 2500).WaitAsync(token);
            return reply.Status == IPStatus.Success ? Official : Mirror;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return Mirror; }
    }

    public static string RenderConfig(string basePath, EspIdfDownloadSource source, string version)
    {
        basePath = Path.GetFullPath(basePath);
        version = NormalizeVersion(version);
        string tools = Path.Combine(basePath, "tools");
        string downloads = Path.Combine(basePath, "dist");
        string idf = ExpectedIdfPath(basePath, version);
        var lines = new List<string>
        {
            $"path = \"{Slash(basePath)}\"",
            $"idf_path = \"{Slash(idf)}\"",
            $"esp_idf_json_path = \"{Slash(tools)}\"",
            $"tool_install_folder_name = \"{Slash(tools)}\"",
            $"tool_download_folder_name = \"{Slash(downloads)}\"",
            $"activation_script_path_override = \"{Slash(tools)}\"",
            $"idf_versions = [\"{version}\"]",
            "target = [\"all\"]",
            "non_interactive = true",
            "cleanup = true",
            "install_all_prerequisites = true",
            $"mirror = \"{Slash(source.ToolsMirror)}\"",
            $"idf_mirror = \"{Slash(source.IdfMirror)}\"",
            $"pypi_mirror = \"{Slash(source.PypiMirror)}\""
        };
        return string.Join('\n', lines) + "\n";
    }

    public static bool VerifyEimCli(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length != EimCliSize) return false;
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).Equals(EimCliSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static async Task DownloadEimCliAsync(EspIdfDownloadSource source, string destination, IProgress<long>? progress, CancellationToken token = default)
    {
        if (VerifyEimCli(destination))
        {
            progress?.Report(EimCliSize);
            return;
        }
        string? directory = Path.GetDirectoryName(destination);
        if (directory is not null) Directory.CreateDirectory(directory);
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ESP32CubeMX/0.2");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            using var response = await client.GetAsync(new Uri(source.EimCliUrl), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            await using (var input = await response.Content.ReadAsStreamAsync(timeout.Token))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                byte[] buffer = new byte[65536];
                long total = 0;
                while (true)
                {
                    int read = await input.ReadAsync(buffer, timeout.Token);
                    if (read == 0) break;
                    total += read;
                    await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
                    progress?.Report(total);
                }
            }
            if (!VerifyEimCli(temporary)) throw new IOException("ESP-IDF 安装器下载校验失败。");
            File.Move(temporary, destination, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static string? FindInstalledIdfPath(string basePath, string version)
    {
        basePath = Path.GetFullPath(basePath);
        version = NormalizeVersion(version);
        string expected = ExpectedIdfPath(basePath, version);
        if (File.Exists(Path.Combine(expected, "tools", "idf.py"))) return expected;
        if (File.Exists(Path.Combine(basePath, "tools", "idf.py"))) return basePath;
        string frameworks = Path.Combine(basePath, "frameworks");
        if (Directory.Exists(frameworks))
        {
            foreach (string directory in SafeDirectories(frameworks))
            {
                if (File.Exists(Path.Combine(directory, "tools", "idf.py"))) return directory;
                string nested = Path.Combine(directory, "esp-idf");
                if (File.Exists(Path.Combine(nested, "tools", "idf.py"))) return nested;
            }
        }
        foreach (string directory in SafeDirectories(basePath))
        {
            string nested = Path.Combine(directory, "esp-idf");
            if (File.Exists(Path.Combine(nested, "tools", "idf.py"))) return nested;
        }
        return null;
    }

    private static string Slash(string value) => value.Replace('\\', '/').Replace("\"", "\\\"");

    private static IEnumerable<string> SafeDirectories(string path)
    {
        try { return Directory.EnumerateDirectories(path).ToArray(); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }
}
