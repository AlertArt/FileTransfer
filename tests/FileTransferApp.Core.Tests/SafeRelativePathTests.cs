using FileTransferApp.Core.Security;
using Xunit;

namespace FileTransferApp.Core.Tests;

/// <summary>
/// 相对路径清洗：文件夹接收的防穿越边界。核心断言是"任何输入都不能逃出接收根目录"。
/// </summary>
public class SafeRelativePathTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\System32")]
    [InlineData("c:/users/me")]
    [InlineData("\\\\server\\share")]
    public void Normalize_DropsAbsoluteOrEmptyInput(string? input)
    {
        Assert.Equal(string.Empty, SafeRelativePath.Normalize(input));
    }

    [Fact]
    public void Normalize_EliminatesParentTraversal()
    {
        // ".." 被剔除而不是保留 → 只能向下钻取
        Assert.Equal("a/b", SafeRelativePath.Normalize("a/../../b"));
        Assert.Equal("b", SafeRelativePath.Normalize("../../b"));
        Assert.Equal("docs/img", SafeRelativePath.Normalize("./docs/./img"));
    }

    [Fact]
    public void Normalize_ConvertsBackslashesToSlashes()
    {
        Assert.Equal("docs/sub", SafeRelativePath.Normalize("docs\\sub"));
    }

    [Fact]
    public void Normalize_ReplacesIllegalCharacters()
    {
        var result = SafeRelativePath.Normalize("a<b>c:d\"e|f?g*h");
        Assert.Equal("a_b_c_d_e_f_g_h", result);
    }

    [Fact]
    public void Normalize_CapsDepth()
    {
        var deep = string.Join("/", Enumerable.Repeat("d", SafeRelativePath.MaxDepth + 8));
        var result = SafeRelativePath.Normalize(deep);

        Assert.Equal(SafeRelativePath.MaxDepth, result.Split('/').Length);
    }

    [Fact]
    public void Normalize_TruncatesOverlongSegment()
    {
        var longName = new string('字', SafeRelativePath.MaxSegmentLength + 40);
        var result = SafeRelativePath.Normalize(longName);

        Assert.Equal(SafeRelativePath.MaxSegmentLength, result.Length);
    }

    [Theory]
    [InlineData("CON", "CON_")]
    [InlineData("nul", "nul_")]
    [InlineData("COM1", "COM1_")]
    [InlineData("docs/LPT9", "docs/LPT9_")]
    public void Normalize_EscapesWindowsReservedNames(string input, string expected)
    {
        Assert.Equal(expected, SafeRelativePath.Normalize(input));
    }

    [Fact]
    public void Normalize_TrimsTrailingDotsAndSpaces()
    {
        Assert.Equal("name", SafeRelativePath.Normalize("name..."));
        Assert.Equal("name", SafeRelativePath.Normalize("name   "));
    }

    [Theory]
    [InlineData("a/../b", true)]
    [InlineData("a/b", false)]
    [InlineData(null, false)]
    public void ContainsTraversal_DetectsParentSegments(string? input, bool expected)
    {
        Assert.Equal(expected, SafeRelativePath.ContainsTraversal(input));
    }
}
