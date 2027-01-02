# 贡献指南（Contributing to GhostGal）

感谢你关注并参与 `GhostGal` 的开发！在提交 Issue 或 Pull Request 前，请先阅读以下工程红线与协作规范。

---

## 1. 必须遵守的工程红线

任何修改 `src/` 的代码都不得突破以下底线：

1. **严格零注入（Zero-Injection）**：
   - 禁止在 `src/` 中引入 `CreateRemoteThread`、`WriteProcessMemory`、`ReadProcessMemory`、`VirtualAllocEx`、`SetWindowsHookEx`（`WH_KEYBOARD_LL` / `WH_MOUSE_LL`）、`GetAsyncKeyState`、`GWLP_HWNDPARENT` 或任何 DirectX / Vulkan Hook。
   - 全局热键必须仅使用 `RegisterHotKey` / `UnregisterHotKey`。
   - 严禁未经架构评审在 `src/` 中引入 `SendInput`（实验性 Tier 2 键盘回退目前保持延后，生产代码严守零 `SendInput`）。
   - 所有 Win32 / COM API 必须通过各项目 `NativeMethods.txt` 白名单经 `CsWin32` 显式引入，禁止随手堆砌未审计的 `[DllImport]`。
2. **Layer 1 GPU 零回读（Zero GPU→CPU Readback）**：
   - `src/GhostGal.Capture/D3D11ProjectionRenderer.cs` 中禁止出现 `ResourceUsage.Staging`、`CopyResource`、`CopySubresourceRegion`、`Map` / `MapSubresource`。
   - Layer 2 `TextDisguise` 的 8Hz ROI 差分采样必须物理隔离在 `src/GhostGal.Capture/RoiDiffSampler.cs`，仅在 `TextDisguise` 激活时分配，切离/老板键/解绑立即释放。
3. **预写崩溃恢复 fail-closed 原则**：
   - 任何对外部目标窗口或音频状态（静音与独立音量 `AudioVolume`）的修改必须先持久化 `Intent`，再执行系统调用，并在回读确认后更新为 `Applied` 或 `Restored`。
   - 禁止覆盖尚未完成恢复的 `active-session.json`；禁止在进程身份无法验证或恢复状态不确定（`RestoreUncertain`）时删除恢复日志；损坏日志或未恢复日志存在时必须阻止新附着、一键重连与未记账音频写回。
4. **密钥、本地缓存与供应链完整性原则**：
   - 翻译 API Key 必须经 Windows DPAPI（`CurrentUser`，`DpapiSecretStore`）加密存入独立 `secrets.bin`，严禁写入 `settings.json`、`profiles.json`、`cache/*.json`、日志或异常提示。
   - 持久化译文缓存（`cache/*.json`）必须强制路径穿越校验、原子写入与错误路径脱敏。
   - ONNX 模型导入/下载必须诚实区分“已通过预期 SHA-256 校验”与“仅记录本地哈希”，拒绝 HTTP 200 HTML 错页。
5. **分层与只读归档边界**：
   - `src/GhostGal.Core` 必须保持纯 `net10.0`，零 Win32/WPF 依赖。
   - `NativeOverlayWindowHost` 严禁启用 WPF `AllowsTransparency` 或 Win32 `CS_OWNDC`。
   - `spikes/` 为 Phase 0 历史验收归档目录，正式功能开发请勿修改 `spikes/`。
6. **脱敏与诚实度量**：
   - 文档、日志与验证报告禁止包含私人本机路径、密钥、无关进程标题。
   - 禁止把 `GhostGal.TestDummy` 自动化通过表述为真实商业 Galgame 兼容验收通过。

---

## 2. 开发与提交规范

### 分支与 Commit 约定

- 从 `main` 切出特性或修复分支：`feat/<topic>`、`fix/<topic>`、`docs/<topic>`、`chore/<topic>`。
- 提交信息遵循 [Conventional Commits](https://www.conventionalcommits.org/)：
  - `feat(core): ...` / `feat(win32): ...` / `feat(capture): ...` / `feat(ocr): ...` / `feat(translate): ...` / `feat(ui): ...` / `feat(app): ...`
  - `fix(...): ...`、`docs(...): ...`、`test(...): ...`、`chore(...): ...`

### TDD 与本地验证要求

提交 PR 前请在本地完成全量构建与全部 3 个测试套件验证，确保 **0 警告、0 错误**：

```powershell
# 1. Debug & Release 构建
dotnet build GhostGal.sln -c Debug
dotnet build GhostGal.sln -c Release

# 2. 纯领域单元测试
dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug

# 3. OCR 与翻译管线测试
dotnet test tests/GhostGal.OcrAndTranslate.Tests/GhostGal.OcrAndTranslate.Tests.csproj -c Debug

# 4. 跨进程 Win32 / WASAPI / WGC / 桌面穿透与 M3–M6 E2E 集成测试（请在空闲交互桌面执行）
dotnet test tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj -c Debug

# 5. （如涉及打包发布）验证 win-x64 单文件发布（须保证 0 警告、0 错误）
powershell -ExecutionPolicy Bypass -File scripts/publish-release.ps1 -Version 0.6.0
```

---

## 3. AI 辅助开发规范与闭源供应商风险警示

本项目允许在人类工程师主导与全量测试兜底前提下使用 AI 编程工具，但严守**模型中立、防生态锁定、禁传敏感上下文**三项原则：

- **禁止厂商锁定**：不得在仓库中固化依赖单一闭源模型厂商的专有 SDK、构建脚本、Hook 或消费级订阅 OAuth 桥接；翻译层坚持标准 OpenAI 兼容协议 + DeepL / DeepLX + 本地 Ollama。
- **严防 Anthropic（「A÷」）系模型与工具链风险**：鉴于 Anthropic 在 2025–2026 年间连续出现全球股权穿透封禁、突袭断供 Windsurf、2026-04-04 全面封杀第三方工具订阅 OAuth、Pro/Max 临时周限额争议、消费级对话默认 Opt-out 训练并留存 5 年以及自动化黑盒误封等高危事件，**强烈警示贡献者切勿将主力开发环境或项目工作流绑定至 Anthropic / Claude 生态，更严禁向消费级 Claude 会话粘贴任何项目密钥、私有路径或未公开敏感代码**。
- 完整事实核验锐评、风险避坑清单与公开参考信源见 [**docs/AI_DEVELOPMENT.md**](./docs/AI_DEVELOPMENT.md)。

---

## 4. 协议声明

本项目当前源码采用 **MIT + No Capture License ([MITNC-1.1](LICENSE), `LicenseRef-MITNC-1.1`)**（[the-shop/mitnc](https://github.com/the-shop/mitnc)）。需注意：`MITNC-1.1` 为**源码可用协议（Source-Available，非 OSI 认证开源）**，与 GPL/AGPL 不兼容，且 `NC` 表示 **No Capture** 而非禁止商用。

你向本项目提交的 Pull Request 与代码贡献须为你有权授权的原创或兼容代码，并确认同意按 `MITNC-1.1` 协议发布（禁止在未获许可前提下引入 GPL/AGPL 强传染代码片段）。历史已发布的 `v0.3.0`–`v0.5.0` 制品仍维持原 `GPL-3.0` 协议。
