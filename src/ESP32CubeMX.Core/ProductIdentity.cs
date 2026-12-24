namespace ESP32CubeMX.Core;

// This branch/package is deliberately isolated from the stable installation and its settings.
// Change this only in a separately validated future stable release.
public static class ProductIdentity
{
    public static bool IsNativePreview => true;
    public const string DisplayName="SECubemx Native Preview";
    public const string DataDirectoryName="SECubemxNativePreview";
    public static string DataHome=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),DataDirectoryName);
}
