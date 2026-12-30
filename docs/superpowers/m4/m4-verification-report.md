# GhostGal M4 (`v0.4.0`) 验证与实测报告

- **日期**：2026-12-30
- **分支 / 基线**：`feat/m4-disguise-ergonomics-hardening` → 已合入 `main` (`56f2f58`, PR #5) 并发布 [GitHub Release `v0.4.0`](https://github.com/luoleyan/ghost-gal/releases/tag/v0.4.0)
- **对应计划**：`docs/superpowers/plans/2026-12-30-m4-disguise-ergonomics-hardening.md`
- **目标版本**：`0.4.0`（`.NET 10 LTS` / `net10.0-windows10.0.26100.0` / `SupportedOSPlatformVersion=10.0.19041.0`）

---

## 1. M4 交付内容与 M3 遗留加固清单

| 编号 | 交付项 | 落点 | 状态 |
|---|---|---|---|
| **M4-1** | **角色名 + 对话框双 ROI 同屏可视化框选**（同时镂空显示青色对话区 + 翠绿角色名框、`1`/`2` 快速切换、相对对话区顶边角色名预设、单独清除角色名并保存、原子持久化） | `RoiCropEditorWindow`、`AppLifecycleCoordinator.ApplyDualRoi`、`App.xaml.cs` | 已完成 & STA 实测 |
| **M4-2** | **200 条虚拟化可搜索历史抽屉**（`历史 (N)` 折叠展开、`VirtualizingStackPanel` 回收渲染、跨角色名/原文/译文空格多词 AND 筛选、搜索态防新句自动滚动打断、一键复制全部 / 导出 UTF-8 `.txt`） | `DialogueHistorySearchFilter`、`StealthTextView` | 已完成 & STA 实测 |
| **M4-3** | **办公伪装字号、行距与自定义假标题/状态栏**（`10–22px`、`1.0–2.0×` 实时预览与防抖持久化、控制字符清洗与长度截断、留空回退皮肤原生标题、未保存标题草稿防刷新覆盖） | `GameProfile`、`StealthTextView`、`ControlCenterWindow` | 已完成 & STA 实测 |
| **M4-4** | **自建 DeepLX 与自定义反代支持（M3 Minor #9）**（Provider 感知 `Normalize()`、不要求域名含 `deepl`、`/translate` DeepLX 负载与 `data`/`translations[0].text` 双解析、自定义反代允许无密钥、错误截断补 `...`、OpenAI Key `.Trim()`） | `TranslationProviderConfig`、`DeepLProvider`、`OllamaProvider`、`OpenAiCompatibleProvider`、`ControlCenterWindow` | 已完成 & 单测覆盖 |
| **M4-5** | **DPAPI 密钥库损坏取证备份（M3 Minor #8）**（单次移动至 `.corrupt.<timestamp>`、启动期 `ValidateStoreHealth()` 告警上报、防 I/O 瞬时失败静默覆盖） | `DpapiSecretStore`、`AppLifecycleCoordinator` | 已完成 & 集成实测 |
| **M4-6** | **WinRT 解析语言标签透出（M3 Minor #10）**（`OcrRecognitionResult.ResolvedLanguageTag` 与状态条 `WinRT-OCR [tag] Xms` 展示） | `OcrModels`、`WinRtOcrEngine`、`AppLifecycleCoordinator` | 已完成 & 实机 WinRT 实测 |
| **M4-7** | **ONNX 零空转 Timer、DXGI 4-bpp 守卫与 600ms 快探窗（M3 Minor #13）**（未加载 ONNX 时零 Timer、安全跳过 `R16G16B16A16_Float`/`NV12`、兼容 `R8G8B8A8` R/B 互换、`AdvanceNext` 600ms 时间窗快探） | `OnnxOcrEngine`、`RoiDiffSampler`、`RoiDiffDebounceMachine` | 已完成 & D3D11 实测 |
| **M4-8** | **单文件发布 0 警告清理**（修复 `NETSDK1236`，`PublishSingleFile=true` 自动启用 `IncludeNativeLibrariesForSelfExtract` 并在 `_ComputeFilesToBundle` 前剔除 `.lib`） | `GhostGal.App.csproj`、`scripts/publish-release.ps1` | 已完成 & 实测 0 警告 |

---

## 2. 自动化构建、测试与静态红线审计

| 验证项 | 命令与实测结果 | 状态 |
|---|---|---|
| **Debug 全量构建** | `dotnet build GhostGal.sln -c Debug` → **0 警告 / 0 错误** | PASS |
| **Release 全量构建** | `dotnet build GhostGal.sln -c Release` → **0 警告 / 0 错误** | PASS |
| **单文件发布零警告验证** | `dotnet publish src/GhostGal.App/GhostGal.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true` → **0 警告 / 0 错误**（无 `NETSDK1236`） | PASS |
| **Core 纯逻辑单元测试** | `GhostGal.Core.Tests` → **75 / 75 PASS**（较 v0.3.0 新增 6 项 M4 核心测试） | PASS |
| **OCR & 翻译单元测试** | `GhostGal.OcrAndTranslate.Tests` → **17 / 17 PASS**（较 v0.3.0 新增 8 项 DeepLX / 反代 / 密钥裁剪 / 截断前脱敏 / WinRT 标签 / ONNX Timer 测试） | PASS |
| **Win32 / D3D11 / E2E 集成测试** | `GhostGal.Platform.Win32.Tests` → **44 / 44 PASS**（较 v0.3.0 新增 11 项 DPAPI 损坏取证与锁回退、DXGI HDR/RGBA 守卫、双 ROI 框选、Peek 中编辑 ROI 与样式同步、窄顶栏响应、200 条搜索抽屉滚动保持与导出、启动期告警留存测试） | PASS |
| **全套自动化测试总计** | **136 / 136 PASS（0 失败 / 0 跳过）** | PASS |
| **静态红线审计 (`src/`)** | 零可执行 `SendInput`/`SetWindowsHookEx`/`WriteProcessMemory`/`CreateRemoteThread`；`D3D11ProjectionRenderer.cs` 零 `Staging`/`CopyResource`/`Map`；`NativeOverlayWindowHost.cs` 零 `AllowsTransparency`/`CS_OWNDC`；`spikes/` 零改动 | PASS |

---

## 3. Release Layer 1 性能标定（`GhostGal.TestDummy`）

- **测试环境**：Windows 11 Build `26300` (`x64`)、`.NET 10.0.16`、`Release` 构建、`GhostGal.App.exe --benchmark-hwnd` 附着 `GhostGal.TestDummy`（`ZBottomAndHideTaskbar`，`DirectComposition` 渲染后端）。

| 指标 | M4 (`v0.4.0`) Release 实测 | 规格预算 | 判定 |
|---|---|---|---|
| **渲染后端** | `DirectComposition` | `DirectComposition` 优先 | PASS |
| **Present 成功 / 错误计数** | `91` / **`0`** | `Errors == 0` | PASS |
| **Private Working Set（均值）** | **`62.52 MB`** | `45–75 MB` | PASS |
| **Total Working Set（均值）** | `161.46 MB` | 参考观测 | 记录 |
| **Managed GC Heap（均值）** | **`5.00 MB`** | 低托管内存 | PASS |
| **稳态多核 CPU 占比** | **`0.52%`** | `< 2%` | PASS |
| **纯 WPF 空载 CPU（控制中心打开静止 2s）** | **`0.049%`** | `~0%`（零常驻轮询） | PASS |
| **解绑后恢复日志清理** | `JournalDeletedOnDetach = true` | 清理完成 | PASS |

---

## 3.5 全流程视觉、布局与交互走查修复记录

通过独立实景渲染走查（深/浅双主题 21 张实景截屏 + 视觉树水平裁切审计 `HorizontalClipped = 0` + 纯 WPF 空载与 Layer 2 稳态测绘），一次性发现并二次截屏闭环验证了以下 7 项问题：

1. **微点阵背景拉伸修复 (`FluentAmbientBackdrop.xaml`)**：为 `DrawingBrush` 补齐 `Viewbox="0,0,26,26" ViewboxUnits="Absolute" Stretch="None"` 与 `BitmapCache`，消除大波点铺满现象，恢复细腻 `1.8px` 建筑微点阵与极光背景。
2. **全局原生 Fluent 控件样式补齐 (`GhostGalStyles.xaml` & `ControlCenterWindow.xaml`)**：补齐隐式细圆角 Fluent `ScrollBar`（消除深色模式 Win95 亮白滚动条）、圆形强调色 `Slider`、圆角焦点高亮 `TextBox`/`PasswordBox`、无杂边 `GhostTabControlStyle`、5 个页签全统一 `GhostGlassCardStyle`，以及 `GhostStrategyCardStyle` 的 `TemplateBinding Padding` 与全控件 `IsEnabled=False` 置灰反馈。
3. **双 ROI 框选器深浅主题与防重叠重构 (`RoiCropEditorWindow`)**：浮条背景改为主题自适应 `ChromeBarBrush`（彻底解决浅色模式下深字叠深底不可见问题），重构为均衡紧凑的 2 行工具条（360px DIP 窄窗零孤立分隔符），并将 `对话区` 角标智能右对齐且与 `角色名` 框/角标防重叠避让。
4. **悬浮顶栏响应式窄窗适配 (`OverlayChromeControl`)**：改用响应式 4 列左侧布局；`< 540px` 窄条自动折叠低频 `选窗` 按钮并将告警徽标浓缩为 `⚠`（悬停完整提示），640px 与 460px 下 Logo、状态点、目标名与告警均零挤压零重叠。
5. **文本伪装窄条与滚底体验优化 (`StealthTextView`)**：`TxtEmptyHint` 补齐 `TextWrapping="Wrap"`，底部状态栏改为 `Grid` 左优先布局并为 `TxtStatusRight` 增加 `MaxWidth="210"` 与省略号裁剪；切皮肤/改字号/清空搜索采用 `DispatcherPriority.Loaded` 延迟滚底，根治 `MinimalReader` 末行半裁切；导出报错经 `PathSanitizer` 脱敏。
6. **交互一致性打磨 (`ControlCenterWindow`、`AppLifecycleCoordinator`、`DeepLProvider`)**：保存假标题前主动 `FlushPendingSliderSave()` 消除 250ms 字号回弹；`ExitPeekToTextDisguise()` 自动同步 Peek 期间修改的伪装排版；`OnClearRoiClick` 联动清除双 ROI；`DeepLProvider.IsCustomEndpoint` 拦截非 HTTP(S) 畸形地址提示。
7. **Layer 2 无锁 8Hz 快路径优化 (`RoiDiffSampler`)**：新增无锁 `ShouldSampleAt(nowMs)` 前置判断，在 `TextDisguise` 下跳过 ~87% 非采样帧的 D3D11 设备锁与闭包分配，静置 OCR 误触发为 `0`。

---

## 3.6 `v0.4.0` 单文件发布包空白目录实测与 Release 产物核验

使用 `scripts/publish-release.ps1 -Version 0.4.0` 基于 `main` (`56f2f58`) 构建，全过程 **0 警告、0 错误**；两份单文件 `.exe` 均复制至全新空白目录独立附着 `GhostGal.TestDummy` 实测通过（0 Present 错误、解绑后恢复日志自动清理）：

| 发布产物 | 体积 | SHA-256 | 空白目录实测 PWS / 稳态 CPU / 错误 |
|---|---|---|---|
| `GhostGal-v0.4.0-win-x64-standalone.exe` | `84.33 MB` (`88,421,532 B`) | `f81772af5c2ecefc84469b8f4dcc100cbd36cc583f69a1468783d0da29e6389c` | `126.90 MB` / **`0.81%`** / `0` |
| `GhostGal-v0.4.0-win-x64-standalone.zip` | `78.51 MB` (`82,327,328 B`) | `ba962395671d39bc03fb97ac6d892aef5e31bb9e8638fb6fc0f37edc7ee108ca` | 包含自包含单文件与校验说明 |
| `GhostGal-v0.4.0-win-x64-framework-dependent.exe` | `41.41 MB` (`43,418,890 B`) | `97b87e9ac36c7469a55e5f4d00288fe00bb6eb564d7b0ece98b57b2598d1a862` | **`58.69 MB`** / **`0.42%`** / `0` |
| `SHA256SUMS.txt` | `327 B` | — | 已随 Release `v0.4.0` 上架 |

---

## 4. 诚实边界与未执行项（`NotExecuted`）

以下项目需要人工交互桌面环境或外部付费/真实服务，本次自动化验收保持诚实标注为 `NotExecuted`：

1. **真实公网/本地 DeepLX 实例端到端调用**：M4 已通过受控本地 `HttpMessageHandler` 完整验证 DeepLX `/translate`（无密钥 + `data` 响应）、反代 `/v2/translate`（非 `deepl` 域名 + `translations[0].text`）及非 HTTP(S) 协议拦截，未连接真实第三方公网服务。
2. **真实商业 Galgame 角色名框实机 OCR 精度与长时（10 分钟）稳定性**：双 ROI 同屏框选与 `TextDisguise` 采样衔接已通过 `GhostGal.TestDummy` 自动化验证，商业游戏花体字/特殊 UI 识别率需由用户按具体游戏微调框选并实机观察。
3. **人工目视去黄框、`WDA_EXCLUDEFROMCAPTURE` OBS/会议共享及物理多屏跨 DPI**：与 M1–M3 相同，保留为用户本机交互验收项。
