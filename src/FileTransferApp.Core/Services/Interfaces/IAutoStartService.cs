namespace FileTransferApp.Core.Services.Interfaces;

/// <summary>
/// 开机自启服务。负责把应用注册到「随系统登录自动启动」并查询/切换其状态。
/// 仅在桌面平台有意义：Windows 写 HKCU\Run 注册表；其它平台返回不支持。
/// 接口放 Core 以便 DI 统一注册与单元测试 mock。
/// </summary>
public interface IAutoStartService
{
    /// <summary>当前平台是否支持开机自启（仅 Windows）。</summary>
    bool IsSupported { get; }

    /// <summary>是否已启用开机自启。</summary>
    bool IsEnabled { get; }

    /// <summary>设置开机自启开关。失败时静默（不影响运行）。</summary>
    void SetEnabled(bool enable);
}
