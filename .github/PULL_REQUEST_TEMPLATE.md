## 变更摘要（Summary）

<!-- 简述本次 PR 解决的问题、改动动机与核心实现 -->

## 关联 Issue

<!-- 如：Closes #123 -->

## 工程红线自检（Checklist）

- [ ] **零注入红线**：`src/` 未新增任何 DLL 注入、DX/Vulkan Hook、内存读写、`SetWindowsHookEx`、`GetAsyncKeyState`、`GWLP_HWNDPARENT` 或未经评审的 `SendInput`
- [ ] **Layer 1 零回读红线**：`src/GhostGal.Capture/D3D11ProjectionRenderer.cs` 未新增 `ResourceUsage.Staging`、`CopyResource`、`CopySubresourceRegion`、`Map` / `MapSubresource`（Layer 2 `TextDisguise` ROI 采样严格隔离在 `RoiDiffSampler.cs`）
- [ ] **密钥与崩溃恢复红线**：API Key 仅经 Windows DPAPI 存入 `secrets.bin` 零明文落盘；外部窗口/音频修改严格遵循 `Intent → Applied → Restored`，未破坏 fail-closed 日志保留规则
- [ ] **归档隔离**：未修改只读归档目录 `spikes/`
- [ ] **脱敏与诚实度量**：报告与日志无私人本机路径或密钥，未将 `GhostGal.TestDummy` 结果混同为真实 Galgame 验收

## 本地验证证据

- [ ] `dotnet build GhostGal.sln -c Debug`（0 警告，0 错误）
- [ ] `dotnet build GhostGal.sln -c Release`（0 警告，0 错误）
- [ ] `dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug`（全绿）
- [ ] `dotnet test tests/GhostGal.OcrAndTranslate.Tests/GhostGal.OcrAndTranslate.Tests.csproj -c Debug`（全绿）
- [ ] `dotnet test tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj -c Debug`（空闲桌面全绿 / 如未涉及平台层请说明）

## 协议确认

- [ ] 本次贡献确认按本项目 **GNU General Public License v3.0 (GPL-3.0)** 协议发布
