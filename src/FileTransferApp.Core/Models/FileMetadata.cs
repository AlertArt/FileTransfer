using System.Text.Json.Serialization;
using FileTransferApp.Core.Protocols;

namespace FileTransferApp.Core.Models;

/// <summary>
/// 文件元数据。传输前在 /prepare 握手中交换：文件名、总大小、SHA256、切片大小与缩略图。
/// </summary>
public sealed class FileMetadata
{
    public string FileId { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public int ChunkSize { get; set; } = ProtocolConstants.ChunkSize;
    public string Sha256 { get; set; } = string.Empty;
    public string? ThumbnailBase64 { get; set; }
    public string? ThumbnailMimeType { get; set; }

    /// <summary>
    /// 文件夹发送时的相对子目录（<c>/</c> 分隔，不含文件名）。为 null/空表示直接落在接收目录，
    /// 与旧版本对端（不认识该字段）互通时恒为 null。
    /// </summary>
    public string? RelativePath { get; set; }

    [JsonIgnore]
    public int TotalChunks => FileSize <= 0
        ? 0
        : (int)((FileSize + ChunkSize - 1) / ChunkSize);
}

/// <summary>/prepare 请求体</summary>
public sealed class PrepareRequest
{
    public string FileId { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public int ChunkSize { get; set; } = ProtocolConstants.ChunkSize;
    public string Sha256 { get; set; } = string.Empty;
    public string? ThumbnailBase64 { get; set; }
    public string? ThumbnailMimeType { get; set; }

    /// <summary>
    /// 文件夹发送时的相对子目录（<c>/</c> 分隔）。可选字段：旧版本对端反序列化时忽略，
    /// 接收端必须经 <c>SafeRelativePath.Normalize</c> 清洗后才可用于拼接落盘路径。
    /// </summary>
    public string? RelativePath { get; set; }
}

/// <summary>/prepare 响应体：接收端是否同意并回传已存在的切片索引以进行续传</summary>
public sealed class PrepareResponse
{
    public bool Accepted { get; set; }
    public int[] ReceivedChunks { get; set; } = Array.Empty<int>();
    public string? Reason { get; set; }
}
