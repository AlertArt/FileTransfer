using System.IO;

namespace FileTransferApp.Core.Services;

/// <summary>文件夹扫描得到的一个待发送文件：绝对路径 + 相对根目录的路径（统一 <c>/</c> 分隔）+ 大小。</summary>
public sealed record FolderEntry(string FullPath, string RelativePath, long Size);

/// <summary>
/// 扫描结果。<see cref="Truncated"/> 为 true 表示文件数超过上限，调用方应提示用户拆批发送，
/// 而不是静默丢掉一部分文件。
/// </summary>
public sealed record FolderScanResult(IReadOnlyList<FolderEntry> Entries, long TotalBytes, bool Truncated)
{
    public int Count => Entries.Count;
}

/// <summary>
/// 文件夹发送的文件枚举器：递归展开目录，产出"绝对路径 + 相对路径"对。
///
/// 规则：
/// <list type="bullet">
///   <item>跳过符号链接/目录联接（<see cref="FileAttributes.ReparsePoint"/>），避免环状递归与越界读取</item>
///   <item>跳过系统目录（<see cref="FileAttributes.System"/>，如回收站），隐藏文件/目录照常发送</item>
///   <item>空目录不为它创建传输任务（接收端也就不会创建空目录）</item>
///   <item>输出按相对路径排序，保证多设备/多次发送的任务顺序稳定</item>
/// </list>
/// </summary>
public static class FolderScanner
{
    /// <summary>默认文件数上限：超过则标记 Truncated，由 UI 提示拆批</summary>
    public const int DefaultMaxFiles = 5000;

    public static FolderScanResult Scan(string rootDirectory, int maxFiles = DefaultMaxFiles)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
            throw new ArgumentException("根目录不能为空", nameof(rootDirectory));

        var root = Path.GetFullPath(rootDirectory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"目录不存在: {root}");

        var entries = new List<FolderEntry>();
        long totalBytes = 0;
        var truncated = false;

        var pending = new Stack<(string Dir, string Relative)>();
        pending.Push((root, string.Empty));

        while (pending.Count > 0)
        {
            var (dir, relative) = pending.Pop();

            IEnumerable<string> subDirs;
            IEnumerable<string> files;
            try
            {
                subDirs = Directory.EnumerateDirectories(dir).ToList();
                files = Directory.EnumerateFiles(dir).ToList();
            }
            catch (UnauthorizedAccessException) { continue; }
            catch (IOException) { continue; }

            foreach (var sub in subDirs)
            {
                try
                {
                    var attrs = File.GetAttributes(sub);
                    if (attrs.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (attrs.HasFlag(FileAttributes.System)) continue;

                    var name = Path.GetFileName(sub);
                    var childRelative = relative.Length == 0 ? name : $"{relative}/{name}";
                    pending.Push((sub, childRelative));
                }
                catch (IOException) { /* 目录刚被删/无权限：跳过 */ }
                catch (UnauthorizedAccessException) { }
            }

            foreach (var file in files)
            {
                if (entries.Count >= maxFiles)
                {
                    truncated = true;
                    break;
                }

                try
                {
                    var info = new FileInfo(file);
                    if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;

                    var name = info.Name;
                    var childRelative = relative.Length == 0 ? name : $"{relative}/{name}";
                    entries.Add(new FolderEntry(info.FullName, childRelative, info.Length));
                    totalBytes += info.Length;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            if (truncated) break;
        }

        // 有序输出：按相对路径排序，UI 任务列表与对端落盘顺序一致
        entries.Sort(static (a, b) => string.CompareOrdinal(a.RelativePath, b.RelativePath));

        return new FolderScanResult(entries, totalBytes, truncated);
    }

    /// <summary>取相对路径的目录部分（不含文件名）；无子目录时返回空串。</summary>
    public static string DirectoryOf(string? relativePath)
    {
        if (string.IsNullOrEmpty(relativePath)) return string.Empty;
        var idx = relativePath.LastIndexOf('/');
        return idx <= 0 ? string.Empty : relativePath[..idx];
    }
}
