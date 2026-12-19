using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;

namespace FileTransferApp.Services;

/// <summary>
/// 基于 Avalonia StorageProvider 的跨平台文件选择器（桌面 / Android / iOS）。
/// 桌面端从 MainWindow 获取 StorageProvider；移动端从当前活动的 TopLevel 获取。
/// 关键：优先使用 MainView 自身 (UserControl) 反查 TopLevel，即可同时兼容
///   - ClassicDesktopStyleApplicationLifetime (桌面)
///   - ISingleViewApplicationLifetime (单视图 Android/iOS)
///   - IActivityApplicationLifetime (Avalonia 12 Android Activity)
/// 这三种 lifetime。
/// </summary>
public sealed class AvaloniaFilePickerService : IFilePickerService
{
    private readonly ILocalizationService _loc;

    public AvaloniaFilePickerService(ILocalizationService localization) => _loc = localization;

    public async Task<string[]> PickFilesAsync()
    {
        var provider = ResolveStorageProvider();
        if (provider is null) return Array.Empty<string>();

        var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _loc.GetString("FilePicker.Title"),
            AllowMultiple = true
        });

        return files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(p => p!)
            .ToArray();
    }

    /// <summary>
    /// 目录选择。桌面端可用；移动端（Android/iOS）StorageProvider 的目录选择要么不支持、
    /// 要么无法拿到可直接读写的本地路径，此时返回 null，由 ViewModel 提示"当前平台不支持"。
    /// </summary>
    public async Task<string?> PickFolderAsync(string? title = null)
    {
        var provider = ResolveStorageProvider();
        if (provider is null) return null;

        // Android 走原生 SAF 文件选择器（同名接口另有实现），这里必然不是 Android；
        // iOS 的 UIDocumentPicker 目录选择无法给出可 System.IO 读取的路径，直接判为不支持。
        if (OperatingSystem.IsIOS() || OperatingSystem.IsAndroid()) return null;

        try
        {
            if (!provider.CanPickFolder) return null;

            var folders = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title ?? _loc.GetString("FilePicker.FolderTitle"),
                AllowMultiple = false
            });

            return folders
                .Select(f => f.TryGetLocalPath())
                .FirstOrDefault(p => !string.IsNullOrEmpty(p));
        }
        catch (Exception)
        {
            // 平台未实现 / 用户取消后抛出的异常：统一视为"未选择"
            return null;
        }
    }

    /// <summary>按 lifetime 类型反查 StorageProvider（桌面 / 单视图 / Avalonia 12 Activity 三种）。</summary>
    private static IStorageProvider? ResolveStorageProvider()
    {
        IStorageProvider? provider = null;

        // 策略 1：桌面端：ClassicDesktopStyleApplicationLifetime.MainWindow
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            && desktop.MainWindow is not null)
        {
            provider = desktop.MainWindow.StorageProvider;
        }
        // 策略 2：单视图生命周期（Avalonia.Android / Avalonia.iOS）
        else if (Avalonia.Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime singleView
                 && singleView.MainView is not null)
        {
            var tl = TopLevel.GetTopLevel(singleView.MainView);
            provider = tl?.StorageProvider;
        }
        // 策略 3：Activity 生命周期 (Avalonia 12 Android)：
        // 用反射拿到 IActivityApplicationLifetime.MainViewFactory 并调用，然后再走一次 GetTopLevel。
        else if (Avalonia.Application.Current?.ApplicationLifetime is not null)
        {
            var lifetime = Avalonia.Application.Current.ApplicationLifetime;
            var lifetimeType = lifetime.GetType();
            var factoryProp = lifetimeType.GetProperty("MainViewFactory");
            if (factoryProp is not null && factoryProp.GetValue(lifetime) is Delegate factory)
            {
                try
                {
                    if (factory.DynamicInvoke() is Visual v)
                    {
                        var tl = TopLevel.GetTopLevel(v);
                        provider = tl?.StorageProvider;
                    }
                }
                catch
                {
                    // ignore: 工厂可能抛出或者创建出非可视对象，退回到最后兜底
                }
            }
        }

        return provider;
    }
}
