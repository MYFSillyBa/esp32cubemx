using ESP32CubeMX.Core;
namespace ESP32CubeMX.Desktop;

// The extension groups files for the picker; it never determines which engine parses them.
internal static class Stm32ProjectRouting
{
    public static Stm32ProjectFormat Detect(string path)
    {
        var format=Stm32ProjectFileFormat.Detect(path);
        if(format==Stm32ProjectFormat.Unknown||path.EndsWith(".stm2mx",StringComparison.OrdinalIgnoreCase)&&format!=Stm32ProjectFormat.Hal2)
            throw new InvalidDataException("无法识别此 STM32 工程格式或版本，原文件未修改。");
        return format;
    }
    public static bool IsIoc(string path)=>string.Equals(Path.GetExtension(path),".ioc",StringComparison.OrdinalIgnoreCase);
}