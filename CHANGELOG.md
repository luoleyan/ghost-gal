# Changelog

All notable changes to `GhostGal` will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.6.0] - 2027-01-02

### Added
- **M6 (`v0.6.0`) 沉浸降噪、持久化译文缓存、智能快连与全流程视觉走查打磨 (`89f7b2d`, PR #7)**：
  - **按游戏独立 WASAPI 音量调节 + 预写崩溃恢复 (`M6-1`)**：`WasapiProcessAudioController.TrySetProcessVolume` 精确按目标 PID 调节独立音量（`0%–100%`），配合 `RecoveryJournal` 新增 `MutationKey.AudioVolume` 与 `OriginalAudioVolume` 执行 fail-closed `Intent → Applied → Restored` 预写落盘，老板键静音/恢复不覆盖预设音量，解绑或崩溃重启自动还原；托盘新增音量预设子菜单，控制中心支持实时滑块（未设音量时锚定实时 WASAPI 音量防误拉高）与一键恢复。
  - **零回读 GPU 亮度压暗 + 等向 9-Tap 隐私柔焦 (`M6-2`)**：在 `CropBlit.hlsl` 扩展 `FilterParams` 与 `SourceMetrics (1/srcW, 1/srcH)`，提供亮度压暗（`0%–75%`）与 16:9 等向 9-Tap 高斯隐私柔焦（`0%–100%`），严格零 `Staging` / 零 CPU 回读。
  - **按游戏持久化 LRU 译文缓存 (`M6-3`)**：新增 `PersistentTranslationCacheStore`（`%LOCALAPPDATA%\GhostGal\cache\<safeKey>.json`，2,000 条上限、原子替换、防路径穿越、`.corrupt.*` 自动备份、脱敏告警、零密钥/零本机路径），2s 防抖落盘并具备串行 I/O 世代锁防止并发覆盖与失败丢脏，读档/重开 0ms 秒出译文；脱敏诊断包同步纳入目标音量与缓存统计。
  - **智能选窗器、只读引擎启发式与一键重连 (`M6-4`)**：`TargetPickerWindow` 按「上次游玩 > 已配置 > 可附着 > UIPI 受限」智能置顶并展示引擎徽章；新增严格只读的 `EngineHeuristicDetector`（含真机验证的 `CatSystem2` / `CoreSystem2` 预设，排除 `#32770` 弹窗且不误判 `cs2.exe`）；选窗器横幅与托盘菜单支持「一键重连上次游戏」，受 `HasUnresolvedJournal()` 与 UIPI 严格门禁保护。
  - **第 4 套办公伪装皮肤 (`SpreadsheetLog`)、角色名语义色与 Markdown 导出 (`M6-5`)**：新增 `ops-metrics-2027.xlsx` 监控数据表皮肤（`SharedSizeGroup` 垂直列齐与直边网格线）、WCAG 对比度校验的确定性角色名着色（`SpeakerColorPalette`）、快捷切肤按钮与全局热键 `CycleDisguiseSkin`（`Ctrl+Alt+K`），以及历史抽屉 `.md` Markdown 表格导出（正确先转义 `\` 再转义 `|`）。
  - **静止画面 WGC 即时刷新、手动强制重扫与 OCR 噪声过滤 (`M6-6`)**：新增 `WgcCaptureSession.RequestFreshFrame()`（锁内重建 `FramePool` + `GraphicsCaptureSession` 并配 `_poolGeneration` 守卫，解决 Windows 11 DWM 100% 静止画面零脏区不出帧问题）、`ForceOcrRescan` 按钮与热键（`Ctrl+Alt+O`）及每游戏字面量 OCR 噪声过滤（内置翻页符/图标清理 + 最多 50 条自定义剔除词，零正则 ReDoS）。
  - **独立 Pro 整分支审查闭环 + 150% DPI 全流程视觉/布局/交互/性能走查**：以 RED→GREEN TDD 修复审查发现的 1 项 Critical（`Dispose()` 计时器释放顺序与竞态）与 9 项 Important；通过 150% DPI 明暗双主题真实渲染截图排查并修复 11 项细节（长标题 `...` 省略无硬切、选中 Tab 胶囊防右边框裁切、滚动条呼吸间距、`CacheStatsChanged` 轻量局部刷新、解除老板键 WGC 去重、动态热键 Tooltip、跨游戏草稿隔离与托盘阻断文案）。
  - **全量验证、实机遥测与 GitHub Release `v0.6.0` 发布**：Debug / Release / `win-x64` 单文件发布均为 **`0` 警告、`0` 错误**；自动化测试 **`188 / 188` PASS**（Core `99/99`、OCR/Trans `20/20`、Win32/E2E `69/69`）；空白目录单文件实测 `framework-dependent.exe`（`41.52 MB`）PWS **`65.74 MB`** / CPU **`1.07%`**（`97` 帧 0 错）、`standalone.exe`（`84.37 MB`）PWS `131.92 MB` / CPU **`1.19%`**（`95` 帧 0 错）；标准 Release 目录版 PWS **`69.92 MB`** / CPU **`1.07%`**（`98` 帧 0 错）；完成非破坏性真机 `CatSystem2` (`CoreSystem2`, `144 DPI`, `ZBottom` `51.26 FPS`, 音量/柔焦/静止重扫全通过) 与 100% 静止 `#32770` 弹窗复验（详见 `docs/superpowers/m6/m6-verification-report.md`）。

### Changed
- **协议前瞻性切换为 `MITNC-1.1` (`LicenseRef-MITNC-1.1`)**：将根目录 `LICENSE` 更新为最新官方 **MIT + No Capture License (`MITNC-1.1`)**（源自 [the-shop/mitnc](https://github.com/the-shop/mitnc)，`Copyright (c) 2026 GhostGal Contributors`），同步更新 `README.md`、`README.en.md`、`CONTRIBUTING.md`、`.github/PULL_REQUEST_TEMPLATE.md`、`docs/AI_DEVELOPMENT.md`、`src/GhostGal.App/GhostGal.App.csproj` `<Copyright>` 与 `scripts/publish-release.ps1` 注释。`MITNC-1.1` 为**源码可用协议（Source-Available，非 OSI 认证开源）**，与 GPL/AGPL 不兼容，`NC` 指 No Capture（不限制非排除方商用与第 2(d) 条临时 AI 会话推理）；此前已发布的 `v0.3.0`–`v0.5.0` 制品仍维持发布时随附的 `GPL-3.0` 条款不变。

## [0.5.0] - 2026-12-31

### Added
- **M5 翻译质量、隐蔽深化、工作流增强与全量 Fluent 视觉打磨 (`7677234`, PR #6)**：
  - **按游戏术语表（Glossary）+ 自定义 System Prompt 与无碰撞缓存隔离**：支持最多 200 条角色名/术语映射自动注入 `OpenAI 兼容` / `Ollama` 提示词；支持 `CustomSystemPrompt`（≤600 字符）；采用长度前缀无碰撞编码纳入 `TranslationCacheKey` 哈希，改词即刻失效旧缓存。
  - **「测试连接」探针 + 主/备双源自动回退（Fallback）**：`TranslationConnectionTester` 采用临时密钥只读覆盖层发短句探针（零落盘、双密钥与存储密钥全量裁剪脱敏）；`TranslationCoordinator` 支持超时/`429`/`5xx` 自动回退备源（不污染主源缓存、Provider 标签防跨源串 Key、`fbCts` 完整释放），并新增独立 `EnqueueManualRetranslate` 泳道避免重译旧句打断实时翻译。
  - **伪装顶栏按钮悬停自隐与右键菜单**：`StealthTextView` 支持 `Visibility.Hidden` 零抖动悬停自隐（140ms 平滑淡入淡出、抽屉展开/键盘焦点保活）；右键菜单经 `ContextMenuOpening` 行快照防虚拟化回收错位（复制本条/原文/译文、强制重译、预填术语表）。
  - **Layer 2 纯 C# OCR 轻量前置增强 (`OcrImagePreprocessor`)**：零依赖 `HighContrast` / `AutoInvert` / `Binarize`（阈值 `40–235`，stride 越界守卫与预乘 Alpha `RGB <= A` 保全），严格隔离在 `TextDisguise`。
  - **配置档管理面板与无密钥 JSON 导入/导出 (`ProfileTransferHelper`)**：支持浏览、删除与导入/导出不含 DPAPI `secrets.bin` 的 `.json` 配置档（上限 500 条、`ExeFileName` 路径/CRLF 清洗、覆盖活跃配置档自动同步 ROI/视图）。
  - **托盘三态勾选与一键「脱敏诊断包」 (`DiagnosticBundleBuilder`)**：`TrayIconService` 按 `Detached` / `AttachedActive` / `BossHidden` 精确控制使能与穿透锁/静音/三视图勾选；`安全与诊断` 页新增一键导出零路径零密钥 `.txt` 诊断包。
  - **全量 Fluent 视觉、微动效与跨主题一致修复**：补齐隐式圆角 `ComboBox`、`ContextMenu` / `MenuItem` / `Separator`、`ToolTip` 与 `SavedProfilesList` 卡片列表；新增三层 GPU `BitmapCache` 极光背景、5-Tab 滑动强调色指示条（`TabIndicatorPill`）、头部状态圆点与底部状态胶囊；全仓动态画刷改用 `SetResourceReference` 根治浅色主题状态文字滞留浅灰问题，消除选窗器策略卡单字孤行。
  - **全量验证与 GitHub Release `v0.5.0` 发布**：Debug/Release/单文件发布均 **`0` 警告**；**`152 / 152` PASS**（Core `84/84`、OCR/Trans `20/20`、Win32/E2E `48/48`）；纯 WPF 空载 CPU **`0.000%`**；空白目录单文件实测 `framework-dependent.exe`（`41.47 MB`）PWS **`59.12 MB`** / CPU **`0.51%`**、`standalone.exe`（`84.35 MB`）PWS `127.81 MB` / CPU **`0.64%`**（详见 `docs/superpowers/m5/m5-verification-report.md`）。

## [0.4.0] - 2026-12-30

### Added
- **M4 办公伪装体验深化与全链路加固**：
  - **角色名 + 对话框双 ROI 同屏可视化框选 (`RoiCropEditorWindow` + `ApplyDualRoi`)**：在单次悬浮框选会话中同时显示并镂空青色对话区与翠绿角色名框，支持 `1`/`2` 快速切换编辑目标、基于对话区顶边自动锚定的角色名快捷预设与单独清除角色名 ROI，并原子更新至 `profiles.json` 与活跃的 `RoiDiffSampler`。
  - **可折叠虚拟化 200 条可搜索历史抽屉 (`StealthTextView` + `DialogueHistorySearchFilter`)**：常态折叠仅渲染最新 40 条保持零负担，点击顶栏 `历史 (N)` 即可基于 `VirtualizingStackPanel` 回收渲染全量 200 条历史，支持跨角色名/原文/译文空格分词实时 AND 筛选（搜索态屏蔽新句自动滚动打断），并提供一键复制全部与导出 UTF-8 `.txt` 文本记录。
  - **伪装排版与假标题深度定制 (`GameProfile` + `ControlCenterWindow`)**：支持在控制中心实时调节伪装字号（`10–22px`）与行距倍率（`1.0–2.0×`）并防抖持久化，支持自定义伪装顶栏假标题（≤80 字符）与右下角假状态栏（≤60 字符，自动清洗换行/控制字符，留空平滑回退各皮肤默认文本，且具备未保存草稿保护防止被后台刷新覆盖）。
  - **自建 DeepLX 与自定义反代全面支持**：`TranslationProviderConfig.Normalize()` 改为按 Provider 区分默认地址与模型；`DeepLProvider` 不再限制域名必须含 `deepl`，自动兼容 `/translate` 原生 DeepLX 负载（`data` 响应、允许无密钥）与 `/v2/translate` 兼容反代（`translations[0].text` 响应），并拦截非 HTTP(S) 协议。
- **M3 遗留 6 项加固与单文件 0 警告发布**：
  - `DpapiSecretStore` 增加损坏文件单次 `.corrupt.<timestamp>` 取证备份、`ValidateStoreHealth()` 启动告警上报与 I/O 读取失败防覆盖保护。
  - `OpenAiCompatibleProvider` 构造 `Bearer` 头前自动 `.Trim()` 密钥；`DeepLProvider` 截断超长 HTTP 错误摘要时补齐 `...`；`OllamaProvider` 统一走 `Normalize()`。
  - `WinRtOcrEngine` 透出实际解析的 `ResolvedLanguageTag`，并在 `StealthTextView` 状态条展示如 `WinRT-OCR [zh-Hans-CN] 5ms`。
  - `OnnxOcrEngine.ScheduleIdleUnload()` 在 `!IsLoaded` 时直接返回零 Timer；`RoiDiffSampler` 增加 DXGI 4-bpp 格式守卫（跳过 HDR `R16G16B16A16_Float`/`NV12`，兼容 `R8G8B8A8` R/B 互换与格式切换重建）；`RoiDiffDebounceMachine` 将 `AdvanceNext` 快探升级为 `600ms` 时间窗。
  - 修复 `GhostGal.App.csproj` 单文件发布 `NETSDK1236` 警告（自动启用 `IncludeNativeLibrariesForSelfExtract` 并前置静态库剔除时机），`dotnet publish -p:PublishSingleFile=true` 实现 **0 警告、0 错误**。
  - 全流程样式/布局/交互/性能走查打磨：修复 `FluentAmbientBackdrop` 微点阵 `Viewbox/Stretch` 拉伸，新增全局细圆角 Fluent `ScrollBar` / 圆形 `Slider` / 圆角 `TextBox`/`PasswordBox` / 无杂边 `TabControl` 与全控件禁用态样式，重构双 ROI 主题自适应 2 行浮条与防重叠角标，实现 `OverlayChromeControl` 460px 窄窗响应与 `StealthTextView` 窄条换行/延迟滚底，并新增 `RoiDiffSampler.ShouldSampleAt` 无锁 8Hz 快路径。
  - 全量验证与 GitHub Release `v0.4.0` 发布（`56f2f58`, PR #5）：Debug/Release/单文件发布均为 `0` 警告，`136/136` 自动化测试通过（Core `75/75`、OCR/Trans `17/17`、Win32/E2E `44/44`）；空白目录单文件实测框架依赖版 PWS `58.69 MB` / CPU `0.42%`、自包含版 PWS `126.90 MB` / CPU `0.81%`、标准 Release 标定 PWS `62.52 MB` / 稳态 CPU `0.52%` / 纯 WPF 空载 CPU `0.049%`（详见 `docs/superpowers/m4/m4-verification-report.md`）。
  - 文档与 AI 开发治理更新：同步中英双语 `README.md`/`README.en.md`、`CONTRIBUTING.md`、`SECURITY.md` 与 PR 模板至 `v0.4.0`，并新增 `docs/AI_DEVELOPMENT.md`（AI 辅助开发规范、模型中立原则、对 Anthropic「A÷」生态/政策/隐私/风控事件的核验锐评与避坑警示）。

## [0.3.0] - 2026-12-29

### Added
- **单文件与自包含 Release 打包支持 (`a4b3982`, Tag `v0.3.0`)**：
  - 将 `CropBlit.hlsl` 改为 `GhostGal.Capture` 内嵌资源（`EmbeddedResource`），确保单文件 `.exe` 在任意空白目录独立双击运行不依赖外部 `Shaders/` 散落文件。
  - 新增可复现发布脚本 `scripts/publish-release.ps1`，同时产出 **Windows x64 自包含单文件（`84.31 MB`，免安装 .NET 运行时，空白目录实测 CPU `0.81%`）**、**轻量框架依赖单文件（`41.37 MB`，空白目录实测 PWS `57.87 MB` / CPU `0.60%`）**、便携 `.zip`（`78.50 MB`）与 `SHA256SUMS.txt` 校验清单，并上架 GitHub Release `v0.3.0`。
- **应用品牌图标体系与零常驻开销 Fluent 交互动效 (`b2e21e4`, PR #4)**：
  - 品牌图标「灵境幻窗」（`docs/assets/ghostgal-icon.svg` & `src/GhostGal.App/Assets/ghostgal.ico`）：含 `16–256px` 8 档超采样多分辨率 `.ico`（16/24px 托盘小尺寸独立高对比度优化），嵌入可执行文件 `<ApplicationIcon>`、窗口标题栏与任务栏；同步更新明暗主题 `docs/assets/hero-dark.svg` / `hero-light.svg`。
  - 状态感知动态系统托盘图标（`AppIconFactory` + `TrayIconService`）：自动在待机（`Standby`）、投影中（`Attached` 翡翠角标）、文本伪装（`Disguise` 青蓝低调态）与老板键隐身（`BossHidden` 极简灰阶态）间零轮询瞬切，释放前清理 `HICON` 零泄漏。
  - 系统主题与强调色联动交互矢量徽标（`GhostGalLogo`）与零常驻开销 GPU 缓存极光背景（`FluentAmbientBackdrop`）：纯事件驱动（30Hz 节流光标光斑与视差、切页/选卡极光滑移、深浅主题交叉淡入、卡片悬停微光边框、顶栏状态点模式色随动、`StealthTextView` 新句淡入），遵循 Windows `SystemParameters.ClientAreaAnimation` 减弱动态效果设置，静止时 **0% 额外 CPU**。
  - 自动化验证与 Release 复测：Debug & Release `0` 警告、全套测试 `111/111` 通过（Core `69/69`、OCR/Trans `9/9`、Win32/E2E `33/33`）、Release Layer 1 Private Working Set `66.34 MB`、稳态多核 CPU `0.84%`。
- **M3 Text Disguise OCR, Async Translation & Peek Visual (`881c3d0`, PR #3)**：
  - 隔离的 8Hz 局部 ROI 灰度 L1 差分采样器（`RoiDiffSampler` + `RoiDiffDebounceMachine`），仅在 `TextDisguise` 启用，Layer 1 渲染器 `D3D11ProjectionRenderer.cs` 严格保持零 `Staging`/`CopyResource`/`Map` 回读；支持 200ms 去抖与 `AdvanceNext` 快速探针。
  - 双横排 ADV OCR 引擎（`GhostGal.OcrAndTranslate`）：内置零额外内存开销的 Windows `WinRtOcrEngine`（50 样本实测 P50 `4 ms` / P95 `8 ms`），以及按需懒加载、切离 60 秒自动卸载的纯 CPU `OnnxOcrEngine`（`Microsoft.ML.OnnxRuntime 1.22.0` + 纯 C# `OnnxPostProcessMath` + ModelScope 主镜像 / GitHub 备用 / 离线目录 SHA-256 校验 `OnnxModelManager`）。
  - 零 NuGet 原生 Win32 DPAPI（`CurrentUser`）密钥存储（`DpapiSecretStore`）与可插拔异步翻译管线（`OriginalOnly` / OpenAI 兼容 / DeepL / Ollama），具备 `BoundedCapacity=1, DropOldest` 最新优先取消策略、7 维上下文感知缓存键（512 条 LRU）、打字机前缀稳态合并（`DialogueStabilizer`）及错误脱敏防密钥泄露。
  - 3 套办公伪装皮肤（`StealthTextView`：终端构建日志 `Terminal` / 代码文档注释 `IdeComment` / 极简阅读条 `MinimalReader`）作为惰性 Child 3 WPF `HwndSource` 挂载到无 `AllowsTransparency`/`CS_OWNDC` 的 `NativeOverlayWindowHost`，附 200 条历史环形缓冲（默认展示最新 40 条）。
  - `Peek Visual` 闪看选分支切换（`Ctrl+Alt+P`）：瞬间展开 `FullVisual` 并临时解除穿透，点击分支经 Tier 1 `PostMessage` 转发后 `150ms` 自动切回伪装与穿透锁（可在控制中心关闭以便存档/菜单操作）；老板键立刻中止 Peek、停止 ROI 采样并取消在途 OCR 与翻译。
  - 控制中心新增 **OCR 与翻译** 第 4 标签页，热键系统新增 `ToggleTextDisguise` (`Ctrl+Alt+T`) 与 `PeekVisual` (`Ctrl+Alt+P`)，并合并全部 7 项 M2 遗留细微改进（重复热键草稿保护、无配置档选窗重置、动态热键标签、`0xA0..0xA5` 修饰键格式化、`PerMonitorV2` 包装、`DetachAndRestore` 告警清理、移除未用 `MONITORINFOEXW`）。
  - 自动化测试与 Release 校准：Debug & Release `0` 警告、全部 3 个测试套件 `104/104` 通过（Core `62/62`、OCR/Trans `9/9`、Win32/E2E `33/33`）、Release Layer 1 Private Working Set `61.15 MB`、稳态多核 CPU `1.05%`（详见 `docs/superpowers/m3/m3-verification-report.md`）。
- **M2 Crop, Profiles & Input Ergonomics (`46727b5`, PR #2)**：
  - 按游戏持久化配置档（`GameProfile`/`ProfileStore`）与应用设置存储（`AppSettings`/`AppSettingsStore`），原子写盘 + 损坏文件 `.corrupt.*` 自动备份回退；`NormalizedRect` `[JsonConstructor]` 与边界校验强化、`PathSanitizer` UNC/根目录路径脱敏。
  - 零回读实时 ROI 裁切编辑器（`RoiCropEditorWindow`）、`FullVisual` ↔ `CroppedStrip` 视图切换与独立窗口几何记忆、裁切态点击/滚轮精确逆映射，以及 `CropBlit.hlsl` 2-ALU GPU 低饱和度滤镜。
  - Windows 11 Mica/Fluent `ControlCenterWindow`（4 标签页）、3 套零冲突全局热键预设（安全默认 / 小键盘 / F 键）、暂停全局热键的单键录键器与实时冲突/系统 `1409` 高亮。
  - `MonitorEnumerator`（PerMonitorV2 物理显示器枚举）、顺时针四角瞬移、跨屏等比切换、拖曳停靠 16px 边缘磁吸、4 套引擎 Tier 1 `PostMessage` 动作映射与可选 `BossPauseKey` 老板键前补发暂停键。
  - 合并 6 项 M1 遗留加固：`GlobalHotkeyService` ID 归零、`ShellTaskbarTabController` 5s 有界 STA 隔离、`WgcCaptureSession` 暂停态存活定时器二次校验、`NativeOverlayWindowHost` 启动无闪现/DPI 缩放边框/顶栏显隐，以及 `KeepInPlace` 持续风险告警。
  - 自动化测试与 Release 校准：`GhostGal.Core.Tests` 53/53、`GhostGal.Platform.Win32.Tests` 27/27、Release Private Working Set `64.63 MB`、稳态多核 CPU `0.87%`（详见 `docs/superpowers/m2/m2-verification-report.md`）。
- 仓库开源治理文档与开发规范：`LICENSE` (GPL-3.0)、中英双语 `README.md` / `README.en.md`（含明暗主题自适应动效 SVG Hero 与 Mermaid 架构图）、`CONTRIBUTING.md`、`SECURITY.md`、`CHANGELOG.md`、`.gitattributes`、`.editorconfig` 及 `.github/` PR/Issue 模板。
- 客户端 Fluent UI 与系统主题升级：`ThemeResolver`/`ThemeAccentMath`/`CandidateSearchFilter` 纯核心逻辑（+11 项单测）、原生 DWM 深浅标题栏/圆角/Windows 11 Mica 材质支持（`SystemThemeInterop`）、卡片化带实时搜索的 `TargetPickerWindow`、毛玻璃悬浮顶栏 `OverlayChromeControl` 与零常驻开销事件驱动微动效（Release 复测 Private Working Set `57.14 MB`、稳态多核 CPU `0.53%`）。

## [0.1.0-m1] - 2026-12-28

### Added
- **Phase 0 Spikes 归档与 M1 基线冻结** (`13d8db6`)：完成 WGC 收纳、Win32/WPF/D3D11 合成、跨进程崩溃恢复、WASAPI 与多 DPI 输入原型验证并归档于 `spikes/`。
- **M1 Core Visual Projection MVP** (`GhostGal.sln`, PR #1 / `9765ea9`)：
  - `GhostGal.Core`：几何与 DPI 坐标逆映射（含标题栏/边框感知）、四重身份校验与预写式恢复状态机、原子恢复日志存储、30Hz 躲避动画、FPS `ClipCursor` 抑制、置顶守护、进程完整性级别策略、按键告警聚合器、并发暂停屏障与日志脱敏。
  - `GhostGal.Platform.Win32`：严格零注入 CsWin32 / Shell COM (`ITaskbarList` 预探针) / WASAPI 按进程独立静音、`RegisterHotKey` 全局热键、Tier 1 `PerMonitorV2` `PostMessage` 输入转发与 UAC High-IL UIPI 检测。
  - `GhostGal.Capture`：线程安全 `WgcCaptureSession`（锁外缓存 MTA 去黄框授权探测、200ms 存活监测、执行/丢弃回调分离计数）与零回读 `D3D11ProjectionRenderer`（`DirectComposition` 优先、`FlipDiscard` 回退）。
  - `GhostGal.App`：无 `CS_OWNDC` 原生 Win32 分层容器 + DPI 缩放子 WPF 顶栏 + 子 D3D11 舞台、目标选择器（未恢复日志拦截横幅 + UIPI 标注）、系统托盘与 Release Private Working Set 校准工具。
  - 自动化测试与验证报告：`GhostGal.Core.Tests` (29/29)、`GhostGal.Platform.Win32.Tests` (18/18)、Release 实机校准报告 (`55.70 MB` Private Working Set / `1.07%` 稳态多核 CPU)。
