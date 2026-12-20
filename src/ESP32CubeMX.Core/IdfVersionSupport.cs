using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public sealed record IdfVersionProfile(string Version, Version Numeric)
{
    public bool UsesGranularDriverComponents => Numeric >= new Version(5, 3);
    public bool IsSixOrNewer => Numeric.Major >= 6;
    public override string ToString() => Version;
}

public static class IdfVersionSupport
{
    public const string SupportedRange = "5.2–6.1";
    public static readonly IReadOnlyList<string> SupportedSeries = ["5.2", "5.3", "5.4", "5.5", "6.0", "6.1"];

    private static readonly string[] Targets52 = ["esp32", "esp32s2", "esp32s3", "esp32c2", "esp32c3", "esp32c6", "esp32h2"];
    private static readonly string[] Targets53 = [.. Targets52, "esp32p4"];
    private static readonly string[] Targets55 = [.. Targets53, "esp32c5", "esp32c61"];

    public static bool TryParse(string? version, out Version numeric)
    {
        numeric = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(version)) return false;
        Match match = Regex.Match(version.Trim(), @"^v?(\d+)\.(\d+)(?:\.(\d+))?(?:[-+].*)?$", RegexOptions.IgnoreCase);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out int major) || !int.TryParse(match.Groups[2].Value, out int minor)) return false;
        int patch = match.Groups[3].Success && int.TryParse(match.Groups[3].Value, out int parsed) ? parsed : 0;
        numeric = new Version(major, minor, patch);
        return true;
    }

    public static string FormatVersion(Version version) => $"v{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";

    public static bool TryGetProfile(string? version, out IdfVersionProfile profile)
    {
        profile = null!;
        if (!TryParse(version, out Version numeric)) return false;
        bool supported = (numeric.Major == 5 && numeric.Minor is >= 2 and <= 5) || (numeric.Major == 6 && numeric.Minor is <= 1);
        if (!supported) return false;
        profile = new IdfVersionProfile(FormatVersion(numeric), numeric);
        return true;
    }

    public static bool IsSupported(string? version) => TryGetProfile(version, out _);

    public static IReadOnlyList<string> SupportedTargets(string? version)
    {
        if (!TryParse(version, out Version numeric)) return [];
        if (numeric >= new Version(6, 1, 1)) return [.. Targets55, "esp32s31"];
        if (numeric.Major == 6 || (numeric.Major == 5 && numeric.Minor >= 5)) return Targets55;
        if (numeric.Major == 5 && numeric.Minor is 3 or 4) return Targets53;
        if (numeric.Major == 5 && numeric.Minor == 2) return Targets52;
        return [];
    }

    public static bool SupportsTarget(string? version, string target) =>
        SupportedTargets(version).Contains(target, StringComparer.OrdinalIgnoreCase);

    public static bool TryResolve(ProjectConfig project, out IdfVersionProfile profile, out string error)
    {
        profile = null!;
        error = "";
        if (project.Framework == ProjectFrameworks.PlatformIO)
        {
            if (TryGetProfile(ProjectFrameworks.PlatformIoIdfVersion, out profile)) return true;
            error = "PlatformIO 内置的 ESP-IDF 版本不在适配范围内。";
            return false;
        }
        if (project.Framework != ProjectFrameworks.EspIdf)
        {
            error = "开发框架必须是 ESP-IDF 或 PlatformIO。";
            return false;
        }
        if (string.IsNullOrWhiteSpace(project.SdkPath))
        {
            error = "尚未选择 ESP-IDF SDK。请先安装或选择 ESP-IDF 版本。";
            return false;
        }
        string? detected = SdkRunner.ReadVersion(project.SdkPath);
        if (detected is null)
        {
            error = "无法从所选路径读取 ESP-IDF 版本，请检查 SDK 路径。";
            return false;
        }
        if (!TryGetProfile(detected, out profile))
        {
            error = $"当前配置器已适配 ESP-IDF {SupportedRange}，检测到 {detected}。请选择受支持的 SDK 版本。";
            return false;
        }
        if (!SupportsTarget(profile.Version, project.Target))
        {
            error = $"ESP-IDF {profile.Version} 不支持当前目标 {project.Target}，请更换 SDK 版本。";
            return false;
        }
        return true;
    }
}
