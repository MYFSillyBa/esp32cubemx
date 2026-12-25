namespace ESP32CubeMX.Core;

// Preserve the installed stable product identity across all ordinary releases.
// The engine implementation and the product/update identity are independent.
public static class ProductIdentity
{
    public static bool IsNativePreview => false;
    public const string DisplayName="SECubemx";
    public const string DataDirectoryName="ESP32CubeMX";
    public static string DataHome=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),DataDirectoryName);
}
