## 改动说明

<!-- 这个 PR 做了什么，为什么需要 -->

## 改动类型

- [ ] 新功能 (feat)
- [ ] 缺陷修复 (fix)
- [ ] 重构 / 性能 (refactor / perf)
- [ ] 文档 / 工程化 (docs / chore)
- [ ] 破坏性变更（协议或配置不兼容，需在描述里说明迁移方式）

## 影响范围

- [ ] Core（协议 / 引擎 / 状态机 / 加密）
- [ ] 共享 UI（Avalonia View / ViewModel / 本地化）
- [ ] Desktop
- [ ] Android
- [ ] iOS
- [ ] CI / 构建脚本

## 自测情况

```
dotnet build FileTransferApp.slnx -c Debug
dotnet test  FileTransferApp.slnx -c Debug
```

- [ ] 构建通过（0 新增警告）
- [ ] 测试全部通过（当前基线 369 个用例）
- [ ] 手测平台：<!-- 例如 Windows → Android 传 500MB 文件 -->

## 协议 / 兼容性

<!-- 是否改动 ProtocolConstants、请求头、prepare 请求体？旧版本对端能否互通？ -->

## 截图 / 录屏

<!-- UI 改动请附前后对比 -->
