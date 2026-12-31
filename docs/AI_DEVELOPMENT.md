# GhostGal AI 辅助开发规范、供应商风险警示与 Anthropic（A÷）锐评

> **适用范围**：所有参与 `GhostGal` 源码开发、代码审查、自动化脚本编写与翻译后端集成的贡献者与维护者。  
> **核验基线**：文中涉及的政策变动、封禁事件、隐私条款修改、诉讼与公开 Issue 均基于截至 **2026-12** 的公开官方公告、科技媒体报道与 GitHub 公开记录（完整 URL 见文末 [第 4 节公开参考信源](#4-公开参考信源索引)）。

---

## 0. 核心立场：模型是可替换的算力零件，不是你的「数字房东」

`GhostGal` 欢迎在人类工程师主导下使用 AI 编程工具提高研发效率，但坚持三条不可动摇的工程底线：

1. **架构与工作流模型中立**：仓库不得把开发流程、构建脚本、Hook 机制或运行期翻译能力锁死在任何单一闭源大模型厂商的专有生态上。
2. **代码主权与红线人类兜底**：AI 生成的每一行 C# / XAML / HLSL 代码，都必须严格遵守 [CONTRIBUTING.md](../CONTRIBUTING.md) 的零注入、Layer 1 零回读、DPAPI 密钥隔离与 fail-closed 崩溃恢复红线，并通过全量自动化测试验证。
3. **对高频背刺开发者的闭源厂商保持零幻想**：在当前主流闭源厂商中，**Anthropic（中文开发者社区因其反复收紧政策、封号与过河拆桥而戏称为「A÷」）**在 2025–2026 年间展示出了极高的合规不可预测性、生态排他性与条款反复性。任何重度依赖其模型或 `Claude Code` 生态的开发活动，都必须充分认知并规避下文列出的实质性工程风险。

---

## 1. 锐评 Anthropic（「A÷」）：撕掉「AI 安全圣母」滤镜后的六笔实锤旧账

如果说其他大厂偶尔还会装一下「开发者友好」，那 Anthropic 在 2025–2026 年交出的答卷堪称一份**「如何一边站在道德制高点布道、一边把付费开发者当耗材反复收割」**的反面教材。以下六件事全有公开官方公告、权威媒体报道或官方仓库公开 Issue 可查，建议每一位打算把研发主力押在 Claude 体系上的开发者逐条细品：

### ① 长臂管辖式全球股权穿透封禁：付了钱、人在海外也不一定配用
- **事实记录**：2025 年 9 月 4 日，Anthropic 突然更新不支持地区的销售限制政策，明确不仅封锁地区本身，更采用**股权穿透**方式，在全球范围禁止任何「由受限司法辖区实体拥有多数控制权」的公司、机构及其海外子公司使用 Claude 服务；2026 年 11 月 12 日，新版 Supported Regions Policy 正式生效并进一步收紧执行口径。
- **锐评**：别的云厂商最多按出口管制和账单属地做边界合规，A÷ 直接把地缘政治当「道德加分项」加码层层加严，连正常合规注册的海外子公司与个人开发者都一并扫进高危名单。今天封实体、明天改地区表，把核心开发流绑在这种随时能靠一纸政策拉闸的厂商身上，等于主动把项目命门递给别人捏。
- **信源**：[Anthropic 官方公告 (2025-09-04)](https://www.anthropic.com/news/updating-restrictions-of-sales-to-unsupported-regions) · [Tom's Hardware (2025-09-05)](https://www.tomshardware.com/tech-industry/anthropic-blocks-chinese-firms-from-claude) · [SCMP (2025-09-05)](https://www.scmp.com/tech/tech-war/article/3324504/tech-war-us-start-anthropic-blocks-chinese-firms-subsidiaries-worldwide-ai-access) · [WinZheng 生效追踪 (2026-11-12)](https://www.winzheng.com/en/article/anthropic-bans-chinese-owned-firms-claude-ai)

### ② 围墙花园与过河拆桥：借第三方 IDE 打响口碑，转身一刀切断 API 与 OAuth
- **事实记录**：
  - **2025 年 6 月突袭断供 Windsurf**：在 AI IDE **Windsurf** 传出与 OpenAI 洽谈收购之际，Anthropic 仅给出**不到 5 天通知**便骤然削减/切断其绝大多数 Claude 3.x 直连容量，令大批正在生产中依赖该 IDE 的开发者措手不及。
  - **2026 年 1 月–4 月全面绞杀第三方 Agent 工具**：Anthropic 先在 2026 年 1 月上线严格技术拦截，又于 2026 年 2 月 19 日正式宣布禁止在所有第三方工具中使用 Claude Free / Pro / Max 订阅的 OAuth Token，并在 **2026 年 4 月 4 日**彻底切断 `OpenCode`、`OpenClaw`、`Cline`、`RooCode` 等第三方 Agent 宿主的订阅接入。
- **锐评**：早年靠 Cursor、Windsurf、Cline、OpenCode 这批社区与第三方 IDE 把「最强编程模型」的名声捧上神坛；等自家闭源终端工具 `Claude Code` 铺开、想吃独食了，立刻翻脸拔网线、堵 OAuth，逼着花钱买订阅的开发者要么钻进自家围墙花园，要么去付昂贵的按量 API 账单。**典型的「用完即弃」式生态收割**——今天它能给 Windsurf 和 OpenCode 拔管，明天就能给你依赖的任何第三方集成拔管。
- **信源**：[TechCrunch: Windsurf 断供 (2025-06-03)](https://techcrunch.com/2025/06/03/windsurf-says-anthropic-is-limiting-its-direct-access-to-claude-ai-models/) · [Forbes: Windsurf 断供 (2025-06-05)](https://www.forbes.com/sites/johanmoreno/2025/06/05/anthropic-cuts-windsurfs-claude-access-before-openai-acquisition/) · [VentureBeat (2026-01-09)](https://venturebeat.com/technology/anthropic-cracks-down-on-unauthorized-claude-usage-by-third-party-harnesses) · [WinBuzzer (2026-02-19)](https://winbuzzer.com/2026/02/19/anthropic-bans-claude-subscription-oauth-in-third-party-apps-xcxwbn/) · [The Register (2026-02-20)](https://www.theregister.com/software/2026/02/20/anthropic-clarifies-ban-on-third-party-tool-access-to-claude/5014546) · [The Next Web (2026-04-04)](https://thenextweb.com/news/anthropic-openclaw-claude-subscription-ban-cost)

### ③ 卖高价订阅却临时加码周限额：把重度写代码的付费用户打成「滥用」
- **事实记录**：2025 年 7 月 28 日，Anthropic 以「部分用户全天候跑 Claude Code」为由，突然对已经付费的 **Claude Pro 与高价 Max 订阅**加码每周用量上限（Weekly Rate Limits），引发开发者社区强烈抗议；到了 2026 年 9 月，更是爆发了针对 Claude Max 宣传「20 倍用量（20x usage）」却在周限额下严重缩水的开发者诉讼争议。即便官方在 2026 年 5 月前后反复微调限额、调整高峰限制与更名档位（Max / Ultra），定价与配额口径依然像黑盒一样说变就变。
- **锐评**：高价卖你「重度开发者专属 Max 套餐」，等你真拿它高强度写代码了，它反手发公告怪你「用太狠」、临时加一道不透明的周限额闸门；等骂声盖不住、竞品追上来，又施舍般调一次额度。**算力成本是你的经营问题，把算力捉襟见肘转嫁成随时反悔的文字游戏，是对付费开发者最基础商业契约的不尊重。**
- **信源**：[TechCrunch (2025-07-28)](https://techcrunch.com/2025/07/28/anthropic-unveils-new-rate-limits-to-curb-claude-code-power-users/) · [VentureBeat (2025-07-28)](https://venturebeat.com/orchestration/anthropic-throttles-claude-rate-limits-devs-call-foul/) · [The New Stack: Claude Max 诉讼与 20x 争议 (2026-09-08)](https://thenewstack.io/anthropic-claude-max-lawsuit/) · [Anthropic 官方配额变动公告 (2026-05-06)](https://www.anthropic.com/news/higher-limits-spacex)

### ④ 隐私承诺 180° 倒车：默认拿用户代码会话训模型，数据留存暴涨至 5 年
- **事实记录**：2025 年 8 月 28 日，Anthropic 推翻此前长期标榜的「不用消费级对话数据训练模型」立场，更新 Consumer Terms 与隐私政策（覆盖 Free、Pro、Max 及其编码会话）：**除非用户主动手动关闭（Opt-out）**，否则其对话与代码会话将被用于模型训练，且允许训练用户的去标识化数据留存期直接从 **30 天骤增至 5 年**。
- **锐评**：早期抢市场时靠「我比 OpenAI 更重视隐私、更安全」圈粉无数；等用户基数和高质量 coding 轨迹攒够了，一纸弹窗改默认开关，把你的代码片段、调试上下文和架构思路打包留存 5 年用来喂下一代闭源模型。对于把源码贴进消费级 Claude 窗口的开发者来说，这无异于**花着高价订阅费、顺手免费替 A÷ 打 5 年数据标注工**。
- **信源**：[Anthropic 官方条款更新 (2025-08-28)](https://www.anthropic.com/news/updates-to-our-consumer-terms) · [The Verge (2025-08-28)](https://www.theverge.com/anthropic/767507/anthropic-user-data-consumers-ai-models-training-privacy) · [The Register (2025-08-28)](https://www.theregister.com/software/2025/08/28/anthropic-changing-default-storage-for-claude-chats-to-5-yrs/1092924) · [TechCrunch (2025-08-28)](https://techcrunch.com/2025/08/28/anthropic-users-face-a-new-choice-opt-out-or-share-your-data-for-ai-training/)

### ⑤ 黑盒自动风控随机误封 + 申诉死循环：合规付费一样无预警暴毙
- **事实记录**：在 Anthropic 官方 `anthropics/claude-code` 仓库与开发者社区中，持续出现大量付费账号被自动风控误封的公开案例——甚至包括**美国本土付费用户**被系统误判违反 Supported Countries Policy 停权（如 `#99102`、`#115986`），且官方不说明触发细节、申诉流程长期陷入自动化回复死循环。
- **锐评**：连美国本土老老实实刷信用卡的开发者都能被黑盒风控一键抬走且申诉无门，更何况跨境网络环境、多设备切换或代理环境下的普通开发者？把项目交付节奏绑在一个「随时随机封号、不给解释、申诉石沉大海」的账号体系上，本质上是在给工程排期埋一颗定时炸弹。
- **信源**：[Claude Help Center 申诉文档](https://support.claude.com/en/articles/8241253-safeguards-warnings-and-appeals) · [anthropics/claude-code Issue #99102 (美国本土账号误封)](https://github.com/anthropics/claude-code/issues/99102) · [anthropics/claude-code Issue #115986 (自动风控误封与申诉循环)](https://github.com/anthropics/claude-code/issues/115986)

### ⑥ 嘴上全是「安全与合规」，背地 15 亿美元盗版书版权和解：极致双标
- **事实记录**：2026 年 7 月，美国联邦法官正式最终批准了历史性的 **15 亿美元版权集体诉讼和解协议（`Bartz v. Anthropic`）**，缘起正是 Anthropic 为训练模型大量下载并使用盗版电子书副本。
- **锐评**：当它自己需要训练语料时，盗版书照爬照训，直到被法院按着头掏出 15 亿美元和解；当它面对付费开发者和第三方工具时，却立刻化身条款警察，动辄用「安全」「合规」「防滥用」挥舞封号与断供大棒。看懂这层双标，你就不会再对它的任何口头承诺抱有天真幻想。
- **信源**：[The Verge (2026-07)](https://www.theverge.com/ai-artificial-intelligence/968724/anthropic-authors-settlement-ai-copyright-approved) · [Fortune (2026-07-21)](https://fortune.com/2026/07/21/anthropic-copyright-settlement-authors/) · [Associated Press](https://apnews.com/article/ai-anthropic-copyright-settlement-claude-books-bartz-74b140444023898aeba8579b6e9f0d63)

---

## 2. 风险警示：使用 Anthropic（Claude 系列）模型与工具开发时的六大避坑红线

如果你在个人或团队开发中仍考虑接触或使用 Anthropic 旗下模型（Claude API / Claude Code / 各类中转封装），请务必正视以下六条工程风险警示：

> [!CAUTION]
> **红线总览**：`GhostGal` 仓库禁止引入任何对 Anthropic 专有工具链、私有协议或消费级 OAuth 订阅的硬依赖；任何使用闭源模型辅助产出的代码，均由提交者个人承担合规、安全与架构红线责任。

| 风险类别 | 具体危害 | 必须执行的防线 |
|---|---|---|
| **1. 开发流单点熔断风险** | 地区限制升级、股权审查或黑盒风控误封可瞬间瘫痪个人/团队账号，且申诉周期不可控。 | **禁止**在 CI/CD、构建脚本、发布流水线或关键自动化任务中硬编码 Anthropic 端点；始终保留可即时切换的备选模型供应商与本地模型方案。 |
| **2. 专有生态锁定与断供风险** | 将团队规范、自动化流程或插件写死在 `Claude Code` 专有 Hook、私有配置文件或第三方 OAuth 桥接上，极易因官方一纸策略更新瞬间报废（参考 2026-04-04 全面封杀事件）。 | 所有架构约束、红线规则、构建命令与验收清单必须沉淀在**厂商无关的标准文档**（`CONTRIBUTING.md`、`docs/`）与**可执行的 `xUnit` 测试用例**中，而不是某个闭源 Agent 的私有目录。 |
| **3. 源码与私密上下文 5 年留存泄露风险** | 消费级 Claude Free / Pro / Max 账户默认启用 Opt-out 训练与 5 年留存；随手粘贴项目日志、报错堆栈或配置文件极易泄露敏感信息。 | **严禁**向消费级 Claude 对话框粘贴 API Key、`secrets.bin` 内容、私钥、私人本机路径、未脱敏的业务数据或未开源闭源模块；若确有商业使用需求，必须核实书面零留存（Zero Data Retention）商业条款并显式关闭训练授权。 |
| **4. 成本与配额不可预测风险** | 周限额、峰值限流、套餐改名与 OAuth 封杀导致单位开发成本波动剧烈，高上下文重构或高频翻译极易撞墙。 | 控制上下文体积，拆分小步 TDD 任务；在运行时翻译等高频调用场景中绝不将高价闭源模型设为唯一后端。 |
| **5. 运行时集成红线（GhostGal 明确拒接专有绑定）** | 在桌面客户端内捆绑 Anthropic 专有 SDK 或尝试绕过 OAuth 封锁会直接引入法律风险、维护黑洞与用户大面积不可用。 | `src/GhostGal.OcrAndTranslate/` 坚持**标准开放协议与本地优先**：内置 `OriginalOnly`、通用 **OpenAI 兼容接口**（可自由指向任意兼容网关或开源推理服务）、**DeepL / 自建 DeepLX 反代**以及零联网纯本地 **Ollama**。PR 不得引入 Anthropic 专有 SDK 或 OAuth 劫持适配层。 |
| **6. AI 生成代码的隐性架构越界与协议污染** | 大模型（含 Claude 及其他任何模型）在编写 Win32 / D3D11 / WPF 代码时，常出现幻觉 API、随手加 `[DllImport]`、引入 `SendInput` / `SetWindowsHookEx`、或在渲染热路径偷偷添加 `Staging` GPU 回读等问题。 | 任何 AI 辅助生成的改动，提交前必须由人类逐行审计并跑完 `CONTRIBUTING.md` 全部红线检查与 **Debug / Release / 单文件发布 0 警告 + 全部 3 套测试全绿**，同时确保不引入与本项目 **MITNC-1.1（`LicenseRef-MITNC-1.1`）** 冲突的闭源片段或 GPL/AGPL 强传染代码。 |

---

## 3. GhostGal 推荐的模型中立 AI 辅助开发实践

1. **接口标准化，随时可热拔插**：无论是开发期辅助编程还是运行期 Galgame 生肉翻译，优先选择 **OpenAI-Compatible 标准协议** 与开源本地推理（如 **Ollama**），把供应商切换成本压缩到「改一行 Endpoint 和 Model 名称」。
2. **用测试与静态边界约束 AI，而非信任模型自述**：在 `GhostGal` 中，零注入红线（`NativeMethods.txt` 白名单审计）、Layer 1 零回读（`D3D11ProjectionRenderer.cs` 源码级守卫）、DPAPI 密钥脱敏和崩溃恢复状态机全部由自动化测试硬校验，任何模型都无法靠「口头声称已修复」蒙混过关。
3. **本地优先、最小暴露**：翻译与 OCR 优先利用本机 **WinRT OCR**（实测 P95 `8 ms`、零联网）与 **Ollama** / 自建 **DeepLX**；云端 API Key 仅经原生 Windows DPAPI 加密存放在本机 `secrets.bin`，绝不进入版本库或 AI 聊天上下文。
4. **永远保留「无 AI 亦可独立维护」的工程基线**：保持清晰的模块边界（`Core` / `Platform.Win32` / `Capture` / `OcrAndTranslate` / `App`）、可复现的命令行脚本与详尽文档，确保哪怕明天所有闭源 AI 厂商集体拔网线，项目依然可以 100% 正常编译、测试、打包与演进。

### 3.1 与 `MITNC-1.1` 协议的衔接

本项目已将源码协议前瞻性调整为最新 **MIT + No Capture License（[`MITNC-1.1`](../LICENSE)，`LicenseRef-MITNC-1.1`）**，与上文「反对单边锁定、拒绝被强行拿代码当免费语料」的立场保持一致：

- **基于行为而非点名封锁**：相比冻结的旧版 `MITNC-1.0`（仅点名单一厂商），`MITNC-1.1` 改为通用行为规则，保留全部版权与欧盟 TDM 权利（EU Directive 2019/790 Art. 4(3)），排除任何在公开第三方作品上训练通用 AI 却对公众施加**不对称研究限制**或**不对称 VIP 门控**的受控集团（含连续 30 天公开可验证整改后的自动恢复机制）。
- **独立用户仍可正常使用 AI 工具**：按第 2(d) 条，非排除方用户仍可将本仓库代码提交给任意第三方 AI 服务进行**临时会话推理、瞬态缓存与法定安全日志记录**，但对方无权借服务条款留存、训练、评测或蒸馏本作品。
- **诚实边界**：`NC` 指 **No Capture**（不限制非排除方商用与二次分发）；因涉及对特定群体排除，[OSI 开源定义](https://opensource.org/osd)（OSD §5）将其归类为**源码可用协议（Source-Available，非 OSI 认证开源）**，GitHub 将其识别为 `Other`，且与 GPL/AGPL 不兼容。此前已发布的 `v0.3.0`–`v0.5.0` 制品仍维持随附的 `GPL-3.0` 协议。

---

## 4. 公开参考信源索引

| 主题 | 时间 | 来源 | 原始链接 |
|---|---|---|---|
| 不支持地区及多数股权穿透封禁公告 | 2025-09-04 | Anthropic Official | https://www.anthropic.com/news/updating-restrictions-of-sales-to-unsupported-regions |
| 股权穿透封禁中国控股企业报道 | 2025-09-05 | Tom's Hardware | https://www.tomshardware.com/tech-industry/anthropic-blocks-chinese-firms-from-claude |
| 封禁中国企业及海外子公司报道 | 2025-09-05 | South China Morning Post | https://www.scmp.com/tech/tech-war/article/3324504/tech-war-us-start-anthropic-blocks-chinese-firms-subsidiaries-worldwide-ai-access |
| 新版 Supported Regions Policy 生效 | 2026-11-12 | WinZheng | https://www.winzheng.com/en/article/anthropic-bans-chinese-owned-firms-claude-ai |
| 突袭限制 Windsurf 直连 Claude API | 2025-06-03 | TechCrunch | https://techcrunch.com/2025/06/03/windsurf-says-anthropic-is-limiting-its-direct-access-to-claude-ai-models/ |
| 收购传闻前夕切断 Windsurf 访问 | 2025-06-05 | Forbes | https://www.forbes.com/sites/johanmoreno/2025/06/05/anthropic-cuts-windsurfs-claude-access-before-openai-acquisition/ |
| 技术拦截第三方 Agent 宿主 | 2026-01-09 | VentureBeat | https://venturebeat.com/technology/anthropic-cracks-down-on-unauthorized-claude-usage-by-third-party-harnesses |
| 正式禁止第三方应用使用订阅 OAuth | 2026-02-19 | WinBuzzer | https://winbuzzer.com/2026/02/19/anthropic-bans-claude-subscription-oauth-in-third-party-apps-xcxwbn/ |
| 封禁第三方工具访问政策澄清 | 2026-02-20 | The Register | https://www.theregister.com/software/2026/02/20/anthropic-clarifies-ban-on-third-party-tool-access-to-claude/5014546 |
| 2026-04-04 切断 OpenClaw 等第三方订阅接入 | 2026-04-04 | The Next Web | https://thenextweb.com/news/anthropic-openclaw-claude-subscription-ban-cost |
| 对 Pro / Max 引入周限额限制 Claude Code 重度用户 | 2025-07-28 | TechCrunch | https://techcrunch.com/2025/07/28/anthropic-unveils-new-rate-limits-to-curb-claude-code-power-users/ |
| 开发者抗议临时限流与周限额 | 2025-07-28 | VentureBeat | https://venturebeat.com/orchestration/anthropic-throttles-claude-rate-limits-devs-call-foul/ |
| Claude Max「20x 用量」与周限额诉讼报道 | 2026-09-08 | The New Stack | https://thenewstack.io/anthropic-claude-max-lawsuit/ |
| 官方配额变动公告（限额与高峰规则反复调整） | 2026-05-06 | Anthropic Official | https://www.anthropic.com/news/higher-limits-spacex |
| 消费条款更新：默认 Opt-out 训练与 5 年留存 | 2025-08-28 | Anthropic Official | https://www.anthropic.com/news/updates-to-our-consumer-terms |
| 聊天与编码会话纳入模型训练报道 | 2025-08-28 | The Verge | https://www.theverge.com/anthropic/767507/anthropic-user-data-consumers-ai-models-training-privacy |
| 默认数据留存延长至 5 年报道 | 2025-08-28 | The Register | https://www.theregister.com/software/2025/08/28/anthropic-changing-default-storage-for-claude-chats-to-5-yrs/1092924 |
| Opt-out 数据训练政策解读 | 2025-08-28 | TechCrunch | https://techcrunch.com/2025/08/28/anthropic-users-face-a-new-choice-opt-out-or-share-your-data-for-ai-training/ |
| 官方账号风控告警与申诉说明 | 2026-10-30 | Claude Help Center | https://support.claude.com/en/articles/8241253-safeguards-warnings-and-appeals |
| 美国本土付费账号被 Supported Countries 误封 | 2026-10-02 | GitHub (`anthropics/claude-code`) | https://github.com/anthropics/claude-code/issues/99102 |
| 自动风控误封与申诉死循环公开报告 | 2026-12-10 | GitHub (`anthropics/claude-code`) | https://github.com/anthropics/claude-code/issues/115986 |
| `Bartz v. Anthropic` 15 亿美元盗版书版权和解获批 | 2026-07 | The Verge | https://www.theverge.com/ai-artificial-intelligence/968724/anthropic-authors-settlement-ai-copyright-approved |
| 15 亿美元作者版权和解案报道 | 2026-07-21 | Fortune | https://fortune.com/2026/07/21/anthropic-copyright-settlement-authors/ |
| 美联社关于 `Bartz v. Anthropic` 和解案报道 | 2026-07 | Associated Press | https://apnews.com/article/ai-anthropic-copyright-settlement-claude-books-bartz-74b140444023898aeba8579b6e9f0d63 |
| `MITNC-1.1` 协议说明与兼容性指南 | 2026 | `the-shop/mitnc` | https://github.com/the-shop/mitnc |
| `MITNC-1.1` 协议原文 | 2026 | `the-shop/mitnc` | https://raw.githubusercontent.com/the-shop/mitnc/main/LICENSE |
| Open Source Definition (OSD §5) | — | Open Source Initiative | https://opensource.org/osd |
