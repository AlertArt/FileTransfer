using System.IO;
using FileTransferApp.Core.Services.Interfaces;

namespace FileTransferApp.Core.Services;

/// <summary>
/// "默认存储位置"（接收目录）设置的持久化与解析（纯逻辑，可单测）。
/// 仅在桌面端启用；Android/iOS 的接收目录仍由各自存储实现固定。
/// key=receive-directory，值为规范化后的绝对目录路径；缺失/相对路径视为未设置（回退内置默认）。
/// </summary>
public static class ReceiveDirectorySettings
{
    public const string Key = "receive-directory";

    /// <summary>规范化目录路径：去首尾空白、转完整路径、去末尾分隔符；非绝对路径或非法返回 null。</summary>
    public static string? Normalize(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return null;
        var path = directory.Trim();
        try
        {
            if (!Path.IsPathFullyQualified(path)) return null;
            path = Path.GetFullPath(path);
            path = Path.TrimEndingDirectorySeparator(path);
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取用户自定义接收目录；未设置或保存值非法时返回 null。</summary>
    public static string? ReadCustomDirectory(ISettingsStore? store)
        => Normalize(store?.ReadRaw(Key));

    /// <summary>保存自定义接收目录；传入非法/相对路径时不写入并返回 false。</summary>
    public static bool TrySetCustomDirectory(ISettingsStore? store, string? directory)
    {
        var normalized = Normalize(directory);
        if (normalized is null) return false;
        store?.WriteRaw(Key, normalized);
        return true;
    }

    /// <summary>清除自定义接收目录（恢复默认保存位置）。</summary>
    public static void ClearCustomDirectory(ISettingsStore? store) => store?.Remove(Key);

    /// <summary>
    /// 解析生效的接收目录：自定义目录存在或可创建则使用它；
    /// 否则（未设置 / 目录不可用，如磁盘已卸载、无写权限、路径被同名文件占用）回退到内置默认目录。
    /// </summary>
    public static string ResolveEffectiveDirectory(ISettingsStore? store, string defaultDirectory)
    {
        var custom = ReadCustomDirectory(store);
        if (custom is null) return defaultDirectory;
        try
        {
            Directory.CreateDirectory(custom);
            return custom;
        }
        catch
        {
            return defaultDirectory;
        }
    }
}
