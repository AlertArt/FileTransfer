using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using FileTransferApp.Core.Diagnostics;
using System.Text.Json;
using CommunityToolkit.Mvvm.Messaging;
using FileTransferApp.Core.Messaging;
using FileTransferApp.Core.Models;
using FileTransferApp.Core.Protocols;
using FileTransferApp.Core.Services.Interfaces;

namespace FileTransferApp.Core.Services.Impl;

/// <summary>
/// 基于 UDP 多播的局域网设备发现服务。
/// 监听 53317 端口，每 3s 向 239.255.255.250 广播心跳 JSON；
/// 节点收到广播后更新本地设备列表，10s 未收到心跳则标记离线。
/// </summary>
public sealed class UdpDiscoveryService : IDiscoveryService, IDisposable
{
    private readonly IMessenger _messenger;
    private readonly object _lock = new();
    private readonly Dictionary<string, DeviceNode> _devices = new();
    /// <summary>生命周期串行化：Android 启动时 ConnectivityManager 回调与 App 启动会并发调用
    /// Start/Restart；不串行会出现"定时器在发心跳、接收循环已因旧 token 取消而失效"的半初始化状态
    /// （表现为对端能看到本机、本机永远看不到对端）。</summary>
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private UdpClient? _client;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;
    private Timer? _heartbeatTimer;
    private Timer? _sweepTimer;
    private bool _disposed;
    private int _recvErrorStreak;
    private int _heartbeatBusy;
    /// <summary>累计收到的 UDP 包数（诊断：为 0 说明根本没收到对方广播/多播）。</summary>
    private long _recvCount;
    /// <summary>接收循环 SocketException 次数（诊断：持续增长说明本端 socket 有问题）。</summary>
    private int _socketErrCount;
    /// <summary>收到但 JSON 解析失败的包数（诊断：协议不匹配/半包）。</summary>
    private int _parseErrCount;
    private long _lastStatsLogMs;

    public DeviceNode Self { get; }

    public UdpDiscoveryService(
        IMessenger messenger,
        string deviceName,
        DeviceType deviceType,
        IDeviceIdentityStore? identityStore = null)
    {
        _messenger = messenger;
        // v2：DeviceId 使用安装级持久身份（首次生成，之后跨进程复用），
        // 保证配对记录与设备身份稳定。未注入身份存储时（如旧测试）回退随机 GUID。
        var deviceId = identityStore?.GetOrCreateAsync().GetAwaiter().GetResult().DeviceId
            ?? Guid.NewGuid().ToString("D");
        Self = new DeviceNode
        {
            DeviceId = deviceId,
            DeviceName = deviceName,
            DeviceType = deviceType,
            Port = ProtocolConstants.TransferPort,
            ProtocolVersion = ProtocolConstants.ProtocolVersion,
            Capabilities = ProtocolCapabilities.Self,
            IsSelf = true
        };
    }

    public IReadOnlyList<DeviceNode> Devices
    {
        get
        {
            lock (_lock)
            {
                return _devices.Values.Where(d => !d.IsSelf).ToList();
            }
        }
    }

    public event EventHandler<DeviceNode>? DeviceDiscovered;
    public event EventHandler<string>? DeviceLost;

    public async Task StartAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cts is not null) return; // 幂等：已在运行则不重复绑定 53317
            await StartCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>调用方必须已持有 <see cref="_lifecycleGate"/>。</summary>
    private Task StartCoreAsync(CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        UdpClient? client = null;
        try
        {
            client = CreateDiscoveryClient();
            var joined = TryJoinMulticast(client);
            FtaTrace.Info("FTA.DISC", $"discovery socket bound 0.0.0.0:{ProtocolConstants.DiscoveryPort}, multicast={(joined ? "ON" : "OFF")}, broadcast=ON");

            _recvErrorStreak = 0;
            _recvCount = 0;
            _socketErrCount = 0;
            _parseErrCount = 0;
            _lastStatsLogMs = 0;

            _cts = cts;
            _client = client;
            // 显式传入本会话的 socket 与 token：旧实现从字段读取，生命周期交叠时会拿到已被取消的 token。
            _receiveTask = Task.Run(() => ReceiveLoopAsync(client, cts.Token), CancellationToken.None);

            // 1s 调度 tick：按"是否有已知设备"自适应发送间隔（空闲降频省电）
            _heartbeatTimer = new Timer(
                _ => _ = HeartbeatTickAsync(),
                null,
                TimeSpan.Zero,
                TimeSpan.FromMilliseconds(1000));

            _sweepTimer = new Timer(
                _ => SweepOffline(),
                null,
                TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(1));
            return Task.CompletedTask;
        }
        catch
        {
            // 半初始化失败必须回滚：否则会留下占用 53317 端口的孤 socket / 半启动定时器
            _cts = null;
            _client = null;
            try { client?.Dispose(); } catch { /* ignore */ }
            try { cts.Dispose(); } catch { /* ignore */ }
            throw;
        }
    }

    /// <summary>网络切换后重建 socket 并重新加入多播组（供平台连接性回调调用）。</summary>
    public async Task RestartAsync()
    {
        FtaTrace.Info("FTA.DISC", "restarting discovery (network change)");
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
            await StartCoreAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>调用方必须已持有 <see cref="_lifecycleGate"/>。</summary>
    private async Task StopCoreAsync()
    {
        var cts = _cts;
        if (cts is null) return;

        var heartbeatTimer = _heartbeatTimer;
        var sweepTimer = _sweepTimer;
        var client = _client;
        var receiveTask = _receiveTask;
        // 先清空字段再释放资源：即使并发发送回调读取字段，也不会拿到即将释放的实例
        _cts = null;
        _client = null;
        _receiveTask = null;
        _heartbeatTimer = null;
        _sweepTimer = null;

        try { heartbeatTimer?.Dispose(); } catch { /* ignore */ }
        try { sweepTimer?.Dispose(); } catch { /* ignore */ }
        try { cts.Cancel(); } catch { /* ignore */ }
        try { client?.Dispose(); } catch { /* ignore */ }
        if (receiveTask is not null)
        {
            try { await receiveTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch { /* ignore */ }
        }
        try { cts.Dispose(); } catch { /* ignore */ }
    }

    private static UdpClient CreateDiscoveryClient()
    {
        var client = new UdpClient(new IPEndPoint(IPAddress.Any, ProtocolConstants.DiscoveryPort))
        {
            EnableBroadcast = true
        };
        return client;
    }

    private static bool TryJoinMulticast(UdpClient client)
    {
        try
        {
            client.JoinMulticastGroup(IPAddress.Parse(ProtocolConstants.MulticastGroup));
            return true;
        }
        catch (Exception ex)
        {
            FtaTrace.Warn("FTA.DISC", $"join multicast {ProtocolConstants.MulticastGroup} FAILED: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> ConnectDirectAsync(IPAddress address, int port, CancellationToken ct = default)
    {
        try
        {
            await SendHeartbeatToAsync(new IPEndPoint(address, port)).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ReceiveLoopAsync(UdpClient initialClient, CancellationToken token)
    {
        var client = initialClient;
        while (!token.IsCancellationRequested)
        {
            if (client is null)
            {
                // 重建失败（旧端口未释放等）：稍后重试，避免空转，也避免永远停在 "client==null"
                try
                {
                    client = CreateDiscoveryClient();
                    var joined = TryJoinMulticast(client);
                    _client = client;
                    FtaTrace.Info("FTA.DISC", $"receive socket recreated, multicast={(joined ? "ON" : "OFF")}");
                }
                catch (Exception ex)
                {
                    FtaTrace.Warn("FTA.DISC", $"recreate receive socket failed: {ex.Message}");
                    try { await Task.Delay(1000, token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                    continue;
                }
            }

            UdpReceiveResult result;
            try
            {
                result = await client.ReceiveAsync(token).ConfigureAwait(false);
                _recvErrorStreak = 0;
                _recvCount++;
                if (_recvCount == 1)
                    FtaTrace.Info("FTA.DISC", $"first UDP packet received from {result.RemoteEndPoint} ({result.Buffer.Length}B)");
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException)
            {
                // socket 被外部重建/停止：下一轮取新实例（null 则走重建分支；已停止则 while 退出）
                client = _client;
                continue;
            }
            catch (SocketException ex)
            {
                if (++_socketErrCount <= 3)
                    FtaTrace.Warn("FTA.DISC", $"receive SocketException #{_socketErrCount}: {ex.SocketErrorCode} {ex.Message}");
                // 网络切换 / 底层 socket 失效：连续失败达阈值 → 丢弃旧 socket，由循环顶部重建并重新加入多播组
                if (++_recvErrorStreak >= 5)
                {
                    _recvErrorStreak = 0;
                    FtaTrace.Warn("FTA.DISC", "rebinding discovery socket after repeated errors");
                    DropReceiveClient(ref client);
                }
                try { await Task.Delay(200, token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                continue;
            }
            catch (Exception ex)
            {
                FtaTrace.Verbose("FTA.DISC", $"receive unexpected {ex.GetType().Name}: {ex.Message}");
                if (++_recvErrorStreak >= 5)
                {
                    _recvErrorStreak = 0;
                    DropReceiveClient(ref client);
                }
                try { await Task.Delay(200, token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                continue;
            }

            DeviceNode? node;
            try
            {
                node = JsonSerializer.Deserialize<DeviceNode>(result.Buffer);
            }
            catch
            {
                Interlocked.Increment(ref _parseErrCount);
                FtaTrace.Verbose("FTA.DISC", $"drop bad-JSON from {result.RemoteEndPoint}");
                continue;
            }
            if (node is null) { FtaTrace.Verbose("FTA.DISC", "drop null-node"); continue; }
            if (node.DeviceId == Self.DeviceId) continue;
            if (IPAddress.IsLoopback(result.RemoteEndPoint.Address))
            {
                FtaTrace.Verbose("FTA.DISC", $"drop loopback from {result.RemoteEndPoint}");
                continue;
            }

            node.IpAddress = result.RemoteEndPoint.Address;
            node.LastSeenUtc = DateTime.UtcNow;

            bool isNew;
            bool changed;
            lock (_lock)
            {
                isNew = !_devices.TryGetValue(node.DeviceId, out var prev);
                // 记录到达间隔（排查"发现→丢失→发现"抖动：能看出实际心跳间隔是否 > 阈值）
                if (!isNew && prev is not null)
                {
                    var gapMs = (long)(node.LastSeenUtc - prev.LastSeenUtc).TotalMilliseconds;
                    if (gapMs > ProtocolConstants.HeartbeatIntervalMs * 2)
                        FtaTrace.Verbose("FTA.DISC", $"heartbeat gap {gapMs}ms from {node.DeviceName} ({node.DeviceId})");
                }
                // 已知设备的地址/端口/名称变化 → 需要通知 UI 就地刷新（否则列表会一直显示旧 IP）
                changed = !isNew && prev is not null &&
                          (!Equals(prev.IpAddress, node.IpAddress) ||
                           prev.Port != node.Port ||
                           !string.Equals(prev.DeviceName, node.DeviceName, StringComparison.Ordinal));
                _devices[node.DeviceId] = node;
            }

            FtaTrace.Verbose("FTA.DISC", $"recv {node.DeviceName} {node.IpAddress}:{node.Port} id={node.DeviceId} from {result.RemoteEndPoint}");
            if (isNew)
            {
                FtaTrace.Info("FTA.DISC", $"discovered {node.DeviceName} {node.IpAddress}:{node.Port}");
                DeviceDiscovered?.Invoke(this, node);
                _messenger.Send(new DeviceDiscoveredMessage(node));
            }
            else if (changed)
            {
                _messenger.Send(new DeviceUpdatedMessage(node));
            }
        }
    }

    private long _lastHeartbeatTickMs;

    /// <summary>自适应心跳调度：有已知设备 → 3s（保活/快速发现）；无设备 → 5s（省电，且严格小于离线阈值，避免对端判丢抖动）。
    /// 定时器回调可能重叠：用 _heartbeatBusy 防重入。</summary>
    private async Task HeartbeatTickAsync()
    {
        if (Interlocked.Exchange(ref _heartbeatBusy, 1) == 1) return;
        try
        {
            int intervalMs;
            int peers;
            lock (_lock)
            {
                peers = _devices.Count;
                intervalMs = peers > 0 ? ProtocolConstants.HeartbeatIntervalMs : ProtocolConstants.IdleHeartbeatIntervalMs;
            }

            var now = Environment.TickCount64;
            if (_lastHeartbeatTickMs == 0 || now - _lastHeartbeatTickMs >= intervalMs)
            {
                _lastHeartbeatTickMs = now;
                await BroadcastHeartbeatAsync().ConfigureAwait(false);
            }
            MaybeLogStats(now, peers);
        }
        catch (Exception ex)
        {
            FtaTrace.Verbose("FTA.DISC", $"heartbeat tick error {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _heartbeatBusy, 0);
        }
    }

    /// <summary>每 60s 输出一次发现统计（recv=0 可直接判断"本机只发不收"）。</summary>
    private void MaybeLogStats(long now, int peers)
    {
        if (_lastStatsLogMs != 0 && now - _lastStatsLogMs < 60_000) return;
        _lastStatsLogMs = now;
        FtaTrace.Info("FTA.DISC", $"stats recv={_recvCount} peers={peers} parseErr={_parseErrCount} socketErr={_socketErrCount}");
    }

    private async Task BroadcastHeartbeatAsync()
    {
        var client = _client;
        if (client is null) return;

        var payload = JsonSerializer.Serialize(Self);
        var bytes = Encoding.UTF8.GetBytes(payload);

        // 1) 多播（支持的路由器/交换机环境下高效）
        try { await client.SendAsync(bytes, bytes.Length, new IPEndPoint(IPAddress.Parse(ProtocolConstants.MulticastGroup), ProtocolConstants.DiscoveryPort)).ConfigureAwait(false); }
        catch { /* 多播失败忽略 */ }

        // 2) 广播：受限广播 + 各网卡子网定向广播。
        //    多网卡主机（WiFi + 以太网 + 虚拟/VPN 网卡，Windows 常见）下，仅发 255.255.255.255
        //    可能按默认路由走错接口，导致对端收不到——典型症状"对端能看到我、我看不到对端"。
        //    这里对每块活动网卡广播其子网地址（如 192.168.1.255）兜底。
        foreach (var target in GetBroadcastTargets())
        {
            try { await client.SendAsync(bytes, bytes.Length, new IPEndPoint(target, ProtocolConstants.DiscoveryPort)).ConfigureAwait(false); }
            catch { /* 单个目标失败忽略 */ }
        }

        // 3) 【核心保活策略】对每个已知对端逐个单播心跳（发往对方发现端口 53317）。
        //    Wi-Fi 省电/组播受限下广播常被过滤，而单播最可靠：即使一方收不到广播，
        //    也能靠对方的单播维持"在线"，避免"发现→丢失→发现"抖动。
        List<DeviceNode> peers;
        lock (_lock) peers = _devices.Values.ToList();
        foreach (var dev in peers)
        {
            if (dev.IpAddress is null) continue;
            try
            {
                await client.SendAsync(bytes, bytes.Length,
                    new IPEndPoint(dev.IpAddress, ProtocolConstants.DiscoveryPort)).ConfigureAwait(false);
            }
            catch { /* 单个对端失败忽略 */ }
        }
    }

    private IPAddress[] _broadcastTargets = Array.Empty<IPAddress>();
    private long _broadcastTargetsTick;

    /// <summary>受限广播(255.255.255.255) + 各活动网卡的子网定向广播地址；结果缓存 30s。</summary>
    private IPAddress[] GetBroadcastTargets()
    {
        var now = Environment.TickCount64;
        if (_broadcastTargets.Length > 0 && now - _broadcastTargetsTick < 30_000)
            return _broadcastTargets;

        var list = new List<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (ua.IPv4Mask is null || ua.IPv4Mask.GetAddressBytes().Length != 4) continue;

                    var ip = ua.Address.GetAddressBytes();
                    var mask = ua.IPv4Mask.GetAddressBytes();
                    var b = new byte[4];
                    for (var i = 0; i < 4; i++) b[i] = (byte)(ip[i] | (mask[i] ^ 255));
                    var addr = new IPAddress(b);
                    if (!list.Contains(addr)) list.Add(addr);
                }
            }
        }
        catch { /* 枚举失败退化为仅受限广播 */ }

        _broadcastTargets = list.ToArray();
        _broadcastTargetsTick = now;
        FtaTrace.Verbose("FTA.DISC", "broadcast targets: " + string.Join(", ", list.Select(a => a.ToString())));
        return _broadcastTargets;
    }

    private async Task SendHeartbeatToAsync(IPEndPoint target)
    {
        var client = _client;
        if (client is null) return;
        var json = JsonSerializer.Serialize(Self);
        var bytes = Encoding.UTF8.GetBytes(json);
        await client.SendAsync(bytes, bytes.Length, target).ConfigureAwait(false);
    }

    /// <summary>
    /// 丢弃当前接收 socket（网络切换/底层失效后重建用）：若字段仍指向它则先置空，
    /// 由接收循环顶部负责重新 bind + 加入多播组（失败会定时重试，不会永久卡死）。
    /// </summary>
    private void DropReceiveClient(ref UdpClient? client)
    {
        var old = client;
        if (old is not null && ReferenceEquals(_client, old))
            _client = null;
        try { old?.Dispose(); } catch { /* ignore */ }
        client = null;
    }

    private void SweepOffline()
    {
        List<DeviceNode>? lost = null;
        var threshold = DateTime.UtcNow - TimeSpan.FromMilliseconds(ProtocolConstants.OfflineTimeoutMs);
        lock (_lock)
        {
            foreach (var kv in _devices)
            {
                if (kv.Value.LastSeenUtc < threshold)
                    (lost ??= new()).Add(kv.Value);
            }
            if (lost is not null)
                foreach (var d in lost) _devices.Remove(d.DeviceId);
        }
        if (lost is not null)
        {
            foreach (var d in lost)
            {
                FtaTrace.Info("FTA.DISC", $"lost {d.DeviceName} {d.IpAddress}");
                DeviceLost?.Invoke(this, d.DeviceId);
                _messenger.Send(new DeviceLostMessage(d.DeviceId));
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ = StopAsync();
    }
}
