using FileTransferApp.Core.Services;
using Xunit;

namespace FileTransferApp.Core.Tests;

/// <summary>文件夹递归扫描：相对路径、字节统计、文件数上限与空目录处理。</summary>
public class FolderScannerTests : IDisposable
{
    private readonly string _root;

    public FolderScannerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "fta-scan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* ignore */ }
    }

    private void WriteFile(string relative, int size)
    {
        var full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, new byte[size]);
    }

    [Fact]
    public void Scan_NestedFiles_KeepsRelativeStructure()
    {
        WriteFile("a.txt", 10);
        WriteFile("docs/b.txt", 20);
        WriteFile("docs/deep/c.txt", 30);

        var result = FolderScanner.Scan(_root);

        Assert.False(result.Truncated);
        Assert.Equal(3, result.Count);
        Assert.Equal(60, result.TotalBytes);
        Assert.Equal(new[] { "a.txt", "docs/b.txt", "docs/deep/c.txt" },
            result.Entries.Select(e => e.RelativePath).ToArray());
        Assert.All(result.Entries, e => Assert.True(File.Exists(e.FullPath)));
    }

    [Fact]
    public void Scan_TotalBytes_MatchesFileSizes()
    {
        WriteFile("x/one.bin", 1024);
        WriteFile("x/two.bin", 2048);

        var result = FolderScanner.Scan(_root);

        Assert.Equal(1024 + 2048, result.TotalBytes);
    }

    [Fact]
    public void Scan_EmptyFolder_ReturnsEmptyWithoutTruncation()
    {
        var result = FolderScanner.Scan(_root);

        Assert.Empty(result.Entries);
        Assert.Equal(0, result.TotalBytes);
        Assert.False(result.Truncated);
    }

    [Fact]
    public void Scan_EmptySubdirectories_DoNotProduceEntries()
    {
        Directory.CreateDirectory(Path.Combine(_root, "empty"));
        WriteFile("full/a.txt", 1);

        var result = FolderScanner.Scan(_root);

        Assert.Single(result.Entries);
        Assert.Equal("full/a.txt", result.Entries[0].RelativePath);
    }

    [Fact]
    public void Scan_StopsAtMaxFiles_AndFlagsTruncated()
    {
        WriteFile("1.txt", 1);
        WriteFile("2.txt", 1);
        WriteFile("3.txt", 1);

        var result = FolderScanner.Scan(_root, maxFiles: 2);

        Assert.True(result.Truncated);
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void Scan_MissingDirectory_Throws()
    {
        var missing = Path.Combine(_root, "nope", "deeper");
        Assert.Throws<DirectoryNotFoundException>(() => FolderScanner.Scan(missing));
    }

    [Theory]
    [InlineData("docs/a.txt", "docs")]
    [InlineData("a.txt", "")]
    [InlineData(null, "")]
    [InlineData("", "")]
    public void DirectoryOf_ReturnsParentSegment(string? relative, string expected)
    {
        Assert.Equal(expected, FolderScanner.DirectoryOf(relative));
    }
}
