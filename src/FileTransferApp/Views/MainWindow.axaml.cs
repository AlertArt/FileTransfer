using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using FileTransferApp.Core.Services.Interfaces;
using FileTransferApp.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FileTransferApp.Views;

/// <summary>
/// 桌面主窗口：托盘常驻 + 关闭/最小化收托盘行为。
/// - 最小化（"−" 或任务栏最小化）→ 隐藏窗口并收进系统托盘（任务栏图标隐藏）。
/// - 关闭（"×"）→ 按持久化的关闭行为策略执行（首次弹菜单询问；见 <see cref="CloseBehaviorStore"/>）。
/// - 双击托盘图标还原窗口；右键菜单提供「打开 / 退出」。
/// - 仅在桌面（IClassicDesktopStyleApplicationLifetime）下启用托盘；移动端不创建。
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>托盘图标（仅桌面）。</summary>
    private TrayIcon? _trayIcon;

    /// <summary>是否正在执行真正的退出（防止 Closing 事件里重复询问）。</summary>
    private bool _isReallyExiting;

    /// <summary>窗口是否曾显示过（用于区分首次关闭菜单与后续行为）。</summary>
    private bool _shutdownModeConfigured;

    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        // 桌面生命周期：配置进程关闭模式 + 创建托盘图标
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            ConfigureShutdownMode(desktop);
            InitializeTrayIcon();

            // 开机自启拉起 + 自启静默开关开启 → 不显示主窗口，直接收托盘
            if (App.IsAutoStartLaunch && StartupSettings.ReadAutoStartSilent(GetSettingsStore()))
            {
                HideToTray();
            }
        }
    }

    // ===================== 进程关闭模式 =====================

    /// <summary>
    /// 关键：默认 ShutdownMode=OnLastWindowClose 会在窗口关闭/隐藏时结束进程。
    /// 本应用要求「收托盘后台常驻」，必须改为 OnExplicitShutdown，由托盘「退出」或
    /// 关闭行为「直接退出」显式调用 desktop.Shutdown() 才真正结束进程。
    /// </summary>
    private void ConfigureShutdownMode(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_shutdownModeConfigured) return;
        _shutdownModeConfigured = true;
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    // ===================== 托盘 =====================

    private void InitializeTrayIcon()
    {
        // 关键：OnOpened 在每次从托盘 Show() 还原窗口时都会再次触发；
        // 已创建过托盘图标就直接复用，否则每双击/还原一次就会在托盘区多出一个图标。
        if (_trayIcon is not null) return;

        try
        {
            var menu = new NativeMenu();
            var openItem = new NativeMenuItem(LocalizationService.Instance.GetString("TrayOpen"));
            openItem.Click += (_, _) => RestoreFromTray();
            var exitItem = new NativeMenuItem(LocalizationService.Instance.GetString("TrayExit"));
            exitItem.Click += (_, _) => ReallyExit();
            menu.Items.Add(openItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exitItem);

            var icon = new TrayIcon
            {
                Icon = LoadTrayIcon(),
                ToolTipText = LocalizationService.Instance.GetString("AppTitle"),
                Menu = menu,
            };
            _trayIcon = icon;
            icon.Clicked += OnTrayIconClicked;
        }
        catch (Exception ex)
        {
            // 托盘创建失败（如资源缺失）不应导致窗口无法关闭
            System.Diagnostics.Trace.WriteLine($"FTA.TRAY: 创建托盘图标失败: {ex.Message}");
            _trayIcon?.Dispose();
            _trayIcon = null;
        }
    }

    private WindowIcon? LoadTrayIcon()
    {
        try
        {
            // 优先用 16×16 的托盘专用图标（清晰、无缩放模糊）
            var uri = new Uri("avares://FileTransferApp.Desktop/Assets/appicon_16.png");
            if (AssetLoader.Exists(uri))
                return new WindowIcon(new Bitmap(AssetLoader.Open(uri)));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"FTA.TRAY: 加载 appicon_16.png 失败: {ex.Message}");
        }

        try
        {
            var icoUri = new Uri("avares://FileTransferApp.Desktop/Assets/appicon.ico");
            if (AssetLoader.Exists(icoUri))
                return new WindowIcon(new Bitmap(AssetLoader.Open(icoUri)));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"FTA.TRAY: 加载 appicon.ico 失败: {ex.Message}");
        }

        System.Diagnostics.Trace.WriteLine("FTA.TRAY: 托盘图标资源未找到（appicon_16.png/appicon.ico），使用空图标。");
        return null;
    }

    private void OnTrayIconClicked(object? sender, EventArgs e)
    {
        // Windows 上 TrayIcon.Clicked 对应单击；为满足「双击打开窗口」直觉，
        // 这里单击/双击均还原窗口，避免用户在托盘上多点一次无反应。
        RestoreFromTray();
    }

    /// <summary>从托盘还原主窗口（显示 + 置顶 + 恢复常规状态）。</summary>
    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>隐藏窗口并收进托盘（不结束进程）。任务栏图标随窗口隐藏而消失。</summary>
    private void HideToTray()
    {
        Hide();
    }

    // ===================== 最小化 / 关闭拦截 =====================

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // 最小化（"−" 或任务栏最小化）→ 收托盘
        if (change.Property == WindowStateProperty && (WindowState)change.NewValue! == WindowState.Minimized)
        {
            HideToTray();
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // 真正退出（托盘「退出」或关闭行为「直接退出」）时不拦截
        if (_isReallyExiting)
        {
            CleanupTray();
            base.OnClosing(e);
            return;
        }

        // 桌面端才启用托盘拦截；移动端/其它生命周期走默认关闭
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime)
        {
            CleanupTray();
            base.OnClosing(e);
            return;
        }

        // 按关闭行为策略决定：直接退出 / 隐藏到托盘 / 首次询问
        var behavior = CloseBehaviorStore.ReadPersistedBehavior(GetSettingsStore());

        switch (behavior)
        {
            case CloseBehavior.Quit:
                _isReallyExiting = true;
                CleanupTray();
                base.OnClosing(e); // 允许关闭 → 由桌面生命周期 Shutdown 结束进程
                break;

            case CloseBehavior.Tray:
                e.Cancel = true;
                HideToTray();
                break;

            case CloseBehavior.Ask:
            default:
                // 首次询问：取消本次关闭，弹出选择菜单
                e.Cancel = true;
                ShowCloseBehaviorMenu();
                break;
        }
    }

    /// <summary>弹出首次关闭行为选择菜单（隐藏到托盘 / 直接退出 + 记住选择）。</summary>
    private void ShowCloseBehaviorMenu()
    {
        if (ClosePromptOverlay is null) return;
        // 每次弹出重置「记住选择」勾选，避免沿用上次未生效的选择
        if (ClosePromptRemember is not null)
            ClosePromptRemember.IsChecked = false;
        ClosePromptOverlay.IsVisible = true;
    }

    private void CloseCloseBehaviorMenu()
    {
        if (ClosePromptOverlay is not null)
            ClosePromptOverlay.IsVisible = false;
    }

    /// <summary>菜单选择「隐藏到托盘」。</summary>
    private void OnClosePromptTray(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (ClosePromptRemember?.IsChecked == true)
            CloseBehaviorStore.WriteBehavior(GetSettingsStore(), CloseBehavior.Tray);
        CloseCloseBehaviorMenu();
        HideToTray();
    }

    /// <summary>菜单选择「直接退出」。</summary>
    private void OnClosePromptQuit(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (ClosePromptRemember?.IsChecked == true)
            CloseBehaviorStore.WriteBehavior(GetSettingsStore(), CloseBehavior.Quit);
        CloseCloseBehaviorMenu();
        ReallyExit();
    }

    /// <summary>点击遮罩空白处取消（什么都不做，窗口保持打开）。</summary>
    private void OnClosePromptBackdropPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
        => CloseCloseBehaviorMenu();

    private void ReallyExit()
    {
        _isReallyExiting = true;
        CleanupTray();
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
        else
            Close();
    }

    private void CleanupTray()
    {
        if (_trayIcon is null) return;
        _trayIcon.Clicked -= OnTrayIconClicked;
        _trayIcon.Dispose();
        _trayIcon = null;
    }

    private ISettingsStore? GetSettingsStore()
    {
        try { return ServiceLocator.Services?.GetService<ISettingsStore>(); }
        catch { return null; }
    }
}

/// <summary>关闭按钮行为策略。</summary>
public enum CloseBehavior
{
    /// <summary>每次关闭都询问（默认，尚未选择时）。</summary>
    Ask,

    /// <summary>隐藏到系统托盘，继续后台运行。</summary>
    Tray,

    /// <summary>直接退出程序。</summary>
    Quit,
}

/// <summary>
/// 关闭行为的持久化与解析（纯逻辑，可单测）。
/// key=close-behavior，值为 "ask" / "tray" / "quit"；缺失视为 Ask。
/// </summary>
public static class CloseBehaviorStore
{
    public const string Key = "close-behavior";

    public static CloseBehavior ReadPersistedBehavior(ISettingsStore? store)
    {
        var raw = store?.ReadRaw(Key)?.Trim();
        return raw switch
        {
            "tray" => CloseBehavior.Tray,
            "quit" => CloseBehavior.Quit,
            _ => CloseBehavior.Ask,
        };
    }

    public static void WriteBehavior(ISettingsStore? store, CloseBehavior behavior)
    {
        var value = behavior switch
        {
            CloseBehavior.Tray => "tray",
            CloseBehavior.Quit => "quit",
            _ => "ask",
        };
        store?.WriteRaw(Key, value);
    }
}

/// <summary>
/// 启动相关设置的持久化与解析（纯逻辑，可单测）。
/// key=auto-start-silent，值为 "true"/"false"；缺失视为 false。
/// </summary>
public static class StartupSettings
{
    public const string AutoStartSilentKey = "auto-start-silent";

    public static bool ReadAutoStartSilent(ISettingsStore? store)
    {
        var raw = store?.ReadRaw(AutoStartSilentKey)?.Trim();
        return bool.TryParse(raw, out var v) && v;
    }

    public static void WriteAutoStartSilent(ISettingsStore? store, bool enabled)
        => store?.WriteRaw(AutoStartSilentKey, enabled ? "true" : "false");
}
