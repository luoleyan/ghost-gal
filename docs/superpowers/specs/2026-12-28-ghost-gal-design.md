# GhostGal 需求与 C# 技术架构设计文档（评审修订版）

- **日期**：2026-12-28
- **状态**：**M1 实现基线已冻结**（Phase 0 自动化与 Dummy 实测批次 `20261228-phase0-final` 及外部独立复核 28/28 + 21/21 全部通过；用户已明确授权正式进入 M1 初始化开发；真实 Galgame 样本、人工肉眼去黄框/防录屏、Release Private Working Set 校准与多屏验证转为 M1 实机验收准出门控）
- **参考原型**：[`SeasyecN/ghost-tv`](https://github.com/SeasyecN/ghost-tv)（零注入、无边框、鼠标穿透悬浮小电视）
- **规模判定**：完整多模块 Windows 桌面应用项目（Full Project，采用 **Phase 0 Spike 准入 + 分阶段里程碑 M1→M3** 推进）

---

## 1. 项目意图与背景（Intent & Why）

`ghost-gal` 是一款面向 Windows 的 C# 桌面应用，服务两个真实场景：

1. **上班摸鱼推 Galgame**：在办公软件旁低调游玩本机已安装的原生 Galgame（Steam 或硬盘版 `.exe`），支持隐藏立绘/CG、尽量从任务栏与 `Alt+Tab` 隐身、尝试排除常见录屏/会议共享捕获、老板键一键隐藏与目标进程独立静音，并在高隐蔽场景下以“纯文本伪装（终端日志/代码注释/极简文档）”形态继续推剧情。
2. **打其他游戏途中顺带推 Galgame**：在玩 LOL、挂机刷本、排队等待或休闲游戏期间，以零注入悬浮窗叠加在无边框主游戏上方；单手热键推进对话，鼠标移近自动虚化躲避，尽量不抢主游戏焦点，并严格守住零注入工程边界。

与 `ghost-tv` 用内置 WebView2 播放网页/本地视频不同，Galgame 大多是**独立的 Windows 原生进程**（Kirikiri、Artemis、Unity、Ren'Py、BGI、Siglus 等引擎行为差异大），且交互从“被动观看”变成“高频微交互”（推进下一句、Auto/Skip、滚轮回看、分支点选、存读档），同时需要兼顾**汉化原文**与**日文生肉翻译**。

因此 `ghost-gal` 架构定位为**“外部原生 Galgame 的幽灵投影外壳”**：通过 Windows Graphics Capture (WGC) 将原生 Galgame 画面零拷贝投影到自控的 C# 悬浮窗，并在架构上完整打通 **层级 1（视觉投影与隐蔽）** 与 **层级 2（事件驱动 OCR + 异步翻译 + 文本伪装）**，但工程落地严格遵守 **先经 Phase 0 小原型验证底层假设，再按 M1→M2→M3 收敛交付** 的节奏。

---

## 2. 决策来源清单（Decision Provenance）

为避免外部审阅时混淆业务决策与工程默认值，下表明确区分各项关键决定的来源：

| 决策项 | 决策结论 | 来源 |
| :--- | :--- | :--- |
| 产品核心形态 | 路线 A：外部原生 Galgame 幽灵投影外壳（WGC 捕获 + 后台收纳 + 输入转发） | **用户确认** |
| 目标能力范围 | 架构完整覆盖层级 1（视觉隐蔽）+ 层级 2（本地 OCR 文本伪装），强约束性能 | **用户确认** |
| 语言与翻译范围 | 同时兼顾中文汉化原文直出与日文生肉机翻/双语 | **用户确认** |
| 技术栈大方向 | 方案 1（经 Phase 0 Spike 2 实测修订）：C# + **原生 Win32 `WS_EX_LAYERED` 顶层容器 HWND** + 子 WPF `HwndSource`（顶栏/未来伪装皮肤）+ 子 D3D11 SwapChain（**`DirectComposition` 优先**，`FlipDiscard` 回退） | **用户确认 + Phase 0 架构裁决** |
| 首版 OCR 排版范围 | 仅限主流横排 ADV 对话框（v1 不做日文竖排与 NVL 全屏累积段落） | **用户确认** |
| Tier 2 回退输入范围 | 仅限纯键盘 `SendInput`，绝不跨屏闪窗或劫持硬件鼠标 | **用户确认**（本次修订降级为实验性能力） |
| 崩溃恢复进程模型 | 单进程 + 预写恢复日志（v1 不引入独立常驻 Watchdog 进程） | **用户确认** |
| .NET 目标版本 | **`.NET 10 LTS` (`net10.0-windows10.0.26100.0`)** 配合 **`SupportedOSPlatformVersion=10.0.19041.0`**（因 .NET 8 已于 2026-11-10 结束支持；保留 Win10 19041 运行时支持基线，同时允许编译访问 Build 20348+ 新 WinRT API） | **用户确认修订** |
| ONNX OCR 模型与镜像 | RapidOCR 预转换 `PP-OCRv5` 统一多语模型（兼容 `PP-OCRv4` 分语种），ModelScope 优先 + GitHub 备用 + 离线导入 | **架构师默认提案**（可覆盖） |
| `Alt+Tab` 隐身与降级 | `ITaskbarList::DeleteTab` + `WS_EX_TOOLWINDOW`（排斥则降级告警），严禁 `GWLP_HWNDPARENT` | **架构师默认提案**（可覆盖） |
| Peek Visual 与分模式几何 | 纯 `RegisterHotKey` Toggle + 默认点选一次自动退回 + 三视图独立记忆窗口坐标尺寸 | **架构师默认提案**（可覆盖） |
| 首版内置皮肤与界面语言 | Terminal / IDE Comment / Minimal Reader 三套皮肤；默认 `zh-CN`，预留 `en-US` | **架构师默认提案**（可覆盖） |

---

## 3. 目标、边界与工程红线（Goals, Boundaries & Anti-Goals）

### 3.1 兼容分级与目标（Goals with Explicit Boundaries）

鉴于 Windows 原生 Galgame 引擎差异显著，**v1 不承诺“支持任意 `.exe` 游戏”**，而是建立可验证的**三级兼容模型**：
- **Tier-A（验证基线支持）**：经 Phase 0 在目标基准引擎样本（拟选取 2–3 款不同引擎，如 Kirikiri/Artemis、Ren'Py、Unity）实测通过的组合——支持静默收纳且 WGC 持续出帧、`PostMessage` 零抢焦推进。
- **Tier-B（兼容降级支持）**：移出屏幕停帧时降级为 `ZBottomAndHideTaskbar` 或 `KeepInPlace`；`WS_EX_TOOLWINDOW` 失效时降级为仅隐任务栏并提示；`PostMessage` 无效时允许开启实验性 Tier 2 键盘回退或由用户手动切窗。
- **Tier-C（显式不支持）**：独占全屏且拒绝窗口化的目标游戏、内核驱动保护/反截屏进程、或无可用捕获帧输出的老旧绘制路径——检测后明确告警，不静默卡死。

核心功能目标（按 M1→M3 分阶段落地，见第 7 节）：

- **M1 核心闭环：附着、零拷贝视觉投影、可控收纳与可靠恢复**
  - 进程选择器附着目标窗口，WGC 捕获并经 D3D11 SwapChain 零拷贝投影。
  - 多种收纳策略按游戏切换，配合**预写恢复日志 + 身份强校验状态机**（见 5.2.2），实现正常退出/托管异常自动恢复与强杀重启后安全恢复。
  - 继承 `ghost-tv` 的悬浮基础设施：无边框置顶守护（含退避）、透明度、鼠标穿透、30Hz 光标躲避（含 FPS 锁视角抑制）、老板键（按明确状态矩阵执行，见 3.2）、WASAPI 目标进程独立静音。
- **M2 视觉隐蔽与游戏伴侣增强**
  - 可选 ROI 裁切框（未配置 ROI 时 `FullVisual` 照常可用；切入 `CroppedStrip` 或 `TextDisguise` 时引导框选）。
  - 尝试启用 `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`（有限承诺：仅针对支持该属性的标准 Windows DWM/WGC/GDI 捕获路径排除 `ghost-gal` 悬浮窗；调用失败显式告警；不覆盖物理采集卡、内核级监控或未隐藏的原游戏窗）。
  - 3 套单手全局热键预设（安全默认 / 小键盘 / F 键）、单键录键与冲突高亮、四角瞬移、多显示器切换、按游戏 Profile 持久化（含三视图独立几何与按引擎可配置的按键绑定）。
  - **实验性 Tier 2 纯键盘回退**（仅在 Phase 0 实测验证可行且用户按 Profile 显式开启后生效）。
- **M3 层级 2：事件驱动 OCR + 异步翻译 + 办公伪装皮肤**
  - 聚焦**横排 ADV 对话框**：低频 ROI 差分 + 防抖稳态触发，静态台词零推理。
  - 双引擎 OCR：内置零体积 WinRT OCR + 按需下载/懒加载/空闲可卸载的本地 ONNX PP-OCR。
  - 异步可插拔翻译管线（汉化直出 / OpenAI 兼容 API / DeepL / 本地 Ollama），带完整维度缓存键、上下文滑窗与过时请求取消。
  - 3 套 WPF 伪装皮肤（Terminal Build Log / IDE Code Comment / Minimal Reader Strip）、本地台词历史与 Peek Visual 一键闪看点选。

### 3.2 老板键统一状态矩阵（Boss Key Behavior Matrix）

按下老板键时，软件在 **所有收纳策略下** 的确定性行为如下表（消除策略差异导致的暴露盲区）：

| 收纳策略 | `ghost-gal` 悬浮窗 | 原 Galgame 窗口 | 目标进程 WASAPI 音频 | WGC 捕获 & OCR 采样 | 在途翻译任务 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **`OffscreenAndHideTaskbar`** | 立即隐藏 | 维持屏外且隐藏任务栏/`Alt+Tab`；若 Profile 启用 `BossKeyHideTargetWindow`（默认开）则追加 `SW_HIDE` | 记录原状态并强制静音 | 立即暂停 FramePool 与轮询 | 立即 `Cancel` 释放连接 |
| **`ZBottomAndHideTaskbar`** | 立即隐藏 | **默认强制 `SW_HIDE`**（若该引擎不兼容 `SW_HIDE` 则 Profile 改为 `SW_MINIMIZE`），防止最小化办公窗或共享屏幕时露出原窗 | 记录原状态并强制静音 | 立即暂停 FramePool 与轮询 | 立即 `Cancel` 释放连接 |
| **`KeepInPlace`** | 立即隐藏 | 默认不动（避免干扰双屏自摆用户），提供 Profile 开关 `BossKeyHideTargetWindow` 可选同步最小化/隐藏，界面明确标注风险 | 记录原状态并强制静音 | 立即暂停 FramePool 与轮询 | 立即 `Cancel` 释放连接 |

- **触发语义**：全局老板键为明确 **Toggle 语义**（`Active ↔ BossHidden`）；同时系统托盘提供**幂等动作**（`立即隐身` / `恢复显示`），避免用户忘记当前状态时误操作。
- **两类恢复目标的严格区分**：
  - **正常解除老板键**以 **`PreBossState`** 为恢复目标（撤销老板键施加的隐藏与静音，回到按下老板键前一刻的“已收纳 + 正在投影游玩”状态）；
  - **正常解绑、程序退出或异常崩溃后的安全恢复**（包括在 `BossHidden` 期间发生崩溃）一律以 **`OriginalSnapshot`** 为恢复目标（将原 Galgame 完整还原至 `ghost-gal` 附着之前的原始桌面与音频状态，彻底脱离收纳）。
- **老板键快照与崩溃安全**：进入 `BossHidden` 时记录 `PreBossState`（原悬浮窗可见性、目标窗进入老板键前是否原本不可见/最小化、目标进程音频是否原本已静音，以及 `MutedByBossKey`、`HidTargetWindowByBossKey` 标记），且对目标窗/音频的修改同样走第 6.2 节写前日志持久化，防止在 `BossHidden` 状态下崩溃导致目标窗永久隐藏或静音。
- **解除老板键顺序与用户中途改动防覆盖规则**：
  1. **原窗口可见性**：仅当 `HidTargetWindowByBossKey == true`（即目标窗进入老板键前原本可见且是由老板键执行隐藏/最小化）**且**当前仍处于隐藏/最小化态时，才恢复至原收纳状态；若目标窗原本就不可见/最小化，绝不擅自显示；若用户在老板键期间已手动把原窗恢复到前台，不强行重新藏回，改为状态提示并保持用户操作优先。
  2. **WGC 捕获**：窗口状态确认就绪后重启 WGC 捕获会话。
  3. **音频恢复**：仅当 `MutedByBossKey == true`（进入老板键前未静音）**且**当前仍处于静音态时才取消静音；若用户原本已静音（`MutedByBossKey == false`）绝不打开声音，若用户在老板键期间手动调整过音量/静音则尊重用户新状态。
  4. **悬浮窗显示**：恢复 `ghost-gal` 悬浮窗可见性并重置 `TopmostGuard`。
- **可选暂停键联动**：因 Galgame 无统一暂停 API，Profile 可选配置「老板键触发时补发指定按键（如右键/Esc 停 Auto）」，在静音与隐藏前先发一次。

### 3.3 非目标（Non-Goals）

- 不支持 macOS / Linux。
- v1 不支持日文竖排文本与 NVL 全屏累积段落的增量差分识别/翻译。
- v1 不做 Tier 2 跨屏闪窗硬件鼠标 `SendInput`，不引入独立常驻 Watchdog 进程。
- 不支持覆盖**独占全屏（Exclusive Fullscreen）**主游戏（主游戏须为无边框窗口模式）。
- 不内置 Galgame 脚本解析/解包/内存读字、不提供网页视频播放、不做云同步与遥测。

### 3.4 工程红线（Anti-Goals）

1. **零注入工程策略**：严禁对任何进程执行 DLL 注入、DirectX/Vulkan Hook、`ReadProcessMemory` 内存读取、跨进程 `GWLP_HWNDPARENT` 挂父窗、以及 `WH_KEYBOARD_LL`/`WH_MOUSE_LL` 低级钩子。（*说明*：这是最大程度降低内核反作弊误报风险的工程红线，不构成对第三方反作弊未来检测规则的绝对担保；且实验性 Tier 2 `SendInput` 属系统级输入模拟，默认关闭并显式标注风险。）
2. **拒绝空转与常驻内存膨胀**：纯画面模式禁止逐帧 CPU 回读；台词静止时禁止轮询推理 OCR；隐藏或退出文本模式超过空闲阈值后必须释放 ONNX 推理会话。
3. **拒绝盲目写回与静默失败**：禁止对未经进程/窗口身份校验的历史 PID/HWND 执行恢复写回；任何防录屏失败、UIPI 权限不足、去黄框不支持、`WS_EX_TOOLWINDOW` 降级或焦点恢复失败都必须向用户可见提示。

---

## 4. 硬性约束与性能预算口径（Constraints & Benchmark Protocol）

| 约束维度 | 规格与边界说明 |
| :--- | :--- |
| **语言与框架** | C#，编译目标 **`net10.0-windows10.0.26100.0`**（.NET 10 LTS，通过本机已有 `.NET 11.0.101 SDK` 与 `.NET 10.0.16 Desktop Runtime` 构建运行，不擅自安装系统级 SDK），最低运行系统 **`SupportedOSPlatformVersion=10.0.19041.0`**。 |
| **操作系统与去黄框边界** | 最低运行目标 Windows 10 2004 (Build 19041)；推荐 Windows 11。`IsBorderRequired` 与 `GraphicsCaptureAccessKind.Borderless` 自 **Windows Build 20348 / `UniversalApiContract v12.0`** 引入，须在 Win11/Build 20348+ 编译引用集下调用；正式去黄框还涉及 `GraphicsCaptureAccess.RequestAccessAsync(Borderless)`、`graphicsCaptureWithoutBorder` 能力声明与 MSIX 包身份/非打包桌面策略。实测必须严格区分 **API 可用、授权结果、属性设置成功、用户实际观察到黄框消失** 四项；不支持或被拒绝时明确降级，绝不以非官方手段绕过系统授权。 |
| **权限边界（UIPI）** | 若主游戏或目标 Galgame 以管理员身份运行，标准权限的 `ghost-gal` 无法叠在其上方或发送 `PostMessage`；检测到权限落差时弹出明确提示（取消游戏管理员启动或同步提权），不自旋重试。 |
| **安全与密钥** | 翻译 API Key（OpenAI / DeepL）经 Windows DPAPI（`ProtectedData`, `CurrentUser`）加密存储，严禁明文写入配置或日志。 |

### 性能目标预算与测量口径（待基准实测校准，非未测先承诺）
以下数值为**设计目标预算**，须在 Phase 0 / M1 / M3 结束时在**固定基准测试环境**（记录：Windows 精确 Build 号、CPU/GPU 型号、显示器分辨率与 DPI、基准游戏名称/引擎与游戏内分辨率）按下方**指标—口径—采集手段—场景**一一实测校准：

| 指标 | 设计目标预算 | 统计口径与分段场景 | 采集与验证手段 |
| :--- | :--- | :--- | :--- |
| **层级 1 GPU→CPU 回读次数** | **0 次** | 纯画面投影（`FullVisual`/`CroppedStrip`）持续运行 60s（**与诊断像素采样分开执行**） | 分项提供三类独立证据：**代码边界证据**（`D3D11StageRenderer` 禁止创建 `Staging` 纹理及 `CopyResource`/`Map`）、**全程运行期真实计数器证据**（经统一资源追踪器拦截并验证过“发生回读时确实递增”的 `StagingReadbackCount == 0`）、**自有测试环境单帧图形抽检证据**（RenderDoc/PIX 仅用于自有测试目标，严禁注入真实游戏或受保护进程；若与零注入边界冲突则明确标为 `NotExecuted`） |
| **工作集内存（Private Working Set）** | 层级 1 稳态 **45–75 MB**；ONNX 峰值 **+80–150 MB**；离开文本/隐藏 60s 后回落 | 分别报告：**冷启动 5s 峰值**、**视图切换 3s 峰值**、**稳态 60s 均值**、**ONNX 卸载后回落值** | Process Explorer（Private Working Set / Private Bytes）+ `dotnet-counters`（GC Heap Size） |
| **CPU 占用率** | 层级 1 稳态 **< 2%**；层级 2 静态 **< 1%**；老板键隐藏 **~0%** | 明确按 **全机多核总 CPU%**（`TotalProcessorTime / (WallTime × CoreCount)`）统计，同时附报**单核峰值%**；区分启动/切换峰值与稳态 60s 均值、P95 | `dotnet-counters` + Windows Performance Recorder / Process Explorer 采样 |
| **静态期间 OCR 触发次数** | **0 次** | 层级 2 台词静止连续 60s | 内部 `OcrInvocationCount` 埋点计数器 |
| **单次翻页 OCR 延迟** | **< 150 ms**（CPU 目标） | 50 次连续翻页样本，分别报告 WinRT / ONNX 的 **P50 与 P95**（计时起点：ROI 稳态截帧完成 → 终点：OCR 文本返回） | 内部高精度 `Stopwatch` 埋点日志 |

---

## 5. 架构方案对比与最终选型（Approaches）

首先排除两条与约束冲突的方向：
- **排除 WebView2 / HTML 外壳**：双开主游戏 + Galgame 时额外常驻 Chromium 进程会平白占用 ~150 MB 内存并增加跨进程帧传输。
- **排除 Avalonia**：优势在跨平台，而本项目 100% 绑定 Windows 底层（WGC/DWM/Win32/WASAPI），多一层 Skia 渲染反而让 D3D11 零拷贝更绕。

三条可行 C# 路线对比：

| 方案 | 技术路线 | 核心优势 | 主要权衡 |
| :--- | :--- | :--- | :--- |
| **方案 1（用户已选，Phase 0 实测修订版）** | **C# (.NET 10 LTS) + 原生 Win32 `WS_EX_LAYERED` 顶层容器 HWND + 子 WPF `HwndSource` + 子 D3D11 SwapChain（`DirectComposition` 优先 / `FlipDiscard` 回退）** | Phase 0 Spike 2 实测证实标准 WPF `<Window AllowsTransparency="False">` 在 `SetWindowLongPtr` 上拒绝 `WS_EX_LAYERED`（Win32 error 87）导致透明度与穿透均失效；改为对齐 `ghost-tv` 的纯 Win32 `WS_EX_LAYERED` 顶层宿主 + 双子区（WPF 顶栏/皮肤 + D3D11 舞台），30Hz 渐变、穿透、零黑闪与零回读全部实测通过，同时保留完整 WPF UI 研发效率。 | 需在 `GhostGal.App` 自维护顶层 Win32 缩放/拖拽/DPI 消息循环；Debug 总工作集约 140 MB，M1 阶段须按 Release 版 Private Working Set 重新校准内存预算。 |
| **方案 2** | **纯 Win32 + D3D11 / DirectComposition / DirectWrite (NativeAOT)** | 内存（~15–30 MB）与包体天花板最高，无 UI 框架干扰。 | 手绘多套仿真皮肤、双语滚动历史、裁切编辑器与复杂设置页的研发和维护成本过高。 |
| **方案 3** | **WinUI 3 + `Windows.UI.Composition`** | 与 WinRT WGC/OCR 同源，无 `HwndHost` 空域隔离。 | 透明穿透与 `WS_EX_LAYERED` 历史兼容坑多；运行时体积大（100 MB+）且常驻内存偏高（~80–130 MB）。 |

---

## 6. 系统架构与核心子系统规格（Detailed Architecture）

### 6.1 模块拆分（按里程碑渐进引入，避免初期过度工程）

```text
GhostGal.sln
├── spikes/                          # Phase 0 一次性验证原型（验证完归档，不进正式产物）
├── src/
│   ├── GhostGal.Core/               # 纯逻辑核心：状态机、Profile、热键、恢复日志模型、文本/翻译编排
│   ├── GhostGal.Platform.Win32/     # CsWin32 互操作：悬浮控制、收纳与恢复、WASAPI、热键、输入转发
│   ├── GhostGal.Capture/            # WGC 捕获、D3D11 零拷贝投影渲染、ROI 差分采样（M3 接入）
│   ├── GhostGal.OcrAndTranslate/    # WinRT + ONNX OCR、异步翻译管线与多维缓存（M3 引入）
│   └── GhostGal.App/                # WPF 宿主窗体、可折叠顶栏、裁切编辑器、控制中心、托盘与伪装皮肤
└── tests/
    └── GhostGal.Core.Tests/         # 针对核心状态机、坐标逆映射、恢复校验与缓存逻辑的单元测试
```

### 6.2 关键子系统设计规则（含正确性约束）

#### 1) `GhostGal.Core`
- **悬浮状态机**（移植自 `ghost-tv`）：`DodgeAnimator`（平滑插值与字节去重）、`ShouldDodgeCursor`（隐藏光标及 `<=8×8` `GetClipCursor` 锁定框抑制躲避）、`TopmostGuard`（新前景即时探测 + 450ms 复检 + 750ms 心跳 + 3 次遮挡退避至 2500ms + 忽略系统菜单/任务栏/输入法类名）、`LayoutMath`（磁吸、四角瞬移、DPI 与等比黑边下的 `NormalizedRect` 双向坐标映射）。
- **按游戏配置档（`GameProfile`）**：
  - 键：规范化可执行文件路径哈希（回退匹配进程名）。
  - `DialogueRoi`（`NormalizedRect?`，**可空**）：未配置时 `FullVisual` 完整可用；用户切入 `CroppedStrip` 或 `TextDisguise` 时自动提示并拉起 ROI 裁切编辑器，完成框选后再切换。
  - `SpeakerRoi`（`NormalizedRect?`，可选）。
  - `ModeBounds`：为 `FullVisual`、`CroppedStrip`、`TextDisguise` 分别记忆 `(X, Y, Width, Height)`。
  - `StowStrategy`：`OffscreenAndHideTaskbar` / `ZBottomAndHideTaskbar` / `KeepInPlace`，外加 `BossKeyHideTargetWindow` 开关。
  - `ActionBindings`（**逐项可配，不假定全引擎通用**）：`Next`、`Auto`、`Skip`、`BacklogUp`、`BacklogDown`、`HideGameUi`、`BossPauseKey` 各自映射为具体的按键/点击/滚轮指令或 `Unbound`，并附带常见引擎预设模板（如通用左键/回车/滚轮）。
  - `InputStrategy`：`PostMessageOnly`（默认）或 `ExperimentalKeyboardSendInput`（实验性，默认关）。
  - `OcrEnginePreference`、`OcrLanguage`、`TranslationMode`（`OriginalOnly` / `TranslatedOnly` / `Bilingual`）、`ActiveSkin`。
- **文本稳态与翻译缓存正确性规则**：
  - `DialogueStabilizer`：仅针对横排 ADV 逐句文本，做空白/标点归一化、打字机逐字增长去噪与相邻帧完全重复去重。
  - `TranslationCoordinator`：单槽位最新通道（`BoundedCapacity=1, DropOldest`），新台词到达立即取消上一条未完成的翻译 `CancellationToken`。
  - **完整翻译缓存键**：`CacheKey = Hash(ProviderId, ModelId, PromptVersion, SourceLang, TargetLang, NormalizedText, ContextHash)`。其中 `ContextHash` 对近 `N` 句上下文窗口（默认 `N=3`，当配置关闭上下文时固定为 `"none"`）做规范化哈希——确保切换模型、修改提示词或剧情上下文变化时，绝不会误命中过期错译。

#### 2) `GhostGal.Platform.Win32`
统一采用 **`Microsoft.Windows.CsWin32`** 源生成 P/Invoke：
- **`OverlayWindowController`**：顶层 WPF 窗口**禁用 `AllowsTransparency="True"`**，采用原生 `WS_EX_LAYERED` + `SetLayeredWindowAttributes` 统一控透明度；穿透切换 `WS_EX_TRANSPARENT | WS_EX_NOACTIVATE`；锁序 `alpha_io` → `shared` 与 `focus_seq` 焦点防乱序逻辑对齐 `ghost-tv`；按设置调用 `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` 并检查返回值上报状态。
- **`TargetWindowStower` 与写前恢复状态机（Write-Ahead Recovery State Machine）**：
  - **强身份指纹（防止 PID/HWND 复用误伤其他程序）**：记录 `Pid`、`ProcessStartTimeUtc`、`NormalizedExePath`、`Hwnd`、`WindowClassName`。
  - **完整原始状态快照（`OriginalSnapshot`，用于解绑/退出/崩溃恢复）**：
    - `WindowPlacement`（含原始 `NormalRect` 与 `ShowCmd`）、`WasVisible`（`IsWindowVisible`）、`WasMinimized`（`IsIconic`）
    - `OriginalExStyle`（完整 `GWL_EXSTYLE`，包含原始 `WS_EX_TOPMOST` / `WS_EX_TOOLWINDOW` / `WS_EX_APPWINDOW`）与 `WasTopmost`
    - `HadTaskbarTab`（按 Windows 任务栏显示规则推算，避免给原本无任务栏图标的窗口误增按钮）
    - `WasAudioMuted` & `OriginalAudioVolume`（附着瞬间 WASAPI 会话状态）
    - *Z 序边界声明*：仅还原“是否置顶带（`HWND_TOPMOST` vs `HWND_NOTOPMOST`）”，不承诺恢复与其他无关第三方窗口之间的精确相对 sibling Z 序。
  - **消除“修改后、落盘前崩溃”窗口的分阶段写前状态机**：
    1. 附着及每次老板键变更时，对每一项可变属性（`TaskbarTab`、`AltTabExStyle`、`WindowBounds`、`BossKeyVisibility`、`AudioMute`）维护独立分阶段状态：`None → Intent → Applied → Restored`（另有 `NotApplicable`、`DegradedNoEffect` 与 `RestoreUncertain`）。**严禁新一次附着覆盖磁盘上尚未完成恢复的 `active-session.json`**，发现残留日志必须先执行安全恢复或由用户确认处置。
    2. 执行任一 Win32/COM 修改**之前**，必须先将 `OriginalSnapshot` 与该项的 **`Intent`** 状态通过 `active-session.json.tmp` → 原子替换落盘；调用完成后再更新为 **`Applied`**。若某项修改（如 `WS_EX_TOOLWINDOW`）被引擎排斥，必须**回读实时状态确认目标属性未发生残留变更**后，方可记为 **`DegradedNoEffect`** 并告警；若修改结果不确定，保持 **`Intent`** 不降级。
    3. **四类身份校验结果与幂等比对恢复（始终对照 `OriginalSnapshot`）**：恢复阶段严格区分四种身份判定——
       - `IdentityMatched`（5 元指纹全匹配）：对所有处于 **`Intent`、`Applied` 或 `RestoreUncertain`** 状态的项，读取当前实时窗口/音频状态并与 `OriginalSnapshot` 比对，存在偏离即执行幂等还原并二次回读确认转为 `Restored`（失败/不确定标 `RestoreUncertain`）。
       - `TargetProcessConfirmedExited`（原 `Pid` 已退出，或该 `Pid` 已被另一启动时间/路径不同的进程复用，可确证原游戏进程已结束）：不触碰任何窗口，允许安全清理历史日志。
       - `ProcessAliveHwndMismatch`（原进程仍在运行，但记录的 `Hwnd` 已失效/重建或 `ClassName` 变化）：**拒绝盲目写回，同时必须保留恢复日志**并明确告警。
       - `IdentityUnverifiable`（权限不足、`OpenProcess` 失败或无法完整读取指纹）：**拒绝盲目写回，同时必须保留恢复日志**并明确告警。
    4. **日志清理铁律与失败边界**：**仅当全部项均明确达到安全终态（`Restored` / `NotApplicable` / 已确认未生效的 `DegradedNoEffect`），或身份判定为 `TargetProcessConfirmedExited` 时，才允许删除 `active-session.json`**；任何 `Intent`、`Applied`、`RestoreUncertain`、`ProcessAliveHwndMismatch` 或 `IdentityUnverifiable` 情形下严禁删除日志，留待后续重检并清晰上报。WASAPI 恢复时若目标音频会话已不存在，视作自然结束不报错（Phase 0 明确记录多会话/非默认设备/会话重建边界）。
    5. 系统托盘常驻「应急恢复游戏窗口」入口，随时可手动触发同一套校验恢复流程。
- **`ProcessAudioController`（WASAPI）**：枚举默认音频渲染端点（`eRender`/`eMultimedia`）的 `IAudioSessionManager2`，匹配目标 PID 的全部音频会话（必要时兼容同进程树子进程），通过 `ISimpleAudioVolume` 独立静音/调音；不触碰其他无关进程音频会话；恢复时若音频会话已消失则视作自然结束。Phase 0 明确记录多音频会话、非默认输出设备与会话重建的当前限制，不提前做过度封装。
- **`GlobalHotkeyService`**：严格仅使用 `RegisterHotKey` / `UnregisterHotKey`，零键盘钩子、零 `GetAsyncKeyState` 轮询。
- **`InputForwarder`**：
  - **Tier 1（默认）**：基于 DPI + Aspect-Fit 黑边 + 当前 `NormalizedRect` 逆算客户区坐标，使用 `PostMessage` 发送点击、按键（含正确扫描码 `lParam`）与滚轮。
  - **Tier 2（实验性，默认关闭，仅用户单独明确开启）**：仅限**纯键盘 `SendInput`**，绝不针对办公软件、联网主游戏或反作弊保护进程测试。尝试 `SetForegroundWindow(targetHwnd)` → 严格校验 `GetForegroundWindow() == targetHwnd`（失败直接中止发键、零发键并提示，绝不把键盘误打到当前前景窗）→ 发送按键 → 调用 `SetForegroundWindow(prevFg)` 归还焦点并校验归还结果。同时明确声明：即使有激活校验，真实多进程前台窗口竞争下仍存在微秒级时间窗技术边界，不承诺未经验证的绝对安全性，亦不承诺绝对零闪屏或固定毫秒耗时。

#### 3) `GhostGal.Capture` & `GhostGal.OcrAndTranslate` & `GhostGal.App`
- **WGC + D3D11 渲染**：`Direct3D11CaptureFramePool.CreateFreeThreaded` + `IsCursorCaptureEnabled = false` + 条件开启 `IsBorderRequired = false`；监听窗口关闭与尺寸变化自动重建 FramePool；D3D11 子 `HwndHost` 用极简 HLSL Pixel Shader 做 GPU 零拷贝 UV 裁切缩放（附可选低饱和度滤镜）。
- **ROI 差分采样（M3，仅文本模式启用）**：8Hz 对 `DialogueRoi`（及可选 `SpeakerRoi`）小区域做 Staging Texture 灰度下采样 L1 差分 + 200ms 稳态防抖，静止时 0 OCR；收到本程序转发的“下一句”热键后可触发一次快速探测。
- **双级 OCR 与内存管控（M3）**：`WinRtOcrEngine`（开箱即用，检测语言包缺失并引导） + `OnnxOcrEngine`（RapidOCR 预转换 `PP-OCRv5` 统一多语模型，兼容 `PP-OCRv4` 分语种模型；ModelScope 国内镜像优先 + GitHub 备用 + 离线目录导入，SHA-256 校验；懒加载，切出文本模式或老板键隐藏 60s 后 `Dispose` 释放内存）。
- **WPF 双区交互与 Peek Visual**：36px 可折叠顶栏 + Stage 区（`D3D11StageRenderer` / `StealthTextView` 三套伪装皮肤）；Peek Visual 采用纯 `RegisterHotKey` Toggle，自动切到 `FullVisual` 独立几何尺寸并临时解除穿透/躲避，默认点选一次后延迟 150ms 自动退回 `TextDisguise` 并恢复原锁定态与焦点（可关自动退回以操作存读档菜单）。

---

## 7. 分阶段推进路线与验收标准（Staged Delivery & Acceptance Criteria）

严格采纳“先验证高风险底层，再收敛交付”的推进策略，设置 **Phase 0 准入闸门** 与 **3 个可独立验收的里程碑**：

### Phase 0：底层可行性 Spike（进入 M1 前的硬性准入闸门）
在 `spikes/` 下构建 3 个独立轻量验证原型（不写业务逻辑，仅验证 Windows 底层真实行为并输出实测报告，完整记录 Windows Build 号、游戏/引擎、窗口模式、DPI、失败现象）。**必须满足下列明确过闸条件后，才将本文档冻结为 M1 实现基线**：

1. **Spike 1（WGC 捕获 + 收纳组合 + 老板键隐藏恢复 + 真实跨进程崩溃恢复）**
   - **验证内容**：选取基准目标（先在 `SpikeTargetDummy` 跑通自动化验证，再在 2–3 款不同引擎真实 Galgame 上验证；若仅提供 1 款则标明覆盖范围不足），实测 `OffscreenAndHideTaskbar` 与 `ZBottomAndHideTaskbar` 下的持续出帧、四项独立去黄框状态（API 可用 / 授权结果 / 属性设置 / 实观消失）、`ITaskbarList::DeleteTab` 与 `WS_EX_TOOLWINDOW` 副作用、老板键先停 WGC 再 `SW_HIDE`/`SW_MINIMIZE` 及恢复后重建首帧超时检测，以及独立控制进程真实强杀后的磁盘日志恢复。
   - **区分诊断与性能**：利用 Dummy 移动色块/计数器在独立诊断跑批中验证真实画面内容变化（区分回调到达、内容变化、重复帧、黑帧），与正式零回读性能跑批严格分离。
   - **过闸标准（Pass）**：Phase 0 原型连续运行 5 分钟（区别于后续 M1 核心验收的 10 分钟）内活跃画面持续更新无永久冻帧，记录 `FirstFrameLatencyMs`、`LastFrameToEndGapMs`、`LongestNoFrameStreakMs` 及恢复后连续出帧数据（量化阈值**待 Phase 0 实测评审定线**）；老板键隐藏恢复后 WGC 在超时内稳定重建；解绑及真实跨进程崩溃重启后窗口与音频完整复原。
   - **降级处理（Degrade，不阻断 M1）**：个别引擎 `Offscreen` 停帧但 `ZBottom` 正常、`WS_EX_TOOLWINDOW` 降级为 `DegradedNoEffect`、或去黄框因系统/授权/非打包身份降级 → 记入规则并明确告知用户。
   - **阻断条件（Block M1）**：所有基准引擎在全部非侵入收纳策略下均冻帧或异常，或老板键恢复后 WGC 无法稳定恢复出帧 → 阻断 M1，重审收纳/捕获方案。

2. **Spike 2（WPF 顶层 `WS_EX_LAYERED` + 子 `HwndHost` D3D11 SwapChain 合成）**
   - **验证内容**：在实机 Win10/11 下测试顶层无边框 `AllowsTransparency=False` WPF 窗口启用 `WS_EX_LAYERED` 后，50 次 30Hz `SetLayeredWindowAttributes` 透明度渐变（`92% ↔ 10%`）、穿透开关切换与 `WDA_EXCLUDEFROMCAPTURE` 下子 `HwndHost` D3D11 SwapChain 的视觉表现。**防录屏开启态与视觉合成验证分开执行**；鼠标穿透须由**底层测试窗口实际收到点击记录**证明；GPU 回读按“代码边界 / 经自证有效的真实运行期计数器 / 自有环境单帧图形抽检（冲突或未做标 `NotExecuted`）”三类分别报告。
   - **过闸标准（Pass）**：`PresentErrorCount == 0` 仅作必要非充分条件，须结合独立视觉合成抽检验证 50 轮渐变与切换无黑屏/白闪/残留花屏、底层窗口 100% 收到穿透点击且焦点未丢失、零回读跑批中真实回读计数器 `== 0`。
   - **降级与调整（Pivot before M1）**：若 `HwndHost + FLIP_DISCARD` 出现黑闪或穿透异常，立即在 Spike 2 中对照实测 `DirectComposition` 视觉绑定或 `D3DImage` 方案；只有选定渲染路径通过零黑闪验证才放行 M1。
   - **阻断条件（Block M1）**：若 WPF 宿主下所有硬件合成子路径均无法同时满足 30Hz 透明渐变、穿透与零黑闪 → 阻断方案 1，回退评估方案 2（纯 Win32 + D3D11/DirectComposition）。

3. **Spike 3（后台输入、多 DPI 坐标逆映射与实验性 Tier 2）**
   - **验证内容**：分别记录数学坐标模拟、窗口实际 DPI 与真实多显示器场景（单屏机明确标 `NotExecuted`）。批量自动化测试严格限定在 `SpikeTargetDummy`；真实游戏仅使用用户确认的目标窗口与安全可重复场景。严格区分 `PostMessage` API 返回成功、Dummy 实际收到消息、真实游戏实际生效（`Success` / `Failed` / `WrongResponse` / `Undeterminable` + `FocusChanged`）。实验性 Tier 2 仅在用户单独确认后在安全目标上验证。
   - **过闸标准（Pass — Tier 1）**：基准引擎在不切换前台窗口的情况下，记录真实推进与坐标点击的实际响应统计与像素偏差，量化过闸阈值**待 Phase 0 实测评审定线**；所有验证结果均按独立运行批次目录保存并脱敏，模拟通过绝不等同于真实游戏通过。
   - **实验能力裁定（Tier 2）**：Tier 2 仅在实测满足“激活校验失败时 0 次发键”且焦点归还率与视觉表现符合预期（并声明前台竞争时间窗边界）时，才纳入 M2 实验性能力；否则从 M2 移除（不阻断 M1）。
   - **阻断条件（Block M1）**：若全部基准引擎连基础推进与点击均不可控，需调整基准游戏清单或输入策略后再进 M1。

- **`StowStrategy` 默认策略（Phase 0 实测修订）**：默认采用 **`ZBottomAndHideTaskbar`**（Phase 0 Spike 1 证实 Win11 Build 26300 DWM 对移出屏外的 GDI/WinForms 窗口会冻结出帧至 1 帧，而 `ZBottom` 保持连续出帧且老板键恢复仅 17–18ms）；`OffscreenAndHideTaskbar` 保留为按游戏 Profile 可切换选项，待真机 Galgame 实测按引擎选用。
- **Phase 0 实测结项记录（2026-12-28）**：
  - 权威批次：[`docs/superpowers/spikes/runs/20261228-phase0-final/phase0-gate-report.md`](../spikes/runs/20261228-phase0-final/phase0-gate-report.md)；自动化回归：全方案 10 工程 0 警告 0 错误，`GhostGal.SpikeCommon.Tests` 28/28、`GhostGal.SpikeWin32.Tests` 21/21（经外部独立会话二次核验通过）。
  - 关键底层裁决已固化进 M1：`NativeOverlayWindowHost`（纯 Win32 `WS_EX_LAYERED` 顶层 + 子 WPF + 子 D3D11 `DirectComposition`）、`ShellTaskbarTabController`（写 `Intent` 前只读 `HrInit()` 探测 + 结构化 COM HRESULT 诊断）、单锁 `CallbackPauseBarrier`、`PER_MONITOR_AWARE_V2` `PostMessage` 包装。
  - **延后至 M1 实机验收的未执行门控项（用户已批准先行启动 M1 正式开发）**：1–3 款真实 Galgame 连续 5–10 分钟捕获与输入实测、人工目视去黄框与 `WDA_EXCLUDEFROMCAPTURE` 会议/OBS 实测、Release 版 Private Working Set 内存基线校准、以及多屏跨 DPI 实测。

### 里程碑拆分
- **M1（核心视觉投影 MVP）**：进程选择器 + 基准引擎附着/收纳 + 预写恢复日志与身份校验恢复 + WGC/D3D11 零拷贝投影 + 置顶守护/穿透/30Hz 光标躲避 + 老板键状态矩阵 + WASAPI 进程静音 + 基础推进/隐身热键。
- **M2（隐蔽增强与游戏伴侣完整版）**：可选 ROI 裁切编辑器 + `FullVisual`/`CroppedStrip` 切换 + 防录屏开关与状态反馈 + 三套单手热键预设/录键/冲突检测 + 四角瞬移/多屏 + Per-Game Profile（含分模式几何与自定义按键绑定）+（若 Spike 3 通过）实验性 Tier 2 纯键盘回退。
- **M3（层级 2 OCR + 异步翻译 + 伪装皮肤）**：8Hz ROI 差分采样与稳态防抖 + WinRT OCR + ONNX PP-OCR 模型管理/懒加载/空闲释放 + OpenAI 兼容/DeepL/Ollama 异步翻译管线与多维缓存 + 3 套伪装皮肤 + 本地台词历史 + Peek Visual 闪看点选。
- **M4（`v0.4.0` 体验深化与加固，2026-12-30）**：同屏角色名+对话区双 ROI 框选、虚拟化 200 条可搜索可导出 `.txt` 历史抽屉、伪装字号/行距与自定义假标题/状态栏、自建 DeepLX/自定义反代支持、DPAPI 损坏取证备份、WinRT 解析语言标签、DXGI 4-bpp 守卫、600ms 翻页快探窗与 0 警告单文件发布（详见 `docs/superpowers/m4/m4-verification-report.md`）。

### 核心需求验收表（Acceptance Criteria）

| 验收项 | 所属阶段 | 触发条件 | 成功判据 | 失败状态与支持边界 | 验证方式 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **零拷贝投影与帧连续性** | Phase 0 / M1 | 附着基准引擎游戏并按选定策略收纳 | 悬浮窗持续刷新无冻帧，D3D11 管线无 CPU 回读，关闭原游戏时优雅解绑 | 若游戏在移出屏外停帧，自动提示切换 `ZBottom` 或 `KeepInPlace` | 基准游戏实机连续运行 10 分钟观察帧率与资源计数器 |
| **穿透、躲避与置顶守护** | M1 | 在无边框主游戏上方开启穿透锁定 | 鼠标点击直穿主游戏；普通光标靠近虚化、FPS 锁视角暂停躲避；主游戏抢焦时自动重申置顶不抢焦 | 独占全屏或管理员权限主游戏触发退避并弹出 UIPI/全屏提示 | 单元测试 `DodgeAnimator`/`TopmostGuard` + 实机无边框游戏联测 |
| **老板键确定性隐藏与静音** | M1 | 任意收纳策略下按老板键 | 悬浮窗隐身、目标游戏音频静音（主游戏/系统有声）、WGC 停止回调；`ZBottom` 原窗同步 `SW_HIDE`/`SW_MINIMIZE`；再次按键恢复原态 | `KeepInPlace` 未勾同步藏窗时界面明确提示原窗仍可见 | 实机在三种收纳策略下逐一测试播放语音 + 切屏/共享场景 |
| **写前日志与身份校验恢复** | M1 | 正常退出、模拟异常、任务管理器强杀后重启 | 强杀后重启能识别匹配进程并一键恢复坐标/样式/任务栏/音量；若原游戏已关或 PID/HWND 被其他程序复用，绝不误写回 | 仅承诺单进程重启恢复与托盘手动恢复，不承诺强杀瞬间自动恢复 | 自动化单测日志状态机与指纹不匹配拦截 + 实机强杀重启测试 |
| **防录屏排除（有限边界）** | M2 | 开启防录屏开关 | `SetWindowDisplayAffinity` 返回成功；在实测的系统截屏与指定会议共享软件中 `ghost-gal` 悬浮窗不可见 | API 失败时显示告警徽标；文档明确排除采集卡/内核监控/未隐藏原窗 | 实机用系统截图工具、OBS 桌面捕获与会议共享逐项记录结果 |
| **后台推进与坐标点击** | Phase 0 / M1 / M2 | 穿透/解锁状态下按热键推进或在悬浮窗点选 | Tier-A 基准游戏在不切离主游戏/办公窗的前提下正确翻页、滚轮回看、点击命中按钮（含 125%/150% DPI） | 非兼容引擎不响应 `PostMessage` 时提示调整 Profile 或使用实验性 Tier 2 键盘回退 | `LayoutMath` 坐标逆映射单测 + 基准游戏多 DPI 实测 |
| **事件驱动 OCR 与内存回收** | M3 | 切入 `TextDisguise` 并完成 ROI 框选 | 静止台词期间 OCR 触发 0 次；翻页停稳后准确提取横排中/日台词；离开文本模式或老板键隐藏 60s 后 ONNX 会话释放、工作集回落 | 缺失 WinRT 语言包或 ONNX 模型未下载时给出明确引导；不支持竖排/NVL | 基准汉化 + 生肉 ADV 样本实测延迟、识别率与内存曲线 |
| **异步翻译与多维缓存** | M3 | 生肉模式连续快速翻页 + 回看旧台词 | 快翻时旧请求被取消不闪烁错位；相同文本在相同上下文/模型下秒命中缓存；切换模型/提示词/上下文后不误命中旧译文 | 网络超时/Key 错误在状态条温和提示并保留原文，不阻塞主界面 | 单元测试 `TranslationCoordinator` 取消与多维缓存键 + 实机联调 |

---

## 8. 留给实现阶段决定的细节（Left to the Builder）

以下实现细节不在设计文档中锁死，由详细实施计划与编码阶段确定：
- 具体 NuGet 包精确版本号及 D3D11 绑定选型（如 `Vortice.Direct3D11` + `Vortice.DXGI` 或其他薄封装）。
- 轻量图像裁剪/下采样前处理实现（优先纯 `Span<byte>` / `SkiaSharp` / `System.Drawing`，避开 OpenCvSharp 的 30MB+ 体积开销）。
- DI 容器选型与 MVVM 工具库（如 `CommunityToolkit.Mvvm`）。
- WPF 控件样式细节（轻量自绘暗黑玻璃主题对齐 `ghost-tv` 或轻量现代样式库）。
- 测试框架（`xUnit` / `NUnit`）与最终打包分发工具（Inno Setup / Velopack / 便携 zip）。
