using FileTransferApp.Core.Services.Interfaces;

namespace FileTransferApp.Core.Services.Impl;

/// <summary>
/// 默认空实现：非 Windows 平台不支持开机自启。也作为单元测试与设计时预览占位。
/// </summary>
public sealed class NullAutoStartService : IAutoStartService
{
    public static readonly NullAutoStartService Instance = new();

    public bool IsSupported => false;
    public bool IsEnabled => false;
    public void SetEnabled(bool enable) { /* no-op */ }
}
