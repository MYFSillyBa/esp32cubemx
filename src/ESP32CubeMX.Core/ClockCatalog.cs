using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public static class ClockCatalog
{
    private static readonly Dictionary<string,string> Patterns=new()
    {
        ["UART"]="UART_SCLK_",["I2C"]="I2C_CLK_SRC_",["SPI"]="SPI_CLK_SRC_",["GPTimer"]="GPTIMER_CLK_SRC_",["LEDC"]="LEDC_(?:AUTO|USE_[A-Z0-9_]+)_CLK",
        ["RMTTX"]="RMT_CLK_SRC_",["RMTRX"]="RMT_CLK_SRC_",["MCPWM"]="MCPWM_TIMER_CLK_SRC_",["SDM"]="SDM_CLK_SRC_",
        ["PARLIO"]="PARLIO_CLK_SRC_",["I2S"]="I2S_CLK_SRC_",["Temperature"]="TEMPERATURE_SENSOR_CLK_SRC_",["LCD"]="LCD_CLK_SRC_",["Camera"]="CAM_CLK_SRC_",["AnalogComparator"]="ANA_CMPR_CLK_SRC_",["ISP"]="ISP_CLK_SRC_"
    };

    public static IReadOnlyList<string> Options(ProjectConfig project,string kind)
    {
        if(!Patterns.TryGetValue(kind,out var pattern))return [];
        if(kind=="SPI"&&IdfVersionSupport.TryResolve(project,out var profile,out _)&&profile.Numeric<new Version(5,5))return [];
        if(project.Framework==ProjectFrameworks.EspIdf&&!string.IsNullOrWhiteSpace(project.SdkPath))
        {
            string header=Path.Combine(project.SdkPath,"components","soc",project.Target,"include","soc","clk_tree_defs.h");
            if(File.Exists(header))
            {
                string text=Regex.Replace(File.ReadAllText(header),@"/\*[\s\S]*?\*/|//[^\r\n]*","");
                return Regex.Matches(text,$@"\b({pattern}[A-Z0-9_]*)\b").Select(m=>m.Groups[1].Value).Where(s=>!s.EndsWith("_MAX")&&!s.EndsWith("_INVALID")).Distinct().Order().ToArray();
            }
        }
        if(kind=="SPI")return HardwareDatabase.ClockTrees[project.Target].Assignments.Keys.Where(k=>k.StartsWith("SPI_CLK_SRC_")&&!k.EndsWith("_INVALID")&&!k.EndsWith("_MAX")).Order().ToArray();
        return HardwareDatabase.Get(project.Target).PeripheralClocks.GetValueOrDefault(kind)??[];
    }

    public static string Resolve(ProjectConfig project,PeripheralConfig config,string fallback)
    {
        if(string.IsNullOrEmpty(config.ClockSource))return fallback;
        if(!Options(project,config.Kind).Contains(config.ClockSource))throw new InvalidOperationException($"{config.Instance} 时钟源不受当前 SDK 支持。");
        return config.ClockSource;
    }
}
