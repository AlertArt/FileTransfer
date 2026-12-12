using System.Text;
using System.Text.Json;
using FileTransferApp.Core.Models;
using FileTransferApp.Core.Services.Impl;
using Xunit;

namespace FileTransferApp.Core.Tests;

/// <summary>
/// 文件夹传输的协议兼容性：RelativePath 是"可选新增字段"，
/// 必须满足 ① 新版发送端能带上 ② 旧版对端（无该字段）仍能解析 ③ 旧版接收端遇到新字段不报错。
/// </summary>
public class FolderTransferProtocolTests
{
    [Fact]
    public void PrepareRequest_SerializesRelativePath_AsCamelCase()
    {
        var json = TransferHttpServer.Serialize(new PrepareRequest
        {
            FileId = "abc",
            FileName = "a.txt",
            FileSize = 1,
            RelativePath = "docs/sub",
        });

        Assert.Contains("\"relativePath\":\"docs/sub\"", json);
    }

    [Fact]
    public void PrepareRequest_NullRelativePath_SerializesAsNull_AndOldPeerIgnoresIt()
    {
        // 服务端 JsonOpts 未开启 DefaultIgnoreCondition，null 会显式写成 "relativePath":null。
        // 旧版对端（其 PrepareRequest 无此属性）反序列化时会直接忽略未知字段，因此是安全的。
        var json = TransferHttpServer.Serialize(new PrepareRequest { FileId = "abc", FileName = "a.txt" });

        Assert.Contains("\"relativePath\":null", json);
    }

    [Fact]
    public void PrepareRequest_OldPayloadWithoutRelativePath_StillDeserializes()
    {
        // 旧版发送端（v1.1.x）的真实报文：没有 relativePath 字段
        var legacy = Encoding.UTF8.GetBytes(
            "{\"fileId\":\"f1\",\"fileName\":\"photo.jpg\",\"fileSize\":1024,\"chunkSize\":2097152,\"sha256\":\"\",\"thumbnailBase64\":null,\"thumbnailMimeType\":null}");

        var parsed = TransferHttpServer.Deserialize<PrepareRequest>(legacy);

        Assert.NotNull(parsed);
        Assert.Equal("photo.jpg", parsed!.FileName);
        Assert.Null(parsed.RelativePath);
    }

    [Fact]
    public void PrepareRequest_NewPayloadWithRelativePath_Deserializes()
    {
        var body = Encoding.UTF8.GetBytes(
            "{\"fileId\":\"f2\",\"fileName\":\"b.txt\",\"fileSize\":10,\"chunkSize\":2097152,\"sha256\":\"\",\"relativePath\":\"docs/sub\"}");

        var parsed = TransferHttpServer.Deserialize<PrepareRequest>(body);

        Assert.NotNull(parsed);
        Assert.Equal("docs/sub", parsed!.RelativePath);
    }

    [Fact]
    public void FileMetadata_RoundTripsRelativePath()
    {
        var json = JsonSerializer.Serialize(new FileMetadata
        {
            FileId = "x",
            FileName = "c.bin",
            FileSize = 5,
            RelativePath = "a/b/c",
        });

        var back = JsonSerializer.Deserialize<FileMetadata>(json)!;

        Assert.Equal("a/b/c", back.RelativePath);
    }
}
