namespace FileTransferApp.Core.Security;

/// <summary>
/// 相对路径清洗：把对端在 <c>/prepare</c> 里声明（或本端要拼出）的"子目录"规范化为
/// 安全的、只能向下钻取的相对路径。
///
/// 安全目标（防路径穿越）：无论对端传什么，结果都不得逃逸接收目录——
/// <list type="bullet">
///   <item>绝对路径 / 盘符 / UNC：整体丢弃，退化为空串（落在接收根目录）</item>
///   <item><c>..</c> 段：直接剔除（<c>a/../../b</c> → <c>a/b</c>，而不是 <c>../b</c>）</item>
///   <item>非法文件名字符、保留设备名（CON/NUL/COM1…）：替换或加后缀</item>
///   <item>超长段（&gt;96 字符）与超深路径（&gt;16 层）：截断，避免 Windows MAX_PATH 与递归炸弹</item>
/// </list>
/// 输出统一用 <c>/</c> 分隔，空串表示"就在接收根目录下"。
/// </summary>
public static class SafeRelativePath
{
    /// <summary>最大目录层数</summary>
    public const int MaxDepth = 16;

    /// <summary>单段最大长度（字符）</summary>
    public const int MaxSegmentLength = 96;

    private static readonly char[] InvalidChars = { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>清洗相对目录；非法/危险输入一律退化为空串（接收根目录）。</summary>
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

        // 归一化分隔符后判断是否为绝对路径：Windows 盘符（C:）、UNC（\\server）、Unix 根（/）
        var unified = raw.Replace('\\', '/').Trim();
        if (unified.Length == 0) return string.Empty;
        if (unified.StartsWith('/')) return string.Empty;
        if (unified.Length >= 2 && unified[1] == ':') return string.Empty;

        var segments = unified.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var safe = new List<string>(Math.Min(segments.Length, MaxDepth));

        foreach (var rawSegment in segments)
        {
            if (safe.Count >= MaxDepth) break;

            var segment = rawSegment.Trim();

            // 丢弃空段与当前目录；".." 直接剔除（而不是保留），保证只能向下
            if (segment.Length == 0 || segment == "." ) continue;
            if (segment == "..") continue;

            foreach (var bad in InvalidChars)
                segment = segment.Replace(bad, '_');

            // 控制字符（0x00-0x1F）一并替换
            if (segment.Any(char.IsControl))
                segment = new string(segment.Select(c => char.IsControl(c) ? '_' : c).ToArray());

            // Windows 不允许段结尾是空格或点
            segment = segment.TrimEnd(' ', '.');

            if (segment.Length > MaxSegmentLength)
                segment = segment[..MaxSegmentLength];

            if (segment.Length == 0) continue;

            // 保留设备名：加下划线后缀，否则 Windows 上创建目录会失败
            if (ReservedNames.Contains(segment))
                segment += "_";

            safe.Add(segment);
        }

        return safe.Count == 0 ? string.Empty : string.Join('/', safe);
    }

    /// <summary>是否存在会逃逸接收目录的危险段（仅用于诊断/日志，不作为拦截依据）。</summary>
    public static bool ContainsTraversal(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var unified = raw.Replace('\\', '/');
        return unified.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(s => s.Trim() == "..");
    }
}
