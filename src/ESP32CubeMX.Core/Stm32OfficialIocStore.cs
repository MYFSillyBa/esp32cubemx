using System.Globalization;
using System.Text;

namespace ESP32CubeMX.Core;

/// <summary>
/// Saves the exact native-confirmed classic STM32 IOC properties snapshot. This is
/// neither serialization of SECubemx's editor document nor a CubeMX2 IOC2 converter.
/// </summary>
public static class Stm32OfficialIocStore
{
    public const string Extension = ".ioc";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>
    /// A new file is created atomically. Existing files are protected by default:
    /// a byte-identical snapshot is a no-op, otherwise the caller must explicitly
    /// authorize replacing a valid IOC for the same exact device and context.
    /// Caller retains additional policy for imported originals and managed output.
    /// </summary>
    public static void SaveVerified(string path, Stm32OfficialProject project, bool allowSameDeviceOverwrite = false)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("必须指定 IOC 保存路径。", nameof(path));
        path = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase))
            throw Reject("传统 STM32 IOC 必须使用 .ioc 文件名。");
        if (project.FormatVersion != Stm32OfficialProjectStore.CurrentFormatVersion
            || project.ValidationSource != "Native" || string.IsNullOrWhiteSpace(project.VerifiedIoc)
            || project.VerifiedFingerprint != Stm32OfficialProjectStore.Fingerprint(project)
            || (project.Actions?.Count ?? 0) != 0 || project.InitialIoc != project.VerifiedIoc)
            throw Reject("当前工程存在未验证的改动；请先完成本地原生校验。");

        var (snapshot, reference) = ReadCompleteIoc(project.VerifiedIoc);
        if (!Stm32IocDocument.MatchesReference(snapshot, project.ReferenceName))
            throw Reject("已校验快照与当前工程的芯片不一致。");
        string? context = Context(snapshot);
        string? selected = string.IsNullOrWhiteSpace(project.ContextProjectName) ? null : project.ContextProjectName.Trim();
        if (project.TrustZoneMode is { } mode)
        {
            string expected = Stm32OfficialTrustZone.ContextFor(mode);
            if (selected is not null && selected != expected)
                throw Reject("工程上下文设置不一致。");
            selected = expected;
        }
        if (context != selected)
            throw Reject("已校验快照与当前工程的上下文不一致。");

        byte[] desired = Utf8.GetBytes(project.VerifiedIoc);
        byte[]? original = null;
        if (Directory.Exists(path)) throw Reject("IOC 保存位置必须是文件，不是文件夹。");
        if (File.Exists(path))
        {
            RejectLink(path);
            original = File.ReadAllBytes(path);
            if (original.AsSpan().SequenceEqual(desired)) return;
            if (!allowSameDeviceOverwrite)
                throw Reject("目标文件已存在；请选择新文件，或明确确认覆盖同型号的 IOC。");
            using var input = new StreamReader(new MemoryStream(original, writable: false), Utf8, detectEncodingFromByteOrderMarks: true);
            var (existing, existingReference) = ReadCompleteIoc(input.ReadToEnd());
            if (!Same(reference, existingReference) || Context(existing) != context
                || !Same(snapshot["Mcu.Name"], existing["Mcu.Name"])
                || !Same(snapshot["Mcu.Family"], existing["Mcu.Family"])
                || !Same(snapshot["Mcu.Package"], existing["Mcu.Package"])
                || snapshot["File.Version"] != existing["File.Version"])
                throw Reject("目标不是同一芯片、封装、上下文与格式版本的 IOC；原文件未更改。");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(desired);
                file.Flush(flushToDisk: true);
            }
            if (original is not null)
            {
                // Refuse if a second editor changed the target while this one saved.
                RejectLink(path);
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(original))
                    throw Reject("保存期间目标已变化；为保护原文件，未覆盖。");
            }
            File.Move(temporary, path, overwrite: original is not null);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string? Context(IReadOnlyDictionary<string, string> fields)
    {
        string? context = Stm32IocDocument.GetValue(fields, "Mcu.ContextProject")?.Trim();
        return string.IsNullOrEmpty(context) ? null : context;
    }
    private static InvalidDataException Reject(string message) => new(message);
    private static void RejectLink(string file)
    {
        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            throw Reject("不通过链接覆盖 IOC 文件；请另存为普通文件。");
    }

    // A conservative structural check, not a substitute for device rule validation.
    // Require the real classic CubeMX properties identity and active indexed entries;
    // allow additional unknown vendor keys and residual inactive entries.
    private static (IReadOnlyDictionary<string, string> Fields, string Reference) ReadCompleteIoc(string text)
    {
        var trimmed = text.AsSpan().TrimStart();
        if (trimmed.IsEmpty || trimmed[0] is '{' or '[' or '<' || text.Contains('\0'))
            throw Reject("目标内容不是传统 STM32 IOC 属性格式；原文件未更改。");
        var fields = Stm32IocDocument.Parse(text);
        var reference = Stm32IocDocument.IdentifyReference(fields);
        if (reference is null || !reference.StartsWith("STM32", StringComparison.OrdinalIgnoreCase)
            || !fields.TryGetValue("File.Version", out var version)
            || !int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out int v) || v <= 0
            || new[] {"Mcu.Name", "Mcu.Family", "Mcu.Package"}.Any(k => !fields.TryGetValue(k, out var s) || string.IsNullOrWhiteSpace(s)))
            throw Reject("IOC 缺少芯片或文件版本信息，不能安全覆盖。");
        CheckIndex(fields, "Mcu.PinsNb", "Mcu.Pin", isPin: true);
        CheckIndex(fields, "Mcu.IPNb", "Mcu.IP", isPin: false);
        return (fields, reference);
    }

    private static void CheckIndex(IReadOnlyDictionary<string, string> fields, string countKey, string prefix, bool isPin)
    {
        if (!fields.TryGetValue(countKey, out var raw)
            || !int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int count)
            || count < 0 || count > fields.Count)
            throw Reject("IOC 索引数量不完整：" + countKey);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i=0; i<count; i++)
        {
            string key = prefix + i.ToString(CultureInfo.InvariantCulture);
            if (!fields.TryGetValue(key, out var name) || string.IsNullOrWhiteSpace(name) || !seen.Add(name))
                throw Reject("IOC 缺少或重复索引对象：" + key);
            if (isPin && string.IsNullOrWhiteSpace(Stm32IocDocument.GetValue(fields, name+".Signal") ??
                                                  Stm32IocDocument.GetValue(fields, key+".Signal")))
                throw Reject("IOC 引脚缺少信号：" + name);
        }
    }
}
