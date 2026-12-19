using System;
using System.Diagnostics;
using System.IO;
using Avalonia;
using FileTransferApp.Core.Models;
using FileTransferApp.Core.Services.Impl;
using FileTransferApp.Core.Services.Interfaces;
using FileTransferApp.Desktop.Services;
using FileTransferApp.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FileTransferApp.Desktop;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        AttachFileTraceListener();
        ConfigureServices();
        // 检测开机自启拉起（WindowsAutoStartService 注册命令行时带 --autostart）
        App.IsAutoStartLaunch = args.Contains(AutoStartConstants.AutoStartArg);
        // 后台异步注册防火墙规则，不阻塞 UI 启动；非管理员权限时静默失败
        if (OperatingSystem.IsWindows())
            _ = Task.Run(WindowsFirewallRegistrar.EnsureInboundRule);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>把 Trace 输出写入 EXE 同级目录 fta.trace.log（不可写时回退到 LocalAppData）。
    /// core 服务（FTA.CTRL 控制命令、FTA.HTTP 等）与 Avalonia LogToTrace 都经 Trace, 便于用日志排查对端同步问题。</summary>
    private static void AttachFileTraceListener()
    {
        try
        {
            var logPath = Path.Combine(AppContext.BaseDirectory, "fta.trace.log");
            try
            {
                Directory.CreateDirectory(AppContext.BaseDirectory);
                using var probe = File.Open(logPath, FileMode.Append, FileAccess.Write);
            }
            catch
            {
                logPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "FileTransferApp", "fta.trace.log");
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            }
            Trace.AutoFlush = true;
            // 带大小上限 + 轮转，避免长时间运行/大文件传输把日志撑大
            Trace.Listeners.Add(new FileTransferApp.Core.Diagnostics.RollingFileTraceListener(
                logPath, maxBytes: 1_000_000, maxBackups: 3));
            Trace.WriteLine($"[FTA.BOOT] trace log -> {logPath}");
        }
        catch { /* 日志不可用不影响启动 */ }
    }

    private static void ConfigureServices()
    {
        // 统一装配：平台服务在共享注册之后注册（可覆盖默认实现）
        ServiceConfiguration.BuildProvider(Environment.MachineName, DeviceType.Windows, services =>
        {
            // 存储服务依赖 ISettingsStore（解析"默认存储位置"），在 provider 构建后首次解析时创建并清理残留 .tmp
            services.AddSingleton<IStorageService>(sp =>
            {
                var storage = new DesktopStorageService(sp.GetRequiredService<ISettingsStore>());
                storage.CleanupStaleTempFiles();
                return storage;
            });
            // Windows：开机自启（写 HKCU\Run）；其它桌面平台（mac/Linux）：不支持（Null）
#if WINDOWS
            services.AddSingleton<IAutoStartService, WindowsAutoStartService>();
#endif
            // Windows：系统 Toast 通知（传输进度/完成/失败）；其它桌面平台（mac/Linux）：无保活（Null）
#if WINDOWS
            services.AddSingleton<IPlatformKeepAliveService, WindowsNotificationService>();
#else
            services.AddSingleton<IPlatformKeepAliveService>(NullPlatformKeepAliveService.Instance);
#endif
            services.AddSingleton<IFileOpenService, DesktopFileOpenService>();
            services.AddSingleton<ILogFileProvider, DesktopLogFileProvider>();
        });
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
