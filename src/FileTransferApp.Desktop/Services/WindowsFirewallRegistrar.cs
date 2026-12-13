using System.Diagnostics;
using System.Runtime.Versioning;
using FileTransferApp.Core.Protocols;

namespace FileTransferApp.Desktop.Services;

/// <summary>
/// Windows 防火墙入站规则注册器（设计文档第 6.1 节）。
/// 应用首次运行时为传输(TCP)与发现(UDP)端口注册允许入站规则，确保对端可发起文件传输握手与设备发现。
/// 非管理员模式下静默失败并写入 Trace 日志，不影响应用启动。
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsFirewallRegistrar
{
    /// <summary>旧版（v1.1.x 及更早）只注册了单条 TCP 规则，名称为此常量。</summary>
    private const string LegacyRuleName = "FileTransferApp";

    // 规则按「协议」拆分命名，分别注册 TCP(传输) 与 UDP(发现) 两条入站规则。
    // 旧实现只有单条 TCP 规则，UDP 发现端口未放行，严格防火墙策略下会出现
    // 「对方能看到我、我收不到对方广播」的单向可见。
    private const string TcpRuleName = "FileTransferApp-TCP";
    private const string UdpRuleName = "FileTransferApp-UDP";

    /// <summary>确保传输(TCP)与发现(UDP)两条入站规则存在，并清理旧版单一规则。返回是否全部就绪。</summary>
    public static bool EnsureInboundRule()
    {
        if (!OperatingSystem.IsWindows()) return false;

        try
        {
            RemoveLegacyRuleIfPresent();

            var tcpOk = RuleExists(TcpRuleName) || TryAddRule(TcpRuleName, "TCP", ProtocolConstants.TransferPort);
            var udpOk = RuleExists(UdpRuleName) || TryAddRule(UdpRuleName, "UDP", ProtocolConstants.DiscoveryPort);
            return tcpOk && udpOk;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"注册防火墙规则失败: {ex.Message}");
            return false;
        }
    }

    /// <summary>删除旧版单条 TCP 规则（若存在），避免与拆分后的规则重复/冲突。</summary>
    private static void RemoveLegacyRuleIfPresent()
    {
        if (!RuleExists(LegacyRuleName)) return;
        var (exitCode, output) = RunNetsh($"advfirewall firewall delete rule name=\"{LegacyRuleName}\"");
        if (exitCode != 0)
            Trace.WriteLine($"删除旧防火墙规则失败 (exit={exitCode}): {output}");
    }

    private static bool RuleExists(string ruleName)
    {
        // netsh show rule 命令在规则不存在时返回非零退出码
        var (exitCode, _) = RunNetsh($"advfirewall firewall show rule name=\"{ruleName}\"");
        return exitCode == 0;
    }

    private static bool TryAddRule(string ruleName, string protocol, int port)
    {
        // dir=in 表示入站；action=allow 允许；protocol=TCP/UDP；localport=端口
        var (exitCode, output) = RunNetsh(
            $"advfirewall firewall add rule name=\"{ruleName}\" dir=in action=allow protocol={protocol} localport={port}");

        if (exitCode != 0)
        {
            // 常见失败原因：非管理员权限（"请求的操作需要提升"）
            Trace.WriteLine($"netsh add rule 失败 (exit={exitCode}): {output}");
            return false;
        }
        return true;
    }

    /// <summary>同步执行 netsh 命令并捕获输出</summary>
    private static (int ExitCode, string Output) RunNetsh(string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "netsh",
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        };

        using var p = Process.Start(psi);
        if (p is null) return (-1, "Process.Start returned null");

        // 同步等待退出，5 秒超时避免阻塞启动
        if (!p.WaitForExit(5000))
        {
            try { p.Kill(); } catch { /* ignore */ }
            return (-1, "netsh timeout");
        }

        var output = p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        return (p.ExitCode, string.IsNullOrEmpty(output) ? err : output);
    }
}
