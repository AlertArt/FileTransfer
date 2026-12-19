using FileTransferApp.Services;

namespace FileTransferApp.Android.Services;

/// <summary>
/// Android 原生文件选择器：委托当前 MainActivity 启动系统 SAF 文档选择器
/// （ACTION_OPEN_DOCUMENT），避免依赖 Avalonia StorageProvider。
/// </summary>
public sealed class AndroidFilePickerService : IFilePickerService
{
    public Task<string[]> PickFilesAsync()
    {
        var activity = MainActivity.Current;
        if (activity is null)
        {
            global::Android.Util.Log.Warn("FTA.FILE", "PICK-NO-ACTIVITY");
            return Task.FromResult(Array.Empty<string>());
        }
        return activity.PickFilesNativeAsync();
    }

    /// <summary>
    /// Android 目录选择暂不支持：SAF 的 ACTION_OPEN_DOCUMENT_TREE 返回的是 content:// 树 uri，
    /// 需要逐层 DocumentFile 遍历并用流读写，无法映射成可读的本地路径，因此返回 null 由 UI 提示。
    /// </summary>
    public Task<string?> PickFolderAsync(string? title = null) => Task.FromResult<string?>(null);
}