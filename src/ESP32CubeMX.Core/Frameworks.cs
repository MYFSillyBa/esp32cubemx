namespace ESP32CubeMX.Core;

public static class ProjectFrameworks
{
    public const string EspIdf = "esp-idf";
    public const string PlatformIO = "platformio";
    public const string PlatformIoPlatform = "platformio/espressif32@6.12.0";
    public const string PlatformIoIdfVersion = "v5.5.0";
    private static readonly IReadOnlyDictionary<string, string> platformIoBoards = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["esp32"] = "esp32dev",
        ["esp32s2"] = "esp32-s2-saola-1",
        ["esp32s3"] = "esp32-s3-devkitc-1",
        ["esp32c3"] = "esp32-c3-devkitm-1",
        ["esp32c6"] = "esp32-c6-devkitc-1"
    };

    public static bool IsKnown(string? framework) => framework is EspIdf or PlatformIO;
    public static bool SupportsPlatformIO(string target) => platformIoBoards.ContainsKey(target);
    public static string? PlatformIOBoard(string target) => platformIoBoards.GetValueOrDefault(target);
    public static string DisplayName(string? framework) => framework == PlatformIO ? "PlatformIO" : "ESP-IDF";
}
