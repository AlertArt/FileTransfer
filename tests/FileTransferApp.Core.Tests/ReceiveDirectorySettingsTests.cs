using System.IO;
using FileTransferApp.Core.Services;
using FileTransferApp.Core.Services.Impl;
using Xunit;

namespace FileTransferApp.Core.Tests;

/// <summary>"默认存储位置"设置的规范化、持久化与失效回退逻辑。</summary>
public class ReceiveDirectorySettingsTests
{
    [Fact]
    public void ReadCustomDirectory_EmptyOrInvalid_ReturnsNull()
    {
        Assert.Null(ReceiveDirectorySettings.ReadCustomDirectory(null));
        Assert.Null(ReceiveDirectorySettings.ReadCustomDirectory(new InMemorySettingsStore()));

        var store = new InMemorySettingsStore();
        store.WriteRaw(ReceiveDirectorySettings.Key, "   ");
        Assert.Null(ReceiveDirectorySettings.ReadCustomDirectory(store));

        store.WriteRaw(ReceiveDirectorySettings.Key, "relative/folder");
        Assert.Null(ReceiveDirectorySettings.ReadCustomDirectory(store));
    }

    [Fact]
    public void TrySetCustomDirectory_NormalizesAndRoundTrips()
    {
        var store = new InMemorySettingsStore();
        var dir = Path.Combine(Path.GetTempPath(), "fta-receive-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.True(ReceiveDirectorySettings.TrySetCustomDirectory(store, "  " + dir + Path.DirectorySeparatorChar + " "));
            var read = ReceiveDirectorySettings.ReadCustomDirectory(store);
            Assert.Equal(Path.GetFullPath(dir), read);
            Assert.False(read!.EndsWith(Path.DirectorySeparatorChar));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void TrySetCustomDirectory_RejectsRelativePath_KeepsExistingValue()
    {
        var store = new InMemorySettingsStore();
        var dir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "fta-receive-" + Guid.NewGuid().ToString("N")));
        Assert.True(ReceiveDirectorySettings.TrySetCustomDirectory(store, dir));
        Assert.False(ReceiveDirectorySettings.TrySetCustomDirectory(store, "relative/folder"));
        Assert.Equal(dir, ReceiveDirectorySettings.ReadCustomDirectory(store));
    }

    [Fact]
    public void ClearCustomDirectory_RestoresDefault()
    {
        var store = new InMemorySettingsStore();
        Assert.True(ReceiveDirectorySettings.TrySetCustomDirectory(store, Path.GetTempPath()));
        Assert.NotNull(ReceiveDirectorySettings.ReadCustomDirectory(store));

        ReceiveDirectorySettings.ClearCustomDirectory(store);
        Assert.Null(ReceiveDirectorySettings.ReadCustomDirectory(store));
    }

    [Fact]
    public void ResolveEffectiveDirectory_UsesCustomAndCreatesIt()
    {
        var store = new InMemorySettingsStore();
        var root = Path.Combine(Path.GetTempPath(), "fta-receive-" + Guid.NewGuid().ToString("N"));
        var custom = Path.Combine(root, "nested");
        var fallback = Path.Combine(root, "default");
        try
        {
            Assert.True(ReceiveDirectorySettings.TrySetCustomDirectory(store, custom));
            var effective = ReceiveDirectorySettings.ResolveEffectiveDirectory(store, fallback);
            Assert.Equal(Path.GetFullPath(custom), effective);
            Assert.True(Directory.Exists(custom));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void ResolveEffectiveDirectory_CustomUnavailable_FallsBackToDefault()
    {
        var store = new InMemorySettingsStore();
        var root = Path.Combine(Path.GetTempPath(), "fta-receive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var occupiedPath = Path.Combine(root, "occupied");
        File.WriteAllText(occupiedPath, "x");
        var fallback = Path.Combine(root, "default");
        try
        {
            // 把同名文件所在路径当目录保存：Directory.CreateDirectory 会失败 → 回退默认目录
            Assert.True(ReceiveDirectorySettings.TrySetCustomDirectory(store, occupiedPath));
            Assert.Equal(fallback, ReceiveDirectorySettings.ResolveEffectiveDirectory(store, fallback));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void ResolveEffectiveDirectory_NoCustom_ReturnsDefault()
    {
        var store = new InMemorySettingsStore();
        Assert.Equal(@"C:\default", ReceiveDirectorySettings.ResolveEffectiveDirectory(store, @"C:\default"));
        Assert.Equal(@"C:\default", ReceiveDirectorySettings.ResolveEffectiveDirectory(null, @"C:\default"));
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch { /* ignore */ }
    }
}
