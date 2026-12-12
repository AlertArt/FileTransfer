namespace FileTransferApp.Services;

/// <summary>跨平台文件选择器抽象</summary>
public interface IFilePickerService
{
    /// <summary>弹出文件选择对话框，返回所选文件的本地路径列表</summary>
    Task<string[]> PickFilesAsync();

    /// <summary>
    /// 弹出目录选择对话框，返回所选目录的本地路径；平台不支持目录选择时返回 null。
    /// 当前仅桌面端提供真正可用的实现（Android SAF 目录树需要逐层遍历，暂未支持）。
    /// </summary>
    Task<string?> PickFolderAsync();
}
