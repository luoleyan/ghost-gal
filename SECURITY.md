# 安全策略（Security Policy）

## 支持的版本

| 版本 / 分支 | 安全修复支持 |
|---|---|
| `v0.6.x` / `main`（M1–M6 与 `MITNC-1.1` 单文件发布） | 支持 |
| `v0.5.0` / `v0.4.0` / `v0.3.0` / `0.1.0-m1` | 历史里程碑（请升级至 `v0.6.0`） |
| `spikes/`（Phase 0 历史原型归档） | 不维护（仅作参考） |

---

## 安全与能力边界说明

在报告安全问题前，请先了解 `GhostGal` 的设计边界：

1. **零注入与本地运行**：`GhostGal` 以普通用户权限在本地运行，不注入目标进程内存，不监听低级全局键盘钩子（`WH_KEYBOARD_LL`），不包含遥测或后台数据上报。
2. **UIPI 权限隔离**：高权限（以管理员身份运行）的目标进程受 Windows UIPI 保护，`GhostGal` 会拒绝附着而非尝试绕过权限隔离。
3. **恢复日志、持久化缓存与加密密钥存储**：
   - `active-session.json`、`profiles.json` 与 `settings.json` 仅保存在当前用户本地 `%LOCALAPPDATA%\GhostGal\` 目录，均不包含任何明文 API 密钥。
   - 按游戏持久化译文缓存单独存放在 `%LOCALAPPDATA%\GhostGal\cache\<safeKey>.json`（仅存 SHA-256 缓存键与译文文本，零 API 密钥、零本机路径、强制防路径穿越文件名校验、原子替换写入并在损坏时 `.corrupt.*` 自动备份，异常提示自动脱敏）。
   - 用户配置的 OpenAI / DeepL API Key 单独经原生 Windows DPAPI（`CryptProtectData`，`CurrentUser` 作用域）加密保存至 `%LOCALAPPDATA%\GhostGal\secrets.bin`（损坏时自动单次留存 `.corrupt.<timestamp>` 取证副本并告警，防瞬时 I/O 错写覆盖），并在 HTTP 错误与诊断日志中自动脱敏。
4. **最小化出站网络行为**：`GhostGal` 不含任何遥测或静默联网行为；仅当用户在控制中心主动配置云端/反代翻译后端（OpenAI 兼容 / DeepL / 自建 DeepLX / Ollama）或主动点击 ONNX PP-OCR 模型镜像下载时发起明确请求（严格校验 HTTP/HTTPS 协议）。
5. **防录屏非安全保证**：`SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` 是 Windows 提供的显示亲和性接口，不能替代企业防泄密或隐私保护方案；在部分驱动、硬件采集或录屏场景下窗口仍可能被采集。
6. **AI 辅助开发数据与供应商风险卫生**：禁止在 AI 辅助开发对话（尤其是存在默认 Opt-out 训练与 5 年留存条款的消费级服务，详见 [docs/AI_DEVELOPMENT.md](./docs/AI_DEVELOPMENT.md)）中粘贴 `secrets.bin`、API Key、用户私有路径或未脱敏敏感日志。

---

## 漏洞报告方式

如果你发现了安全漏洞（例如路径遍历、恢复日志反序列化风险、权限误判导致误操作其他进程窗口、本地文件竞态或第三方依赖高危漏洞）：

- **请勿**直接在公开 Issue 中披露可利用细节。
- 请通过 GitHub 仓库的 **Security → Report a vulnerability**（GitHub Private Vulnerability Reporting）私密提交报告，并附上：
  - 影响范围与复现步骤
  - Windows 版本、.NET 运行时版本与受影响模块
  - 可能的缓解建议或修复思路

我们会在确认问题后尽快评估并在发布修复后向你致谢。
