using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

internal static class Stm32Hal2ClockUiText
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Regex Bound = new(@"^\$get\('peripheral\.isBound','([A-Za-z0-9_]+)'\)$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(30));

    public static string Describe(Stm32Hal2ClockNode node)
    {
        var b = new StringBuilder();
        void Line(string s) => b.AppendLine(s);
        Line(string.IsNullOrWhiteSpace(node.Label) || node.Label == node.Id ? node.Id : $"{node.Label} · {node.Id}");
        Line("类型：" + (node.Kind switch
        {
            "fixedSource" => "固定时钟源", "variableSource" => "可变时钟源", "distinctFrequencieOscillator" => "可选频率振荡器",
            "multiplexor" => "时钟源选择器", "divider" => "分频器", "multiplier" => "倍频器",
            "fractionalValue" => "小数倍频控制", "editableValue" => "频率输出", "RectangularShape" => "示意图标注",
            _ => node.Kind
        }));
        if (!node.IsDecoration)
        {
            Line("名义计算：" + Frequency(node.ComputedHz));
            if (node.DeclaredHz.HasValue || node.IsFrequencyOutput) Line("声明频率：" + Frequency(node.DeclaredHz));
            if (node.RecordedHz.HasValue || node.IsFrequencyOutput) Line("记录频率：" + Frequency(node.RecordedHz));
            if (node.MatchesDeclaredFrequency == false)
                Line("注意：按默认选择计算的频率与资料声明不一致，两者均保留，不能当作硬件实测值。");
            if (node.RawDefault.Length > 0 || node.RawValue.Length > 0)
                Line("默认原值：" + Val(node.RawDefault) + "；记录原值：" + Val(node.RawValue));
            if (node.Minimum.HasValue || node.Maximum.HasValue)
            {
                bool fractional = node.Kind == "fractionalValue";
                string Format(decimal? x) => x.HasValue ? (fractional ? x.Value.ToString("G29", Inv) : Frequency(x)) : "未列出";
                Line((fractional ? "小数分子范围" : "资料频率范围") + $"：下限 {Format(node.Minimum)}；上限 {Format(node.Maximum)}");
                if (node.NominalWithinBounds == false) Line("注意：名义频率超出上述范围，不代表可用配置。");
            }
            if (node.TrustZoneResource) Line("涉及 TrustZone；本页未确认安全上下文。");
            if (node.ClockedInstances.Count != 0) Line("关联实例：" + string.Join("、", node.ClockedInstances) + "（具体订货号可能裁剪）");
            if (node.MuxInputs.Count != 0)
                Line("候选源：" + string.Join("；", node.MuxInputs.Select(i => $"{i.Id} ← {i.From}" +
                    (i.Id == node.RawDefault ? "（描述符默认）" : ""))));
            if (node.Choices.Count != 0)
                Line("描述符候选值：" + string.Join("、", node.Choices.Select(x => x.Token + (x.Removed ? "（已移除）" : ""))));
            foreach (var a in node.Actions)
            {
                string op = a.Type switch { "enable" => "启用条件", "set" => "设置条件", _ => "资料条件 " + a.Type };
                var ids = BoundInstances(a.Condition);
                if (ids is not null) Line(op + "：先在外设配置中绑定" + string.Join(" 或 ", ids) + "（未判定是否满足）。");
                else Line(op + "：由描述符定义，未判定是否满足。");
                if (!string.IsNullOrWhiteSpace(a.Condition)) Line("条件原文：" + a.Condition);
                if (!string.IsNullOrWhiteSpace(a.Message)) Line("资料说明：" + a.Message);
                if (a.Choices.Count != 0) Line("条件候选值：" + string.Join("、", a.Choices.Select(x => x.Token + (x.Removed ? "（已移除）" : ""))));
            }
            if (node.RequiresContext) Line("该节点或其上游依赖实际配置；此页仅读取描述符，不设置寄存器。");
        }
        if (!string.IsNullOrWhiteSpace(node.Description)) Line("节点说明：" + node.Description);
        return b.ToString().TrimEnd();
    }

    public static string Diagnostic(Stm32Hal2ClockDiagnostic d)
    {
        var description = d.Code switch
        {
            "DeclaredFrequencyConflict" => "名义计算与资料声明的频率不一致。",
            "DeclaredLimitConflict" => "名义频率超出资料声明的上下限。",
            "DefaultValueConflict" => "默认值与记录值不一致；名义计算采用默认值。",
            "MissingOutputTarget" => "找不到图中引用的下游节点。",
            "UnpairedMuxInput" => "选择器输入在上游缺少对应连线。",
            "UnpairedMuxTarget" => "上游连线在选择器中缺少对应输入。",
            "UnresolvedMuxDefault" => "找不到与默认选项唯一对应且相连的输入。",
            "Cycle" => "默认时钟路径形成环路，不能计算。",
            "UnsupportedNodeType" => "暂未识别此类时钟节点。",
            "NumericOverflow" => "数值超出可计算范围。",
            "UnresolvedFrequency" => "资料不足以推出此节点的名义频率。",
            "UnresolvedFraction" => "小数分子、分母或所属倍频器未能确认。",
            _ => "描述符诊断：" + d.Message
        };
        return description + " [" + d.Code + "]";
    }

    private static string?[]? BoundInstances(string raw)
    {
        // Present only a single canonical predicate, or its OR chain. Unknown
        // operators and conditions are always left verbatim; never execute them.
        if (string.IsNullOrEmpty(raw) || raw.Length > 2048) return null;
        var parts = raw.Split("||", StringSplitOptions.None);
        var ids = new string?[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            var m = Bound.Match(parts[i].Trim());
            if (!m.Success) return null;
            ids[i] = m.Groups[1].Value;
        }
        return ids;
    }

    private static string Val(string raw) => string.IsNullOrWhiteSpace(raw) ? "未列出" : raw;
    private static string Frequency(decimal? h)
    {
        if (h is not {} hz) return "未知";
        string exact = hz.ToString("G29", Inv) + " Hz";
        if (hz < 1000m) return exact;
        decimal unit = hz >= 1_000_000m ? 1_000_000m : 1_000m;
        string suffix = unit == 1_000_000m ? " MHz" : " kHz";
        return (hz / unit).ToString("0.######", Inv) + suffix + "（" + exact + "）";
    }
}
