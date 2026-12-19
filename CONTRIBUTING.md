# 贡献指南

## 环境

| 目标 | 需要 |
|------|------|
| 全解决方案 | .NET 10 SDK |
| Android | Android SDK (API 36 build-tools) + JDK 21 |
| iOS | macOS + Xcode |
| 桌面 | Windows 10+（`net10.0-windows` 才含系统 Toast / 防火墙注册） |

## 本地构建与测试

```bash
dotnet build FileTransferApp.slnx -c Debug
dotnet test  FileTransferApp.slnx -c Debug
```

当前基线：**430 个测试用例**（Core 392 + UI 38），构建应保持 0 错误、0 新增警告。

> 踩坑记录：Android 构建若报 `APT2098 ... .xml.flat: failed to open file`，是 `obj/.../flat` 里的 aapt2 增量缓存损坏，删掉该目录重编即可，不是资源本身的问题。
>
> 踩坑记录：Android Release 的 `mono-aot-cross` 在 Windows 上并发跑多个 ABI 时偶发卡死不退出（进程空闲占着句柄，连带后续报 `XAGNM7009 missing native code generation state`）。解法：`dotnet publish` 加 `-m:1 -p:_DisableParallelAot=true` 串行执行 AOT，并删掉 `src/FileTransferApp.Android/obj/Release`、`bin/Release`（以及共享项目对应的 `obj/Release/net10.0-android`）后重编。若串行 AOT 仍卡在某个模块（`mono-aot-cross` CPU≈0、线程停在 `Wait UserRequest`），清理 Release 中间产物后重试；仅用于本地 UI 验证的测试包可临时加 `-p:RunAOTCompilation=false -p:AndroidEnableProfiledAot=false` 跳过 AOT（APK 约 80MB，功能不受影响，正式发布仍需 AOT）。
>
> 踩坑记录：桌面托盘功能要求「收托盘后台常驻」，**必须把 `IClassicDesktopStyleApplicationLifetime.ShutdownMode` 改成 `OnExplicitShutdown`**。默认 `OnLastWindowClose` 会在窗口隐藏/关闭时直接结束进程，导致隐藏到托盘即退出，整个功能失效。

## 提交信息

采用 Conventional Commits，便于从历史生成 Release Notes：

```
feat(engine): 文件夹递归发送
fix(android): 前台服务在断网后重建
perf(discovery): 空闲心跳降频
refactor(di): 统一 ServiceConfiguration 装配
docs / chore / test / build / ci
```

作用域常用：`core` `protocol` `engine` `discovery` `ui` `android` `ios` `desktop` `ci`。

## 分支保护（维护者设置）

仓库 → Settings → Branches → 为 `main` 添加规则：

- **Require a pull request before merging**：至少 1 个 review
- **Require status checks to pass**：勾选 `test` / `android` / `windows`（CI 的三个 job 名）
- **Require branches to be up to date before merging**
- **Require linear history**（配合 squash merge）
- **Do not allow bypassing the above settings**
- 禁止 force push、禁止删除 `main`

单人维护时若不启用 PR 强制，至少保留 `Require status checks`，避免红着 CI 打 tag。

## 发版流程

> **打 tag 不是例行动作，而是「发布决策」**。日常提交（feat / fix / chore / docs 等）
> 直接推 `main` 即可，**不需要每次提交都打 tag**。只有攒够一批用户可见变更、
> 决定对外发布新版本时，才提版本号并打 tag。

版本号分布在 4 处，必须同步：

| 文件 | 字段 |
|------|------|
| `src/FileTransferApp/FileTransferApp.csproj` | `<Version>` |
| `src/FileTransferApp.Core/FileTransferApp.Core.csproj` | `<Version>` |
| `src/FileTransferApp.Desktop/FileTransferApp.Desktop.csproj` | `<Version>` |
| `src/FileTransferApp.Android/FileTransferApp.Android.csproj` | `<ApplicationDisplayVersion>` + `<ApplicationVersion>`（整数，单调递增） |

```bash
# 1. 改完版本号，本地构建 + 测试
git commit -am "release: v1.2.0"
git push origin main

# 2. 等 main 上 CI 变绿后，仅在确认发布时才打 tag（tag 会触发 Release job 自动打包并发版）
git tag v1.2.0
git push origin v1.2.0
```

Release job 会自动上传：

- `com.CompanyName.FileTransferApp-Signed.apk`（fat APK）
- `FileTransferApp-vX.Y.Z-win-x64.zip`（内含单个 `FileTransferApp.Desktop.exe`，单文件发布、免安装 .NET）

> Windows 产物为**单文件发布**（`PublishSingleFile=true`），zip 里只有一个 exe（约 148 MB，
> 已含 .NET 运行时与 SkiaSharp 原生库）。若要在本机复现，见 `ci.yml` 的 `windows` job 的
> publish 参数，不要用默认的目录发布（会产出一堆 dll，且自启命令写的是目录内 exe、移动即失效）。

### 发布说明

打 tag 前先把说明写到 `.github/release-notes/<tag>.md`（例如 `v1.3.0.md`），提交进仓库：
Release job 检测到该文件就以它为正文（`body_path`），否则回退到按标签自动生成。

必须走文件的原因：`softprops/action-gh-release@v3` 在**重跑**发版时，若启用 `generate_release_notes`，
会用自动生成的笔记覆盖已发布正文——网页端手改的内容会丢。说明入库既可复现，也能让正文可 review。

## 依赖升级

- **GitHub Actions**：Dependabot 每周自动检查，所有 action 合并成一个 PR。
- **NuGet**：**不交给 Dependabot**。解决方案含 Android / iOS 头项目，Dependabot 的更新容器没有
  对应 workload，`dotnet restore` 必然失败。升级方式：手动改 `Directory.Packages.props`
  → 本地全量构建 + 测试 → CI 全绿后合入。Avalonia 系列必须**同版本一起升**。

## 改动协议时

`ProtocolConstants` / 请求头 / `/prepare` 请求体属于线上协议，旧版对端必须仍能互通：

1. 新增字段一律**可选**，缺失时走默认值（参考 `X-Protocol` 缺失即视为 v1）
2. 不要复用已有字段改变语义
3. 在 PR 描述里写清「旧版本对端会发生什么」
4. 同步更新 `README.md` 的通信协议章节
