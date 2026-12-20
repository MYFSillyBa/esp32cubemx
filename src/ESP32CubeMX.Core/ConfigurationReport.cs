using System.Text;

namespace ESP32CubeMX.Core;

public static class ConfigurationReport
{
    public static string Render(ProjectConfig project)
    {
        var chip=ChipCatalog.Get(project.Target);
        var package=PackageCatalog.ForProject(project);
        var soc=HardwareDatabase.Get(project.Target);
        var text=new StringBuilder($"# {project.Name}\n\n- 芯片：{chip.Name}\n- 封装：{package.Name}\n- CPU：{project.CpuFrequencyMHz} MHz\n- Flash：{project.FlashSizeMb} MB\n- 硬件数据库来源：ESP-IDF {soc.Source}\n- 开发框架：{ProjectFrameworks.DisplayName(project.Framework)}\n\n");
        text.AppendLine("## 引脚分配\n\n| 焊盘 | 引脚 | 信号 | 标签 | 路由 |\n|---|---|---|---|---|");
        static string Cell(string s)=>s.Replace("|","\\|").Replace("\r"," ").Replace("\n"," ");
        foreach(var pin in package.Pins)
        {
            var assignment=project.Pins.FirstOrDefault(a=>a.Pin==pin.Gpio);
            text.AppendLine($"| {pin.Number} | {Cell(pin.Name)} | {Cell(assignment?.Function??"—")} | {Cell(assignment?.Label??"")} | {Cell(assignment is null?"—":PinRouting.Describe(project,assignment.Pin,assignment.Function).Label)} |");
        }
        text.AppendLine("\n## 外设参数\n\n| 外设 | 工作模式 | 参数 |\n|---|---|---|");
        foreach(var p in ConfigValidator.EffectivePeripherals(project))
            text.AppendLine($"| {p.Instance} | {PeripheralCatalog.Definitions.GetValueOrDefault(p.Kind)?.Mode??p.Kind} | {Cell(string.Join(", ",p.Parameters.Select(k=>$"{k.Key}={k.Value}")))}{(p.ClockSource.Length>0?" Clock="+p.ClockSource:"")} |");
        text.AppendLine("\n## DMA 与中断需求\n\n| 外设 | DMA | 中断 | 缓冲 |\n|---|---|---|---|");
        foreach(var entry in ResourceAllocation.Describe(project))text.AppendLine($"| {entry.Instance} | {entry.Dma} | {entry.Interrupt} | {entry.Detail} |");
        text.AppendLine("\n## 配置检查\n");
        foreach(var d in ConfigValidator.Validate(project))text.AppendLine($"- {d.Severity} · {d.Category}：{d.Message} {d.Suggestion}");
        text.AppendLine("\n## 数据来源\n");
        foreach(var source in DatabaseProvenance.Describe(project))text.AppendLine($"- [{source.Name}]({source.Url}) · {source.Revision}{(source.Sha256.Length>0?" · SHA-256 `"+source.Sha256+"`":"")}");
        return text.ToString();
    }
}
