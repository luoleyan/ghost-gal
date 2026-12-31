# GhostGal M5 (`v0.5.0`) 验证与实测报告

- **日期**：2026-12-31
- **分支 / 基线**：`feat/m5-translation-stealth-workflow` → 已合入 `main` (`7677234`, PR #6) 并发布 [GitHub Release `v0.5.0`](https://github.com/luoleyan/ghost-gal/releases/tag/v0.5.0)
- **对应计划**：`docs/superpowers/plans/2026-12-31-m5-translation-stealth-workflow.md`
- **目标版本**：`0.5.0`（`.NET 10 LTS` / `net10.0-windows10.0.26100.0` / `SupportedOSPlatformVersion=10.0.19041.0`）

---

## 1. M5 核心交付清单

| 编号 | 交付项 | 核心落点 | 状态 |
|---|---|---|---|
| **M5-1** | **按游戏术语表（Glossary）+ 自定义 System Prompt 与无碰撞缓存隔离**（上限 200 条、注入 `OpenAI` 兼容 / `Ollama`、`CustomSystemPrompt` 上限 600 字符、长度前缀无碰撞哈希纳入 `TranslationCacheKey`、控制中心增删改与满额告警） | `ProfileModels`、`TranslationModels`、`TranslationPromptBuilder`、`ControlCenterWindow` | 已完成 & 单测覆盖 |
| **M5-2** | **翻译连接测试探针 + 主/备双源自动回退（Fallback）**（临时密钥只读覆盖层不写盘、双密钥与存储密钥全量脱敏、Provider 标签防跨源串 Key、`fbCts` 完整释放、备源结果不污染主源缓存、`ForceRetranslate` 独立泳道不取消实时翻译） | `TranslationCoordinator`、`TranslationProviderFactory`、`TranslationConnectionTester`、`AppLifecycleCoordinator` | 已完成 & 单测/E2E 覆盖 |
| **M5-3** | **伪装顶栏按钮悬停自隐与右键快捷菜单**（`Visibility.Hidden` 零抖动自隐、键盘焦点与历史抽屉展开保活、右键 `ContextMenuOpening` 行快照防虚拟化回收错位、复制原文/译文/本条、强制重译、预填术语表） | `StealthTextView`、`AppLifecycleCoordinator`、`App.xaml.cs` | 已完成 & STA 实测 |
| **M5-4** | **Layer 2 纯 C# OCR 轻量前置增强**（`HighContrast` / `AutoInvert` / `Binarize` + `40–235` 阈值、纯 `Span<byte>` 零依赖、输入不可变、stride 越界守卫与预乘 Alpha `RGB <= A` 保全、仅 `TextDisguise` 执行） | `OcrImagePreprocessor`、`AppLifecycleCoordinator`、`ControlCenterWindow` | 已完成 & 单测覆盖 |
| **M5-5** | **已保存配置档管理与无密钥 JSON 导入/导出**（`ProfileTransferHelper` 严格排除 DPAPI `secrets.bin`、单次导入上限 500 条、`ExeFileName` 路径/CRLF 清洗、导入覆盖活跃配置档后自动同步 ROI/视图） | `ProfileTransferHelper`、`ProfileModels`、`AppLifecycleCoordinator`、`ControlCenterWindow` | 已完成 & E2E 覆盖 |
| **M5-6** | **托盘三态勾选/视图切换与一键「脱敏诊断包」**（`Detached` / `AttachedActive` / `BossHidden` 精确使能、穿透锁/静音/三视图勾选、`DiagnosticBundleBuilder` 一键导出零路径零密钥报告 `.txt`） | `TrayIconService`、`DiagnosticBundleBuilder`、`App.xaml.cs`、`ControlCenterWindow` | 已完成 & E2E 覆盖 |

---

## 2. 独立审查（`M5 Independent Reviewer`）与闭环修复

独立审查共提出 **0 Critical、7 Important、12 Minor** 意见，全部 Important 项及关键 Minor 项均已修复并通过回归测试复验：

1. **`TranslationCoordinator` 悬空 `fbCts` 修复**：备源分支补齐内层 `finally` 清理 `_inFlightCts`，避免保留已 `Dispose` 的 CTS 引用。
2. **跨 Provider 并发路由/密钥防错配**：`TranslationCoordinator` 内部绑定 `(TranslationProviderId?, ITranslationBackend)` 标签对并在路由/端点变更时主动 `CancelInFlight()`，杜绝新旧后端错用 URL 与 API Key 头。
3. **`ForceRetranslate` 独立泳道**：新增 `EnqueueManualRetranslate` 独立 `_manualCts` 泳道，右键重译旧句不再取消正在进行的最新台词翻译（老板键/解绑仍统一取消）。
4. **备源下拉框对称默认重置**：`OnFallbackProviderChanged` 与主源一致支持精确默认 URL/Model 替换（含 DeepL 默认地址），并在主备相同时给出提示。
5. **导入覆盖活跃配置档 ROI 同步**：新增 `SyncActiveProfileRoiAfterExternalReplace`，`DialogueRoi` 清空时自动禁用采样并退回 `FullVisual`。
6. **`TranslationConnectionTester` 全密钥裁剪脱敏**：`transientApiKey` 先 `.Trim()` 后再参与请求与脱敏，同时附加清洗存储的 OpenAI/DeepL 密钥。
7. **`ExeFileName` 路径与控制字符清洗**：`GameProfile.Normalize()` 增加 `Path.GetFileName` 与 `SanitizeSingleLine(128)`，导入包限制最多 `500` 条。
8. **关键 Minor 加固**：`StealthTextView` `ContextMenuOpening` 行快照、`Visibility.Hidden` 消除悬停抖动、预填术语表防污染与 200 条满额告警、`OcrImagePreprocessor` stride 守卫与预乘 Alpha 钳位、术语表长度前缀无碰撞哈希、`TrayIconService` 精确状态机使能、`GhostGal.App.csproj` 版本升至 `0.5.0`。

---

## 3. 自动化构建、测试与静态红线审计

| 验证项 | 命令与实测结果 | 状态 |
|---|---|---|
| **Debug 全量构建** | `dotnet build GhostGal.sln -c Debug --disable-build-servers --no-restore -m:1` → **0 警告 / 0 错误** | PASS |
| **Release 全量构建** | `dotnet build GhostGal.sln -c Release --disable-build-servers --no-restore -m:1` → **0 警告 / 0 错误** | PASS |
| **单文件发布零警告验证** | `dotnet publish GhostGal.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true` → **0 警告 / 0 错误** | PASS |
| **Core 纯逻辑单元测试** | `GhostGal.Core.Tests` → **84 / 84 PASS**（含 9 项 M5 新测与回归测试） | PASS |
| **OCR & 翻译单元测试** | `GhostGal.OcrAndTranslate.Tests` → **20 / 20 PASS**（含 Prompt/术语表注入、无落盘探针回退、双密钥裁剪脱敏） | PASS |
| **Win32 / D3D11 / E2E 集成测试** | `GhostGal.Platform.Win32.Tests`（空闲交互桌面单独运行）→ **48 / 48 PASS**（新增浅色主题状态条高对比度随动与备源下拉框对称默认重置回归测试） | PASS |
| **全套自动化测试总计** | **152 / 152 PASS（0 失败 / 0 跳过）** | PASS |
| **静态红线审计 (`src/`)** | 零 `SendInput`/注入/Hook；`D3D11ProjectionRenderer.cs` 零 `Staging`/`CopyResource`/`Map`；`NativeOverlayWindowHost.cs` 零 `AllowsTransparency`/`CS_OWNDC`；`spikes/` 零改动；无 Anthropic 专有 SDK/OAuth | PASS |

---

## 4. Release Layer 1 性能标定（`GhostGal.TestDummy`）

- **测试环境**：Windows 11 Build `26300` (`x64`)、`.NET 10.0.16`、`Release` 构建、`GhostGal.App.exe --benchmark-hwnd` 附着 `GhostGal.TestDummy`（`ZBottomAndHideTaskbar`）。

| 指标 | M5 (`v0.5.0`) 复测实测 | 规格预算 | 判定 |
|---|---|---|---|
| **渲染后端** | `DirectComposition` | `DirectComposition` 优先 | PASS |
| **Present 成功 / 错误计数** | `92` / **`0`** | `Errors == 0` | PASS |
| **Private Working Set（均值）** | **`65.34 MB`** | `45–75 MB` | PASS |
| **Total Working Set（均值）** | `165.55 MB` | 参考观测 | 记录 |
| **Managed GC Heap（均值）** | **`5.34 MB`** | 低托管内存 | PASS |
| **稳态多核 CPU 占比** | **`1.12%`** | `< 2%` | PASS |
| **解绑后恢复日志清理** | `JournalDeletedOnDetach = true` | 清理完成 | PASS |

---

## 4.5 全流程 Fluent 视觉、动效与零开销走查（`m5-walkthrough-v2`）

通过独立实景渲染走查（25 张深/浅双主题截屏，涵盖控制中心全部 5 个页签、滚动后的 M5 术语表/配置档管理/连接测试结果卡、无按钮终端伪装等；全部 15 个视觉树审计项 **`HorizontalClipped = 0`**），一次性发现并闭环修复了以下高价值视觉与交互细节：

1. **补齐 4 类缺失隐式 Fluent 控件样式 (`GhostGalStyles.xaml`)**：新增暗浅自适应圆角 **`ComboBox` / `ComboBoxItem`**（彻底消除深色 Mica 中 `CmbFallbackProvider` 的 Win7 亮白框）、**`ContextMenu` / `MenuItem` / `Separator`**（保持 `StealthTextView` 右键菜单与终端/代码伪装皮肤完全融为一体）、**`ToolTip`**（消除悬停亮白直角提示框），并复用 `GhostCandidateItemStyle` 升级 `SavedProfilesList`（左指示条 + 徽章胶囊 + 空态提示）。
2. **零常驻 CPU 交互动效与光影升级 (`FluentAmbientBackdrop`、`ControlCenterWindow`、`StealthTextView`)**：
   - 新增第三层 GPU `BitmapCache` 中心折射极光晕（仅切页与光标移动时 `Nudge` 微移，纯 WPF 空载 CPU **`0.048%`**）。
   - 控制中心新增 **5-Tab 滑动强调色指示条（`TabIndicatorPill`）**（`CubicEase` 一次性动画内收对齐选中 Tab）、头部实时附着状态圆点（`HeaderStatusDot`）与底部圆角状态胶囊（`FooterToastBar`）。
   - `StealthTextView` 悬停按钮升级为 **140ms 平滑淡入淡出**（保留 `Visibility.Hidden` 零抖动与键盘焦点保活），`TestResultBanner` 升级为带 `PlaySlideFadeIn` 与 `SetResourceReference` 的语义色卡片（深浅主题切换实时保对比度）。
3. **截屏实测微调闭环**：修复 `TxtDiagLogs` 与 `TxtCustomSystemPrompt` 顶部对齐（消除居中空白）、`TxtContextWindowValue` 与滑块轴线居中对齐、术语表输入框水印占位提示（`原文术语（如 銀花）` / `固定译名（如 银花）`），以及 `TabIndicatorPill` 内收宽高避免贴压圆角边线。

## 4.6 全流程样式、布局、交互、功能与性能验收走查（`m5-walkthrough-v3`）

对全部 25 张深/浅双主题实景截屏及所有 `src/GhostGal.App/Views/*.cs` 画刷赋值完成逐项复核，抓出并一次性闭环修复以下 **5 处隐性体验缺陷**：

1. **跨主题动态画刷随动修复（消除浅色模式状态栏“隐形灰字”）**：
   - `StealthTextView.SetStatusBanner`、`ControlCenterWindow`（`HeaderStatusDot` / `TestResultBanner` / `TxtTranslationTestResult`）、`OverlayChromeControl`（`StatusDot`）及 `TargetPickerWindow`（`SearchBarBorder`）全部由静态 `Resources[...]` 局部赋值改为 `SetResourceReference`，切深↔浅色即时重绘高对比度文字与状态色（复验 `10-stealth-ide-drawer-light.png` 底部状态栏清晰锐利，并固化至 E2E 亮度断言 `< 0.35`）。
2. **`TargetPickerWindow` 策略卡排版均衡化**：将 `ZBottom 置底隐身` 描述文案收紧为 `默认推荐 · 隐藏任务栏，不易停帧`，消除「帧」单字孤行，深浅主题下三张策略卡均呈工整 2 行。
3. **最终验收基准实测（均在 `0` 警告 `0` 错误下实测）**：
   - **纯 WPF 空载 CPU（控制中心静止 2s）**：**`0.000%`**（零常驻轮询）。
   - **标准 Release Layer 1 标定**：`DirectComposition`，`92` 帧 `0` 错误，PWS **`63.64 MB`**、稳态 CPU **`0.58%`**、GC Heap `5.09 MB`、`JournalDeletedOnDetach = true`。
   - **框架依赖单文件 (`v0.5.0`) 空白目录冒烟**：体积 **`41.47 MB`** (`43,484,426 B`)，`93` 帧 `0` 错误，PWS **`64.12 MB`**、稳态 CPU **`0.54%`**、GC Heap `5.05 MB`、`JournalDeletedOnDetach = true`。
   - **Layer 2 `TextDisguise` 静置 2.5s 额外 OCR 触发**：**`0`**（`OnnxLoaded = false`）。
   - **全视觉树水平裁切审计**：15 组审计视图 **`HorizontalClipped = 0`**。

---

## 5. 诚实边界与未执行项（`NotExecuted`）

1. **真实商业 Galgame 字幕预处理效果对比**：`HighContrast` / `AutoInvert` / `Binarize` 的数学与边界行为已通过单元测试验证，但真实商业作品半透明花体对话框下的 OCR 召回率提升幅值需由用户实机切换对比观察。
2. **真实公网 / 本地 Ollama 端到端连接测试与备源回退**：连接测试探针与主备回退均通过受控 `HttpMessageHandler` 完整验证，未连接真实付费公网 API 或本地 Ollama 守护进程。

---

## 6. `v0.5.0` 正式 Release 产物与空白目录实测核验

基于 `main`（`7677234`）经 `scripts/publish-release.ps1 -Version 0.5.0` 构建，全过程 **0 警告、0 错误**；两份单文件 `.exe` 均复制至独立空白目录附着 `GhostGal.TestDummy` 实测通过：

| 发布产物 | 体积 | SHA-256 | 空白目录实测 PWS / 稳态 CPU / GC Heap / 错误 |
|---|---|---|---|
| `GhostGal-v0.5.0-win-x64-standalone.exe` | `84.35 MB` (`88,446,607 B`) | `fb6cd87939536f79dec54f69cc0934e4eb828f8b7ceac31bdebb5b85705e1516` | `127.81 MB` / **`0.64%`** / `5.02 MB` / `0` (`92` 帧) |
| `GhostGal-v0.5.0-win-x64-standalone.zip` | `78.54 MB` (`82,351,945 B`) | `08e29d207f9e6e550619779a627d211e46eaa034966ac9f483643708e8e9f8ef` | 便携包（含 `GhostGal.exe`、`LICENSE`、`README.md`） |
| `GhostGal-v0.5.0-win-x64-framework-dependent.exe` | `41.47 MB` (`43,484,426 B`) | `dcafc11793a8858310c4d43bd1a4857d2709da8a8db2228372c3d1771e7c4d87` | **`59.12 MB`** / **`0.51%`** / `4.98 MB` / `0` (`93` 帧) |
| `SHA256SUMS.txt` | `327 B` | — | 已随 Release `v0.5.0` 上架 |
