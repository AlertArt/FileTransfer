# 基于 Avalonia 的跨平台文件传输软件架构与设计规范

> **支持平台**：Windows / Android / iOS（Core 已具备 macOS/Linux 适配位） | **核心特性**：局域网直传 · 整目录发送 · 断点续传 · 配对加密 · 零拷贝 Pipelines
> **技术栈**：Avalonia UI 11.x | .NET 10 | CommunityToolkit.Mvvm | System.IO.Pipelines | ECDH P-256 + AES-GCM-256
> **文档性质**：**as-built（实现回填）**——本稿按仓库实际代码校正，不再描述"计划中的样子"
> **版本**：v1.2.0（2026-12-13） | **基线提交**：`v1.2.0` tag · 405 个用例全绿

> ⚠️ 与 v1.0.0 计划稿的差异集中列在 **§9**。若本文与代码冲突，以代码为准，请顺手修文档。

---

## 一、产品定位与功能矩阵

局域网内点对点直传，无云端中转、无账号体系。设备在同一网段即可互相发现并传输；跨网段可用手动 IP 或扫码直连。

| 模块 | 功能项 | 实现要点 |
| :--- | :--- | :--- |
| **设备发现** | UDP 组播 + 定向广播 | `53317` 端口加入 `239.255.255.250`，同时向各网卡广播地址与 `255.255.255.255` 发送心跳 |
| | 心跳与离线判定 | 已知对端存在时 **3s/次**，空列表时降到 **5s/次**（省电，且必须小于离线阈值）；**10s** 未收到则标记离线 |
| | 手动直连 / 扫码 | 输入 `ip` 或 `ip:port` 单播探活；`fta://connect?ip=…&port=…&id=…&name=…&v=2` 连接码可生成二维码，Android 已注册深链 |
| **文件传输** | 单 / 多文件 | 多选后逐任务排队，发送并发上限 2 |
| | **整目录发送**（v1.2.0） | `FolderScanner` 递归枚举，携带 `relativePath`，接收端重建目录树；上限 5000 文件，超限提示拆批 |
| | 分块传输 | 固定 **2 MB** 切片，HTTP/1.1 每片一请求，`Content-Length` 显式携带 |
| **传输控制** | 断点续传 | 接收端回传已收切片 `ReceivedChunks`，发送端按 `ChunkBitmap.ComputeMissing` 只补缺失片 |
| | 暂停 / 恢复 | 双向同步：本地切状态后 `/control` 通知对端；对端 409 反压时本端转为 `Paused` 而非判失败 |
| | 重试 | `Disconnected`/`Failed` 可回到 `Transferring`，复用续传链路重新握手 |
| | 取消 / 删除 | 取消即删 `.tmp` 并通知对端；删除在非终态时先取消再移除 |
| **安全** | 设备配对 + 端到端加密（v2） | 长期 ECDH P-256 → HKDF-SHA256 → AES-256-GCM，请求体整体 AEAD |
| | 明文兼容（v1） | 对端为旧版或未配对时降级明文，**协议层不强制加密**（见 §5 风险说明） |
| **UI** | 进度 / 速率 / ETA | 1s 滑动窗口算速率；进度推送 **~10Hz + 5% 步进**双阈值 |
| | 缩略图 | 发送端 128px JPEG 打包进握手包；接收端无图时落地后再生成 |
| | 历史 / 日志 / 配对管理 / 关于 | 独立视图；终态任务快照持久化，重启可见 |
| | 三语 + 明暗主题 | `zh-CN` / `en-US` / `pl-PL`，文案 JSON 资源，编译期一致性由测试守住 |
| | 系统通知 | Windows Toast / Android 通知栏（含操作按钮）/ iOS 本地通知 |
| **平台能力** | 防火墙 / 前台保活 / 电池优化 | Windows 首次运行注册入站规则；Android 前台服务 + 电池优化白名单；iOS 通知与后台限制说明 |

---

## 二、分层架构与真实工程结构

依赖单向：`View` → `ViewModel` → `Core`（接口）← 平台实现。

```
┌──────────────────────────────────────────────────────────┐
│ FileTransferApp(.Desktop/.Android/.iOS)      UI + 入口     │
│  Views / ViewModels / Converters / Services(平台适配)      │
└───────────────────────────┬──────────────────────────────┘
                            │ 仅依赖接口
┌───────────────────────────▼──────────────────────────────┐
│ FileTransferApp.Core                                      │
│  Models · Protocols · Security · Services/Interfaces      │
│  Services/Impl（传输引擎 / HTTP 服务 / 发现 / 配对 / 存储）│
│  Messaging（WeakReferenceMessenger）· Diagnostics         │
└──────────────────────────────────────────────────────────┘
```

```
src/
├── FileTransferApp.Core/                 # 纯 C#，无 UI 依赖
│   ├── Models/                           # DeviceNode, FileMetadata(PrepareRequest/Response),
│   │                                     #   TransferTaskInfo, PairingModels, TransferHistoryEntry, Enums
│   ├── Protocols/                        # ProtocolConstants, ProtocolCapabilities, ConnectionCode
│   ├── Security/                         # DeviceCrypto, DeviceIdentity, EncryptedFrame,
│   │                                     #   PairRecord, SafeRelativePath
│   ├── Services/
│   │   ├── FolderScanner.cs              # 目录递归枚举（v1.2.0）
│   │   ├── Interfaces/                   # ITransferEngine, ITransferServer, IDiscoveryService,
│   │   │                                 #   IStorageService, IPairingService, IThumbnailService,
│   │   │                                 #   ISettingsStore, ITransferHistoryStore, IPlatformKeepAliveService…
│   │   └── Impl/                         # PipelinesTransferEngine{,.Send,.Receive,.Control},
│   │                                     #   TransferHttpServer, UdpDiscoveryService, PairingService,
│   │                                     #   PairingStore, DeviceIdentityStore, ChunkBitmap,
│   │                                     #   TransferStateMachine, BandwidthThrottle,
│   │                                     #   SpeedCalculator, PipeStreamCopier, JsonTransferHistoryStore
│   ├── Messaging/Messages.cs             # 弱引用消息契约
│   └── Diagnostics/                      # FtaTrace + RollingFileTraceListener
├── FileTransferApp/                      # Avalonia 共享 UI（Desktop/Android/iOS 共用）
│   ├── Views/                            # MainView, SettingsView, HistoryView, LogsView,
│   │                                     #   AboutView, ConnectView, PairingView, MainWindow
│   ├── ViewModels/                       # MainViewModel, DeviceListViewModel, DeviceNodeViewModel,
│   │                                     #   TransferItemViewModel, ConnectViewModel,
│   │                                     #   PairingViewModel, HistoryViewModel, LogsViewModel
│   ├── Services/                         # ServiceConfiguration(DI), AvaloniaFilePickerService,
│   │                                     #   DialogTransferApprovalService, AvaloniaThumbnailService,
│   │                                     #   LocalizationService, ThemeService, QrCodeRenderer,
│   │                                     #   TransferNotificationBridge, ServiceLocator
│   └── Converters/                       # 速率/状态色/设备类型/扩展名图标
├── FileTransferApp.Desktop/              # WinForms host + WindowsFirewallRegistrar + Toast
├── FileTransferApp.Android/              # MainActivity + 前台服务 + SAF 存储 + 通知 Action + 深链
└── FileTransferApp.iOS/                  # AppDelegate + 本地通知 + 存储
tests/
├── FileTransferApp.Core.Tests/           # 协议/加密/状态机/续传/扫描/路径安全
└── FileTransferApp.Tests/                # ViewModel 与通知桥
```

DI 装配只有一个入口：`ServiceConfiguration.BuildProvider(deviceName, deviceType, configurePlatform)` —— 先注册跨平台服务，再由各平台头覆盖（如 Android 覆盖 `IFilePickerService`、`IStorageService`、`IPlatformKeepAliveService`），最后构建 provider 并预激活通知桥。

---

## 三、通信协议规范

### 3.1 UDP 设备发现（53317）

心跳 JSON（camelCase）：

```json
{
  "deviceId": "a1b2c3…",
  "deviceName": "Developer-PC",
  "deviceType": "Windows",
  "port": 53318,
  "protocolVersion": 2,
  "capabilities": "pairing;chunk-gcm;resume"
}
```

- 发送目标：组播组 + 各网卡广播地址（`GetBroadcastTargets()`，含 `/24` 推导地址与 `255.255.255.255`），双保险应对组播被交换机过滤。
- 收到心跳后按 `deviceId` 更新字典并刷新 `LastSeenUtc`；地址/名称变化时发 `DeviceUpdatedMessage`（UI 就地刷新，避免陈旧 IP）。
- 扫描定时器按 `OfflineTimeoutMs` 清理超时节点并发 `DeviceLostMessage`。
- **单播保活**：对已知对端额外单播心跳，解决"能收不能发"的单向组播环境。

### 3.2 HTTP/1.1 传输面（53318）

服务端是 `TcpListener` + 手写 HTTP/1.1 解析（非 Kestrel）：只支持 `Content-Length`，**不支持 `Transfer-Encoding: chunked`**；每请求 `Connection: close`。

| 接口 | 方法 | 请求 | 响应 |
| :--- | :--- | :--- | :--- |
| `/api/v1/security/pair` | POST | `{deviceId, deviceName, deviceType, publicKeyBase64}` | `{accepted, deviceId, deviceName, publicKeyBase64, reason}` |
| `/api/v1/transfer/prepare` | POST | `{fileId, fileName, fileSize, chunkSize, sha256, thumbnailBase64, thumbnailMimeType, relativePath?}` | `{accepted, receivedChunks:[…], reason}` |
| `/api/v1/transfer/chunk` | POST | Body=原始切片字节；头 `X-File-Id`、`X-Chunk-Index`、（v1 另有 `X-Chunk-Hash`） | `{chunkIndex, status}` |
| `/api/v1/transfer/control` | POST | `{fileId, action}`，action ∈ `PAUSE｜RESUME｜CANCEL｜REMOVE` | `{status}` |

状态码语义（客户端按此分支，不吞成通用失败）：

| 码 | 含义 | 客户端动作 |
| :--- | :--- | :--- |
| 200 | 成功 | 继续 |
| 400 | 请求体无效 / 配对被明确拒绝 | 配对 400 → `PairingDeniedException`，任务 `Cancelled`（**不降级明文**） |
| 401 | 未配对或密文无效 | 清本地陈旧配对记录后重新握手**重试一次**（自愈） |
| 404 | 任务不存在（未 `/prepare`）或对端无 `/pair`（旧版） | 后者 → 降级明文 |
| 409 | 对端已暂停/取消，拒绝写入 | 本端转 `Paused`，等用户"继续" |
| 500 | 接收端内部错误（权限/审批/写盘） | 展示 `Error` 文本 + 完整堆栈进日志 |

实现约束（踩过的坑，勿回退）：

1. **禁止 `PostAsJsonAsync`**：.NET 上它以 chunked 发送、无 `Content-Length`，服务端读不到 body → 400。统一用 `BuildJsonContent`/`BuildSecureContent`（`ByteArrayContent`）。
2. **处理 `Expect: 100-continue`**：服务端检测到该头须立即回 `HTTP/1.1 100 Continue`，否则 body 延迟/读空；客户端侧 `Expect100ContinueTimeout = 0` 直接发 body。
3. **JSON 大小写**：服务端 `PropertyNameCaseInsensitive = true` + camelCase 输出，否则字段全为默认值。
4. 请求头上限 1 MB（防头部炸弹）。

### 3.3 配对与端到端加密（v2）

```
安装期：每端生成长期 ECDH P-256 密钥对（DeviceIdentity，仅本机存）

发送端                                  接收端
  │  POST /security/pair  {deviceId, pubKey}   ← 明文
  │ ─────────────────────────────────────────► │
  │                                            │ shared = ECDH(peerPub, selfPriv)
  │  {deviceId, pubKey}                        │ key = HKDF-SHA256(shared,
  │ ◄───────────────────────────────────────── │        salt = 词典序"idA|idB",
  │ shared = ECDH(peerPub, selfPriv)           │        info = "FileTransferApp/pairing/v2")
  │ key = HKDF(…同上，参数对称…)                 │
  │                                            │
  │  之后所有 /prepare /chunk /control 请求体：  │
  │  AES-256-GCM 帧 = nonce(12) ‖ ciphertext ‖ tag(16)
  │  头：X-Device-Id=<自己>、X-Protocol=2        │
```

- 密钥只落盘本机（`pairs.json`），**从不上网**；`salt` 用双方 deviceId 词典序拼接，固化"哪两端"的语义，防跨设备密钥混淆。
- 信任模型是 **TOFU**：陌生设备自动配对并持久化，无用户确认流程。局域网互传的可用性取舍，风险见 §5。
- 握手幂等：对端已有记录时重复 `/pair` 只是覆盖更新，不会失效旧密钥。
- **降级矩阵**：对端 `protocolVersion < 2` 或 `/pair` 返回 404 → 明文；对端 `/pair` 返回 400 且 `accepted=false` → 中止（不降级）。

### 3.4 能力协商

能力令牌随心跳广播，旧端缺省即"不支持"，功能自动降级：

| 令牌 | 作用 |
| :--- | :--- |
| `pairing` | v2 配对加密可用 |
| `chunk-gcm` | 每片请求体是 GCM 认证帧 → 发送端可**跳过整文件 SHA-256 预哈希**（首包延迟从数十秒降到 ~0） |
| `resume` | 支持切片 Bitmap 续传 |

> 注：v2 的完整性由 GCM tag 保证（发送端不携带 `X-Chunk-Hash`）；v1 明文路径发送端携带该头，接收端**写盘前校验**（SHA-256，不匹配回 400 拒绝该片，不落盘）。

### 3.5 文件夹传输的协议扩展

`relativePath` 为**可选**字段，语义是"相对接收根目录的子目录"，`/` 分隔：

| 发送端 | 接收端 | 行为 |
| :--- | :--- | :--- |
| v1.2.0 | v1.2.0 | 重建目录树 |
| v1.2.0 | v1.1.x | 旧端忽略未知字段 → 逐文件落到同一目录（同名才冲突） |
| v1.1.x | v1.2.0 | 无该字段 → 与单文件完全一致 |

约定：`relativePath` 只携带**目录**部分（`FolderScanner.DirectoryOf` 截掉文件名），文件名始终以 `fileName` 为准，避免两处文件名不一致导致落盘错位。

---

## 四、传输引擎实现

### 4.1 拆文件职责

| 文件 | 职责 |
| :--- | :--- |
| `PipelinesTransferEngine.cs` | 共享状态、FSM 流转、进度发布、`HttpClient` 构造、加密请求体构造 |
| `.Send.cs` | 建任务 → Preparing 算哈希/缩略图 → 握手（401 自愈）→ 推片 → 续传/重试 |
| `.Receive.cs` | 注册（审批 + 同目录同名清理）→ 切片落盘 → 完成校验 → 缩略图回填 |
| `.Control.cs` | 暂停/恢复/重试/取消/删除 + 对端控制应用 + `/control` 回传 |
| `PipeStreamCopier.cs` | `System.IO.Pipelines` 零拷贝搬运内核 |

### 4.2 发送链路时序

```
CreateSendTask        只取大小 → 任务卡片立刻出现在 UI（状态 Created）
   ↓ StartSend（信号量限 2 并发）
Preparing             后台算 SHA-256 + 缩略图
                      · 对端声明 chunk-gcm → 跳过整文件哈希
WaitingApproval       POST /prepare（12s 超时），401 则清配对重试一次
Transferring          按 ReceivedChunks 差集逐个 POST /chunk
                      · 每片前 await _throttle.AcquireAsync（限速）
                      · 409 → 本端转 Paused；其它异常 → Disconnected
Completed             BytesTransferred = TotalBytes，发 TransferCompletedMessage
```

关键细节：

- `PrepareTimeoutMs = 12000`：比 `HttpClient.Timeout`（30s）更短，避免对端不可达时长时间占住 `_resuming` 单飞锁导致后续重试被静默忽略。
- `RefreshPeerFromDiscovery`：重试前按 `deviceId` 拉发现层最新 IP/端口，解决对端重连换 IP 后"重试永远打旧地址"。
- 读取流必须 `CanSeek`（按切片偏移随机定位），否则直接抛异常。

### 4.3 接收链路

1. `/prepare` 命中已有 `fileId` 且仍有写入流 → 视为**恢复**，回传 Bitmap 并把 `Paused/Disconnected` 拉回 `Transferring`（否则恢复后首片必被 409 拒）。
2. 新任务：`ITransferApprovalService` 审批 → 桌面弹窗（可改保存路径），无主窗口时自动接受。
3. `SafeRelativePath.Normalize(relativePath)` 清洗 → `CleanupStaleReceiveTasksByName(fileName, relativeDir)` 只清理**同目录 + 同名**的未完成任务（否则子目录同名文件互杀）。
4. `OpenWriteStreamAsync(fileName, size, relativeDir)` 写 `*.tmp`，预分配长度。
5. 每片 `WriteChunkAsync`：定位写入 → `ReceivedChunks.Add` → 进度 → 收齐则 `FinalizeWriteAsync`（`tmp → final`）。
6. 完成校验：非空 `sha256` 则比对，不一致 → `Failed`；校验异常不阻断完成。
7. 无缩略图时从落地文件再生成一次并发 `TransferThumbnailUpdatedMessage`。

### 4.4 断点续传与状态同步

- 续传唯一入口 `ResumeSendAsync`（本地恢复 / 对端 RESUME / 本地重试共用），用 `_resuming` 做**单飞**：同任务只允许一条续传链路，重复触发直接忽略并记日志。
- 控制命令双向同步：本端切状态后 `NotifyPeerControlAsync`（fire-and-forget，吞异常）。接收方向目标端口固定 `53318`（因为接收侧 `Peer` 来自 TCP 源端口，是临时端口）。
- 接收端是被动方：本地"恢复/重试"只同步状态 + 通知发送端重推。

### 4.5 并发、背压与限速

| 参数 | 值 | 位置 |
| :--- | :--- | :--- |
| 发送并发上限 | 2 | `MaxConcurrentSends` + `SemaphoreSlim` |
| 切片大小 | 2 MB | `ProtocolConstants.ChunkSize` |
| Pipelines 缓冲 | 64 KB | `ReceiveBufferSize` |
| 进度推送 | 100 ms 或推进 ≥5%（任一满足） | `ProgressPublishIntervalMs` / `ProgressStepRatio` |
| 带宽限速 | 默认 0（不限），`MaxSendBytesPerSecond` 可运行期调整，设置页提供字节/秒入口（持久化于 `ISettingsStore`） | `BandwidthThrottle` |

> 进度限频必须同时保留"步进"条件：纯时间限频在局域网快传（<100 ms 完成）时会吞掉全部中间帧，UI 只见 0%→100%。

### 4.6 有限状态机（真实转换表）

```
Created → Preparing → WaitingApproval → Transferring ⇄ Paused
                          │                │  ↑
                          │                ├→ Disconnected ─┐
                          │                ├→ Completed     │
                          └────────────────┴→ Failed ───────┘（可重试回 Transferring）
任何活动状态 → Cancelled（终态）
```

`TransferStateMachine` 是唯一裁决者，非法流转**抛异常**（不是静默忽略）。`Completed`/`Cancelled` 为不可逆终态；`Failed` 唯一出边是 `Transferring`。

---

## 五、安全边界与已知风险

| 项 | 现状 | 风险 / 处置 |
| :--- | :--- | :--- |
| 路径穿越 | `SafeRelativePath`：丢绝对路径/盘符/UNC、剔 `..`、限深 16、段长 96、替换非法字符与 `CON/NUL/COM1…` 保留名；三端 `IStorageService` 强制走它 | 已覆盖；新增平台实现必须复用，禁止自行拼路径 |
| 密钥保存 | `pairs.json` 存 base64 共享密钥；`identity` 存 PKCS#8 私钥 | **未用平台安全存储**（DPAPI/Keychain/Keystore）。缺口，见 §10 |
| 重放防护 | 每请求独立随机 nonce，无序号/时间窗 | GCM 保证完整性，但**未防重放**。请求幂等性有限（重复 `/chunk` 只是重写同偏移），实际影响小，仍列缺口 |
| 配对身份 | TOFU 自动配对，配对页展示公钥短指纹供人工核验 | 同网段攻击者可中间人。指纹仅作展示比对（v1.3.0 起），未做首次配对强制确认，仍列缺口 #6 |
| 明文降级 | 对端 v1 或 `/pair` 404 → 明文 | 可用性优先的设计；敏感场景应在 UI 明示"本次传输未加密" |
| 明文 chunk 哈希 | `X-Chunk-Hash` v1 发送，接收端写盘前校验（SHA-256），不匹配回 400 拒绝该片 | 已补逐片完整性；未做坏片自动重传（靠发送端整体重试） |
| 端口固定 | 53317 / 53318 硬编码 | 便于防火墙规则与扫码直连；同机多实例会冲突 |
| 请求面上限 | 头部 1 MB、body 由 `Content-Length` 决定 | 切片请求为 2 MB 级，注意别把单请求上限调得过高 |

---

## 六、平台落地

### Windows
- **防火墙**：`WindowsFirewallRegistrar` 首次运行注册两条入站规则——`FileTransferApp-TCP`（TCP 53318 传输面）与 `FileTransferApp-UDP`（UDP 53317 发现面），并清理旧版单一规则 `FileTransferApp`。非管理员权限下 `netsh` 静默失败并写 Trace，不影响启动。
- **通知**：`WindowsNotificationService` 发 Toast；`TransferNotificationBridge` 统一节流 900 ms。
- **托盘常驻与关闭行为**（v1.3.0+）：桌面端 `MainWindow` 创建 `TrayIcon`（`appicon_16.png`），双击还原窗口，右键菜单「打开主窗口 / 退出」。**进程关闭模式改为 `OnExplicitShutdown`**——否则窗口隐藏/关闭会触发 `OnLastWindowClose` 直接结束进程，收托盘失效（这是本功能最关键的一处）。窗口"−"或任务栏最小化 → 隐藏收托盘；点"×"按持久化的关闭行为策略执行：`close-behavior`（`ask` 默认 / `tray` 隐藏到托盘 / `quit` 直接退出），首次（`ask`）弹出居中菜单让用户选择并可选「记住我的选择」。策略在设置页「启动」区块可改（每次询问 / 隐藏到托盘 / 直接退出）。
- **开机自启**：`IAutoStartService`（Core 接口）+ `WindowsAutoStartService`（Desktop，写 `HKCU\...\Run`，值名 `FileTransferApp`，命令行带 `--autostart` 参数）。设置页「开机自启」开关默认关闭；「自启后静默进托盘」开关（`auto-start-silent`）开启时，`--autostart` 拉起后 `MainWindow` 不显示主窗口直接收托盘。非 Windows 平台由 `NullAutoStartService` 兜底（不支持）。
- **单文件发布**（v1.3.0+）：win-x64 用 `PublishSingleFile=true` 产出单 exe（约 148 MB，含 .NET 运行时与 SkiaSharp 原生库），自启命令写的是单文件 exe 全路径，用户移动文件后自启仍有效。**关键：Desktop 的 `Assets/**` 必须声明为 `AvaloniaResource`（不是 `Content`）**——否则托盘图标 `avares://FileTransferApp.Desktop/Assets/appicon_16.png` 加载失败、托盘静默无图标（这是单文件化时顺带修掉的既有 bug）。CI 打包时仅 `Compress-Archive` 单个 exe，第三方原生库的 `.pdb` 不进 zip。
- **拖拽**：`MainView` 处理 `DragDrop.DropEvent`；路径用 `Directory.Exists` / `File.Exists` 判定类型（**不能用 `Uri.IsFile`**，其表示"是否 file:// 协议"，对目录同样为 true）——拖拽结果统一交给 `MainViewModel.SendPathsAsync` 按路径类型分派：目录递归发送、文件普通发送。
- **默认存储位置**（v1.3.0+）：桌面端接收目录默认 `%UserProfile%\Downloads\FileTransferApp`，可在设置页「传输」区块修改（`ReceiveDirectorySettings`，key=`receive-directory`）；保存时规范化并拒绝相对路径，接收时若自定义目录不可用自动回退默认。仅 Windows 显示该设置项。
- **日志**：`RollingFileTraceListener` 落 `%LOCALAPPDATA%/FileTransferApp/fta.trace.log`，按大小滚动。

### Android
- **前台服务**：`TransferForegroundService` + `AndroidKeepAliveService`，通知栏带操作按钮（`NotificationActionReceiver`）。
- **存储**：公共 `Download` 目录无写权限时自动降级到应用私有外存；`*.tmp` 预分配，失败回收。接收目录固定，不提供自定义（沙箱/SAF 限制）。
- **电池优化**：`AndroidBatteryOptimizationService` 引导加入白名单，否则长传被系统掐断。
- **深链**：注册 `fta://connect`，相机扫码直接唤起并填入目标。
- **文件选择**：`AndroidFilePickerService` 走 SAF；**目录树无法映射为可读写本地路径**，因此"发送文件夹"入口在移动端隐藏（仅桌面端支持拖拽目录发送）。

### iOS
- **权限**：`Info.plist` 需 `NSLocalNetworkUsageDescription`（iOS 14+ 缺失则局域网请求被静默阻断）。
- **通知**：`IOSKeepAliveService` 本地通知；**`UNNotificationPresentationOptions.Banner` 需 iOS 14**，而最低支持 13.0 —— 必须按版本分支（14+ `Banner`，13 `Alert`），否则老设备前台通知静默丢失（v1.2.0 已修）。
- **后台**：退后台约 30s 被冻结，大文件传输需提示用户保持前台。

---

## 七、UI 与 MVVM 契约

### 消息总线（`WeakReferenceMessenger`）

```csharp
DeviceDiscoveredMessage(DeviceNode)      DeviceLostMessage(string)
DeviceUpdatedMessage(DeviceNode)         // 地址/名称变化就地刷新
TransferStatusChangedMessage(string FileId, TransferState NewState)
TransferProgressMessage(string FileId, long BytesTransferred, long TotalBytes, double Speed)
TransferCompletedMessage(string FileId, bool Success, string? ErrorMessage)
TransferTaskRemovedMessage(string FileId)
TransferThumbnailUpdatedMessage(string FileId, string ThumbnailBase64, string? MimeType)
```

### 视图与职责

| 视图 | 职责 |
| :--- | :--- |
| `MainView` | 设备列表 + 传输列表（统一「发送」入口：点击选文件，文件夹通过拖拽发送）+ 顶部提示条 |
| `ConnectView` | 手动 IP 直连、连接码二维码 |
| `PairingView` | 已配对设备列表、解除配对（当前无公钥指纹展示） |
| `HistoryView` | 终态任务历史（持久化） |
| `LogsView` | 运行日志查看/导出 |
| `SettingsView` | 外观（主题/语言）、电池优化、工具入口、关于 |
| `AboutView` | 版本、协议版本、构建信息 |

### 错误呈现

引擎只写 `ErrorCode`（`Err.*`）+ `ErrorArgs`，UI 负责本地化；`ErrorMessage` 是兜底原文。这样新增语言不需要改引擎。

### 提示条（`NoticeText`）

文件夹发送的反馈走顶部提示条而非阻塞弹窗：空目录、超 5000 文件、扫描失败、已排队 N 个文件。带版本号（`_noticeVersion`）自动 6s 清除，避免旧消息把新消息顶掉。

---

## 八、测试与质量门禁

| 项 | 现状 |
| :--- | :--- |
| 用例总数 | **405**（Core 382 + App 23），267 个 `Fact/Theory` 声明展开 |
| 覆盖重点 | 协议序列化/兼容、ECDH 派生对称性、GCM 加解密、状态机非法流转、续传 Bitmap、路径清洗（含穿越/保留名/深度）、目录扫描、同名清理、通知桥节流 |
| CI | 三个 job：`Test`（ubuntu）、`Android APK`（ubuntu + JDK 21）、`Windows x64`；tag `v*` 触发 `Release` 上传产物 |
| 发版 | 版本号 4 处同步（3 个 `<Version>` + Android `ApplicationDisplayVersion`/`VersionCode`）→ CI 绿 → 打 tag |
| 发布说明 | 写 `.github/release-notes/<tag>.md` 入库；Release job 用 `body_path` 取它，未命中才回退自动生成（`action-gh-release@v3` 重跑会覆盖自动笔记，手改正文会丢） |
| 依赖 | Actions 由 Dependabot 每周合并成一个 PR；**NuGet 人工升级**（Dependabot 容器缺 android/ios workload，restore 必失败） |

### 两个平台构建坑（勿重复排查）

1. **`APT2098 … drawable_xxx.xml.flat: failed to open file`**：不是资源写错，是 `obj/*/flat` 的 aapt2 增量缓存损坏。删 `obj/<config>/net10.0-android/flat` 重编即好。
2. **iOS CA1416（`Banner` 需 iOS 14）**：不要用 `#pragma` 压警告，按 `OperatingSystem.IsIOSVersionAtLeast(14)` 分支。

---

## 九、与 v1.0.0 计划稿的差异（重要）

| 项 | 计划稿（v1.0.0） | 实际实现（v1.2.0） |
| :--- | :--- | :--- |
| 工程拆分 | `FileTransferApp.UI` + `FileTransferApp.Platforms/{Desktop,Android,iOS}` | `FileTransferApp`（共享 UI）+ 三个独立头项目 |
| `IStorageService` | `OpenWriteStreamAsync(fileName, totalSize)` | `+ string? relativeDirectory`，且必须走 `SafeRelativePath` |
| `ITransferEngine` | 无 `relativePath` 参数 | `CreateSendTaskAsync(..., string? relativePath = null)` |
| 协议版本 | 仅 v1 明文 | **v2 配对加密**，v1 保留兼容；新增 `/security/pair` 与能力令牌 |
| 加密 | 未设计 | ECDH P-256 + HKDF-SHA256 + AES-GCM-256，请求体 AEAD |
| 文件夹传输 | 未设计 | 已实现（桌面发送 / 全平台接收 / 路径清洗 / 5000 上限） |
| 状态机 | 与实现一致 | 增加了 `Failed → Transferring` 重试边 |
| 端口 | 53317 / 53318 | 一致（未变） |
| 切片 | 2 MB | 一致（未变） |
| 缩略图 | 计划"视频首帧" | 实际为图片类 JPEG；视频首帧未实现 |
| 并发 | 未量化 | 发送并发 2 + 带宽节流（节流暂无 UI 入口） |

---

## 十、后续路线与缺口

> v1.3.0 已落地：限速设置 UI、Windows 防火墙 UDP 规则、配对页公钥指纹展示、明文分片哈希校验（仅拒绝）、Windows 托盘常驻与开机自启（含自启静默进托盘、关闭行为可选「每次询问/隐藏到托盘/直接退出」）、Windows 单文件发布、默认存储位置设置、统一发送入口、Android 安全区自适应修复与局域网双向发现修复。
> 下列为剩余缺口。

**功能缺口**
1. **移动端发送文件夹**：需要 SAF 目录树逐层 `DocumentFile` 流式读取，不能走本地路径；工作量独立。
2. 空目录不传输、接收同名不自动重命名——当前是刻意的简单策略，若要支持需在协议里加"目录清单"与"命名冲突策略"。
3. 视频首帧缩略图（现仅图片）。

**安全加固**
4. 私钥与共享密钥迁到平台安全存储（DPAPI / Keychain / Keystore），`pairs.json` 只留索引。
5. 加密帧加序号或时间窗，补重放防护。
6. 配对增加公钥指纹**强制确认**（首次连接弹窗比对，或扫码带指纹），把 TOFU 升级为可验证；当前仅展示指纹供人工比对。
7. 明文分片哈希校验已实现「拒绝坏片」，但未做坏片自动重传——损坏片需发送端整体重试（或后续补单片重传）。

**工程化**
8. 等 Dependabot 支持移动端 workload 后，把 NuGet 收回自动更新。
9. 给 `TransferHttpServer` 补并发连接数上限与慢连接超时（当前每连接一 Task，无上限）。

