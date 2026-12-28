# 安全策略（Security Policy）

## 支持的版本

| 版本 / 分支 | 安全修复支持 |
|---|---|
| `main`（M1 Core Visual Projection MVP） | 支持 |
| `spikes/`（Phase 0 历史原型归档） | 不维护（仅作参考） |

---

## 安全与能力边界说明

在报告安全问题前，请先了解 `GhostGal` 的设计边界：

1. **零注入与本地运行**：`GhostGal` 以普通用户权限在本地运行，不注入目标进程内存，不监听低级全局键盘钩子（`WH_KEYBOARD_LL`），不包含遥测或后台数据上报。
2. **UIPI 权限隔离**：高权限（以管理员身份运行）的目标进程受 Windows UIPI 保护，`GhostGal` 会拒绝附着而非尝试绕过权限隔离。
3. **恢复日志**：`active-session.json` 仅保存在当前用户本地 `%LOCALAPPDATA%\GhostGal\` 目录，用于崩溃后安全恢复目标窗口与音频状态，不包含凭据或敏感密钥。
4. **防录屏非安全保证**：`SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` 是 Windows 提供的显示亲和性接口，不能替代企业防泄密或隐私保护方案；在部分驱动、硬件采集或录屏场景下窗口仍可能被采集。

---

## 漏洞报告方式

如果你发现了安全漏洞（例如路径遍历、恢复日志反序列化风险、权限误判导致误操作其他进程窗口、本地文件竞态或第三方依赖高危漏洞）：

- **请勿**直接在公开 Issue 中披露可利用细节。
- 请通过 GitHub 仓库的 **Security → Report a vulnerability**（GitHub Private Vulnerability Reporting）私密提交报告，并附上：
  - 影响范围与复现步骤
  - Windows 版本、.NET 运行时版本与受影响模块
  - 可能的缓解建议或修复思路

我们会在确认问题后尽快评估并在发布修复后向你致谢。
