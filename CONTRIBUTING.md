# 贡献指南（Contributing to GhostGal）

感谢你关注并参与 `GhostGal` 的开发！在提交 Issue 或 Pull Request 前，请先阅读以下工程红线与协作规范。

---

## 1. 必须遵守的工程红线

任何修改 `src/` 的代码都不得突破以下底线：

1. **严格零注入（Zero-Injection）**：
   - 禁止在 `src/` 中引入 `CreateRemoteThread`、`WriteProcessMemory`、`ReadProcessMemory`、`VirtualAllocEx`、`SetWindowsHookEx`（`WH_KEYBOARD_LL` / `WH_MOUSE_LL`）、`GetAsyncKeyState`、`GWLP_HWNDPARENT` 或任何 DirectX / Vulkan Hook。
   - 全局热键必须仅使用 `RegisterHotKey` / `UnregisterHotKey`。
   - 严禁未经架构评审在 `src/` 中引入 `SendInput`（实验性 Tier 2 键盘回退仅属于 M2 独立显式开关设计，M1 生产代码禁止包含 `SendInput`）。
   - 所有 Win32 / COM API 必须通过各项目 `NativeMethods.txt` 白名单经 `CsWin32` 显式引入，禁止随手堆砌未审计的 `[DllImport]`。
2. **GPU 零回读（Zero GPU→CPU Readback）**：
   - `src/GhostGal.Capture/` 中禁止出现 `ResourceUsage.Staging`、`CopyResource`、`Map` / `MapSubresource`（M3 OCR 差分采样需严格限制在受控独立路径，不得污染主渲染管线）。
3. **预写崩溃恢复 fail-closed 原则**：
   - 任何对外部目标窗口或音频状态的修改必须先持久化 `Intent`，再执行系统调用，并在回读确认后更新为 `Applied` 或 `Restored`。
   - 禁止覆盖尚未完成恢复的 `active-session.json`；禁止在进程身份无法验证或恢复状态不确定（`RestoreUncertain`）时删除恢复日志。
4. **分层与只读归档边界**：
   - `src/GhostGal.Core` 必须保持纯 `net10.0`，零 Win32/WPF 依赖。
   - `spikes/` 为 Phase 0 历史验收归档目录，正式功能开发请勿修改 `spikes/`。
5. **脱敏与诚实度量**：
   - 文档、日志与验证报告禁止包含私人本机路径、密钥、无关进程标题。
   - 禁止把 `GhostGal.TestDummy` 自动化通过表述为真实商业 Galgame 兼容验收通过。

---

## 2. 开发与提交规范

### 分支与 Commit 约定

- 从 `main` 切出特性或修复分支：`feat/<topic>`、`fix/<topic>`、`docs/<topic>`、`chore/<topic>`。
- 提交信息遵循 [Conventional Commits](https://www.conventionalcommits.org/)：
  - `feat(core): ...` / `feat(win32): ...` / `feat(capture): ...` / `feat(app): ...`
  - `fix(...): ...`、`docs(...): ...`、`test(...): ...`、`chore(...): ...`

### TDD 与本地验证要求

提交 PR 前请在本地完成全量构建与测试，确保 **0 警告、0 错误**：

```powershell
# 1. Debug & Release 构建
dotnet build GhostGal.sln -c Debug
dotnet build GhostGal.sln -c Release

# 2. 纯领域单元测试
dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug

# 3. 跨进程 Win32 / WASAPI / WGC / 桌面穿透集成测试（请在空闲交互桌面执行）
dotnet test tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj -c Debug
```

---

## 3. 协议声明

本项目采用 **GNU General Public License v3.0 (GPL-3.0)**。你向本项目提交的 Pull Request 与代码贡献将同样以 GPL-3.0 协议发布，详见 [LICENSE](LICENSE)。
