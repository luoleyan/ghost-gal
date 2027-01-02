## 变更摘要（Summary）

<!-- 简述本次 PR 解决的问题、改动动机与核心实现 -->

## 关联 Issue

<!-- 如：Closes #123 -->

## 工程红线自检（Checklist）

- [ ] **零注入红线**：`src/` 未新增任何 DLL 注入、DX/Vulkan Hook、内存读写、`SetWindowsHookEx`、`GetAsyncKeyState`、`GWLP_HWNDPARENT` 或未经评审的 `SendInput`
- [ ] **Layer 1 零回读红线**：`src/GhostGal.Capture/D3D11ProjectionRenderer.cs` 未新增 `ResourceUsage.Staging`、`CopyResource`、`CopySubresourceRegion`、`Map` / `MapSubresource`（Layer 2 `TextDisguise` ROI 采样严格隔离在 `RoiDiffSampler.cs`）
- [ ] **密钥、缓存与崩溃恢复红线**：API Key 仅经 Windows DPAPI 存入 `secrets.bin` 零明文落盘；持久化译文缓存 `cache/*.json` 零密钥/零本机路径且防路径穿越；外部窗口与音频（含独立音量 `AudioVolume`）修改严格遵循 `Intent → Applied → Restored`，未破坏 fail-closed 日志保留与重连拦截规则
- [ ] **归档隔离**：未修改只读归档目录 `spikes/`
- [ ] **脱敏与诚实度量**：报告与日志无私人本机路径或密钥，未将 `GhostGal.TestDummy` 结果混同为真实 Galgame 验收
- [ ] **AI 辅助开发合规与防锁定**：未引入绑定单一闭源模型厂商（含 Anthropic / Claude 专有 SDK、Hook 或订阅 OAuth）的硬依赖，且未向消费级 AI 会话泄露密钥/私有上下文（见 [docs/AI_DEVELOPMENT.md](../docs/AI_DEVELOPMENT.md)）

## 本地验证证据

- [ ] `dotnet build GhostGal.sln -c Debug`（0 警告，0 错误）
- [ ] `dotnet build GhostGal.sln -c Release`（0 警告，0 错误）
- [ ] `dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug`（全绿）
- [ ] `dotnet test tests/GhostGal.OcrAndTranslate.Tests/GhostGal.OcrAndTranslate.Tests.csproj -c Debug`（全绿）
- [ ] `dotnet test tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj -c Debug`（空闲桌面全绿 / 如未涉及平台层请说明）
- [ ] （如涉及打包/资源）`scripts/publish-release.ps1` 单文件发布（0 警告，0 错误）

## 协议确认

- [ ] 本次贡献为本人有权授权的原创或兼容代码（不含 GPL/AGPL 强传染片段），确认按本项目 **MIT + No Capture License (MITNC-1.1, `LicenseRef-MITNC-1.1`)** 协议发布
