using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using FileTransferApp.Core.Services.Interfaces;
using FileTransferApp.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FileTransferApp.Views;

/// <summary>
/// 设置页：主题 / 多语言 / 发送限速 / 导出日志 / 关于，通过 OverlayPane 全屏展示。
/// 日志、关于 的具体导航由外部订阅 LogsRequested / AboutRequested 处理，
/// 由 MainView 在 ShowOverlay 时挂接。
/// </summary>
public partial class SettingsView : UserControl
{
    /// <summary>发送限速持久化 key（ISettingsStore，JSON 字符串存字节数）。</summary>
    private const string RateLimitKey = "send-rate-limit";

    /// <summary>用户点击"导出日志 / 查看日志"。</summary>
    public event EventHandler? LogsRequested;

    /// <summary>用户点击"关于"。</summary>
    public event EventHandler? AboutRequested;

    /// <summary>用户点击"传输历史"。</summary>
    public event EventHandler? HistoryRequested;

    /// <summary>用户点击"配对管理"。</summary>
    public event EventHandler? PairingRequested;

    public SettingsView()
    {
        InitializeComponent();
        InitializeLanguageCombo();
        InitializeThemeCombo();
        InitializeRateLimitBox();
        // 监听语言切换：实时刷新主题下拉项文案（跟随系统/浅色/深色随语言变化）
        LocalizationService.Instance.PropertyChanged += OnLocalizationChanged;
    }

    // ===================== 语言 =====================

    private void InitializeLanguageCombo()
    {
        if (LanguageCombo is null) return;
        LanguageCombo.ItemsSource = LocalizationService.SupportedLanguages
            .Select(l => l.DisplayName)
            .ToList();
        var current = LocalizationService.Instance.CurrentLanguage;
        var idx = Array.FindIndex(LocalizationService.SupportedLanguages, l => l.Code == current);
        LanguageCombo.SelectedIndex = idx >= 0 ? idx : 0;
    }

    private void OnLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (LanguageCombo is null || LanguageCombo.SelectedIndex < 0) return;
        var lang = LocalizationService.SupportedLanguages[LanguageCombo.SelectedIndex];
        LocalizationService.Instance.SetLanguage(lang.Code);
    }

    // ===================== 主题 =====================

    private void InitializeThemeCombo()
    {
        if (ThemeCombo is null) return;
        RefreshThemeComboItems();
        RefreshThemeSelection();
    }

    private void OnThemeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ThemeCombo is null || ThemeCombo.SelectedIndex < 0) return;
        var option = ThemeService.SupportedThemes[ThemeCombo.SelectedIndex];
        ThemeService.Instance.Apply(option.Value);
    }

    private void OnLocalizationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LocalizationService.CurrentLanguage)) return;
        RefreshThemeComboItems();
        RefreshThemeSelection();
    }

    private void RefreshThemeComboItems()
    {
        if (ThemeCombo is null) return;
        ThemeCombo.ItemsSource = ThemeService.SupportedThemes
            .Select(t => LocalizationService.Instance[t.Key])
            .ToList();
    }

    private void RefreshThemeSelection()
    {
        if (ThemeCombo is null) return;
        var current = ThemeService.Instance.Current;
        var idx = Array.FindIndex(ThemeService.SupportedThemes, t => t.Value == current);
        ThemeCombo.SelectedIndex = idx >= 0 ? idx : 0;
    }

    // ===================== 发送限速 =====================

    private void InitializeRateLimitBox()
    {
        if (RateLimitBox is null) return;
        var current = GetCurrentRateLimit();
        RateLimitBox.Text = current == 0 ? string.Empty : current.ToString();
    }

    private void OnRateLimitKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyRateLimit();
            e.Handled = true;
        }
    }

    private void OnRateLimitChanged(object? sender, RoutedEventArgs e)
        => ApplyRateLimit();

    /// <summary>解析输入框并应用发送限速（字节/秒）。0 或空 = 不限速。</summary>
    private void ApplyRateLimit()
    {
        if (RateLimitBox is null) return;
        var text = RateLimitBox.Text?.Trim() ?? string.Empty;

        if (text.Length == 0 || long.TryParse(text, out var bytes) && bytes < 0)
        {
            SetRateLimit(0);
            RateLimitBox.Text = string.Empty;
            return;
        }

        if (long.TryParse(text, out var value))
        {
            SetRateLimit(Math.Max(0, value));
        }
        // 非数字输入：忽略，恢复为当前生效值
        else
        {
            var current = GetCurrentRateLimit();
            RateLimitBox.Text = current == 0 ? string.Empty : current.ToString();
        }
    }

    private long GetCurrentRateLimit()
    {
        try { return ServiceLocator.GetService<ITransferEngine>()?.MaxSendBytesPerSecond ?? 0; }
        catch { return 0; }
    }

    private void SetRateLimit(long bytesPerSecond)
    {
        try
        {
            var engine = ServiceLocator.GetService<ITransferEngine>();
            if (engine is not null) engine.MaxSendBytesPerSecond = bytesPerSecond;

            ServiceLocator.GetService<ISettingsStore>()?.WriteRaw(RateLimitKey, bytesPerSecond.ToString());
        }
        catch { /* 设置失败不影响运行 */ }
    }

    // ===================== 导航 =====================

    private void OnLogsClick(object? sender, RoutedEventArgs e)
        => LogsRequested?.Invoke(this, EventArgs.Empty);

    private void OnAboutClick(object? sender, RoutedEventArgs e)
        => AboutRequested?.Invoke(this, EventArgs.Empty);

    private void OnHistoryClick(object? sender, RoutedEventArgs e)
        => HistoryRequested?.Invoke(this, EventArgs.Empty);

    private void OnPairingClick(object? sender, RoutedEventArgs e)
        => PairingRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>引导用户豁免电池优化（Android 生效；其它平台 no-op）。</summary>
    private void OnBatteryClick(object? sender, RoutedEventArgs e)
    {
        try { ServiceLocator.Services.GetService<IBatteryOptimizationService>()?.RequestExemption(); }
        catch { /* 引导失败忽略 */ }
    }
}
