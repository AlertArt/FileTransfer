using System.Diagnostics;
using System.Runtime.Versioning;
using FileTransferApp.Core.Services.Interfaces;

namespace FileTransferApp.Desktop.Services;

/// <summary>
/// 开机自启相关常量（跨 TFM 安全，无平台 API 依赖）。
/// </summary>
public static class AutoStartConstants
{
    /// <summary>自启命令行参数，程序据此静默进托盘（见 MainWindow / App 启动逻辑）。</summary>
    public const string AutoStartArg = "--autostart";
}

/// <summary>
/// Windows 开机自启实现：写 HKCU\Software\Microsoft\Windows\CurrentVersion\Run 注册表，
/// 无需管理员权限。注册的命令行带 --autostart 参数，程序据此在启动时静默进托盘（配合自启静默开关）。
/// 失败静默并写 Trace 日志，不影响启动（与 WindowsFirewallRegistrar 同风格）。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsAutoStartService : IAutoStartService
{
    /// <summary>Run 注册表键下用于标识本应用的值名。</summary>
    private const string RunValueName = "FileTransferApp";

    public bool IsSupported => OperatingSystem.IsWindows();

    public bool IsEnabled
    {
        get
        {
            if (!IsSupported) return false;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser
                    .OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: false);
                return key?.GetValue(RunValueName) is string value && value.Length > 0;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"读取开机自启状态失败: {ex.Message}");
                return false;
            }
        }
    }

    public void SetEnabled(bool enable)
    {
        if (!IsSupported) return;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser
                .OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true)
                ?? Microsoft.Win32.Registry.CurrentUser
                    .CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");

            if (key is null) return;

            if (enable)
            {
                key.SetValue(RunValueName, BuildStartupCommand());
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"设置开机自启失败 (enable={enable}): {ex.Message}");
        }
    }

    /// <summary>生成开机自启命令行：可执行文件全路径 + --autostart 参数（路径含空格时加引号）。</summary>
    private static string BuildStartupCommand()
    {
        var exe = Environment.ProcessPath ?? string.Empty;
        return $"\"{exe}\" {AutoStartConstants.AutoStartArg}";
    }
}
