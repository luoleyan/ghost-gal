# GhostGal Phase 0 Feasibility Spikes Implementation Plan (Revised)

> **Execution Mode:** Native (inline sequential execution Task 1 → Task 2 → Task 3 → Task 4 → Task 5, with milestone reports at Node A / Node B / Node C). No Git initialization or Git write commands are authorized in this run.

**Goal:** Build, test, and run the three Phase 0 feasibility spikes (`Spike 1: WGC + Stowing + Boss Key + Real Crash Recovery`, `Spike 2: WPF WS_EX_LAYERED + Child D3D11 SwapChain + Independent Visual & Click-Through Verification`, `Spike 3: Multi-DPI PostMessage + Experimental Tier 2 Keyboard Guard + Batch Gate Report`) plus WASAPI audio isolation tests, producing immutable, sanitized batch evidence under `docs/superpowers/spikes/runs/<run-id>/` before freezing M1.

**Architecture:** All Phase 0 code is strictly isolated inside `spikes/` under `spikes/GhostGal.Spikes.sln` targeting **`net10.0-windows10.0.26100.0`** with **`SupportedOSPlatformVersion=10.0.19041.0`** (built using the existing `.NET 11.0.101` SDK and `.NET 10.0.16` Desktop Runtime without installing system SDKs). Pure logic (`GhostGal.SpikeCommon`), zero-injection Win32/COM/WASAPI helpers (`GhostGal.SpikeWin32`), shared WGC capture (`GhostGal.SpikeCapture`), an animated/audio-capable cross-process test target (`GhostGal.SpikeTargetDummy`), a dedicated crash-fault-injection controller (`GhostGal.SpikeCrashController`), and the three Spike harnesses compile cleanly and write timestamped per-batch results.

**Tech Stack:** C#, `.NET 10 LTS` (`net10.0-windows10.0.26100.0`, `SupportedOSPlatformVersion=10.0.19041.0`), WPF (`UseWPF`), `Microsoft.Windows.CsWin32` (`0.3.382`), `Vortice.Direct3D11` / `Vortice.DXGI` / `Vortice.D3DCompiler` (`3.9.0`), Windows Graphics Capture (`Windows.Graphics.Capture`), WASAPI (`IAudioSessionManager2` / `ISimpleAudioVolume`), `xUnit` (`2.9.3`). *(Exact restored versions recorded in batch report upon verification.)*

**Spec:** `docs/superpowers/specs/2026-12-28-ghost-gal-design.md` (Revised Phase 0 Spike Baseline)

---

## Global Constraints

- **Target framework & OS support:** Compile TFM `net10.0-windows10.0.26100.0`, `<SupportedOSPlatformVersion>10.0.19041.0</SupportedOSPlatformVersion>`. Do NOT install system SDKs/tools or modify system DPI/security/environment variables. Set `$env:DOTNET_CLI_TELEMETRY_OPTOUT="1"` per shell command if needed.
- **Git & scope boundary:** NO `git init`, `git add`, `git commit`, `git push`, `merge`, `rebase`, or PRs. NO M1 production modules outside `spikes/`.
- **Zero-injection policy:** NO DLL injection, NO DirectX/Vulkan hooking, NO `ReadProcessMemory`, NO cross-process `GWLP_HWNDPARENT`, NO `WH_KEYBOARD_LL`/`WH_MOUSE_LL`, NO `GetAsyncKeyState` polling, NO attaching RenderDoc/PIX to real games or third-party protected processes.
- **WGC Borderless four-way verification:** Always separately record (1) `ApiAvailable`, (2) `AccessStatus` (`GraphicsCaptureAccess.RequestAccessAsync(Borderless)`), (3) `PropertySetSucceeded` (write + read-back), and (4) `VisualBorderObservedAbsent` (`NotExecuted` in automated dummy runs). Gracefully degrade when unsupported/denied; never bypass OS authorization.
- **Staged write-ahead recovery & identity rules:**
  - Every mutable attribute (`TaskbarTab`, `AltTabExStyle`, `WindowBounds`, `BossKeyVisibility`, `AudioMute`) transitions `None → Intent → Applied → Restored` (plus `NotApplicable`, `DegradedNoEffect`, `RestoreUncertain`).
  - **Refuse new attach/stow** if an unresolved `active-session.json` already exists on disk!
  - Distinguish 4 identity verification results: `IdentityMatched`, `TargetProcessConfirmedExited`, `ProcessAliveHwndMismatch`, `IdentityUnverifiable`.
  - Delete `active-session.json` ONLY when all attributes reach safe terminal states (`Restored` / `NotApplicable` / verified `DegradedNoEffect`) OR `TargetProcessConfirmedExited`. **Retain journal** on `ProcessAliveHwndMismatch`, `IdentityUnverifiable`, `Intent`, `Applied`, or `RestoreUncertain`!
  - Normal Un-Boss restores `PreBossState` (never overriding mid-boss user edits); Detach/Exit/Crash Recovery restores `OriginalSnapshot`.
- **Safe process termination:** Fault-injection crash tests ONLY terminate dedicated test processes explicitly spawned by the test suite (`SpikeCrashController` / `SpikeTargetDummy`), NEVER real games, office apps, or any other user process.
- **Strict separation of diagnostic sampling vs zero-readback performance runs:** Diagnostic frame-content verification (checking moving bar / non-black / non-duplicate pixels) and diagnostic visual composition checks MUST run in a separate pass from the formal zero-readback performance pass.
- **Immutable sanitized batch evidence:** Every execution writes into its own batch directory `docs/superpowers/spikes/runs/<run-id>/` with 4-state verdicts (`Pass`, `Degraded`, `Blocked`, `NotExecuted`), redacted paths/no secrets/no unrelated window titles. `GateReportAggregator` aggregates ONLY the specified `--run-dir`.
- **Real-game honesty:** Automated Dummy tests NEVER count as real Galgame pass; single real-game pass does NOT generalize to all games on that engine.

## Review Focus

1. **Crash between OS mutation and `Applied` write (plus `RestoreUncertain` vs `DegradedNoEffect` cleanup & unresolved-journal overwrite guard):** Crashing after a Win32/WASAPI call succeeds while the journal still shows `Intent` must still trigger idempotent diff restoration against `OriginalSnapshot`; `CanDeleteJournal` must return `false` for `Intent`, `Applied`, `RestoreUncertain`, `ProcessAliveHwndMismatch`, or `IdentityUnverifiable`; and starting a new stow when an unresolved journal exists must be rejected instead of overwriting it. -> *Pinned in Task 1 unit tests & Task 2 real cross-process crash tests.*
2. **4-way identity verification (never blindly deleting journal on live mismatch or unreadable identity):** Only `TargetProcessConfirmedExited` clears an unrecovered journal without restoring; if the original process is still alive with a rebuilt/mismatched HWND (`ProcessAliveHwndMismatch`) or identity cannot be read (`IdentityUnverifiable`), recovery must refuse blind writeback AND retain the journal. -> *Pinned in Task 1 & Task 2 tests.*
3. **Letterbox & cropped clicks under mixed DPI:** Clicking inside aspect-fit letterbox bars must return `null` (never clamping to edge pixels); interior clicks under 100%/125%/150% DPI must map to exact client pixels within `<= 1px` rounding error. -> *Pinned in Task 1 & Task 5 tests.*
4. **Boss Key mid-session user overrides, pre-existing muted/hidden target & crash during `BossHidden`:** Un-bossing restores `PreBossState` without unmuting originally-muted audio or re-stowing a manually surfaced window; crashing during `BossHidden` (real child-process kill!) restores `OriginalSnapshot` in a fresh controller process. -> *Pinned in Task 1 & Task 2 real cross-process crash tests.*
5. **Tier 2 `SendInput` activation failure zero-key guard + WASAPI cross-process isolation:** Failed `SetForegroundWindow` must send **0** keys; muting Dummy A via WASAPI must leave originally-muted state respected, handle missing/disappeared sessions gracefully, and leave Dummy B's audio session completely untouched. -> *Pinned in Task 2 & Task 5 tests.*

---

## File Structure

```text
ghost-gal/
├── .gitignore
├── docs/superpowers/
│   ├── specs/2026-12-28-ghost-gal-design.md
│   ├── plans/2026-12-28-phase0-spikes.md
│   └── spikes/runs/<run-id>/                                   # Immutable per-batch JSON & Markdown artifacts
└── spikes/
    ├── GhostGal.Spikes.sln
    ├── Directory.Build.props                                   # Shared TFM net10.0-windows10.0.26100.0 + SupportedOSPlatformVersion=10.0.19041.0 + locked versions
    ├── GhostGal.SpikeCommon/                                   # Pure logic (0 Win32/WPF deps)
    │   ├── Geometry/NormalizedRect.cs
    │   ├── Geometry/CoordinateMapper.cs
    │   ├── Recovery/RecoveryModels.cs
    │   ├── Recovery/RecoveryStateMachine.cs
    │   ├── Recovery/RecoveryJournalStore.cs
    │   └── Telemetry/SpikeMetrics.cs                           # Frame stats, Verdicts, Sanitizer, Batch RunId, Report Schemas
    ├── GhostGal.SpikeCommon.Tests/
    │   ├── CoordinateMapperTests.cs
    │   ├── RecoveryStateMachineTests.cs
    │   ├── RecoveryJournalStoreTests.cs
    │   └── SpikeMetricsTests.cs
    ├── GhostGal.SpikeWin32/                                    # CsWin32 & WASAPI native interop
    │   ├── NativeMethods.txt / NativeMethods.json
    │   ├── TargetWindowInspector.cs                            # 4-way identity classification, OriginalWindowSnapshot, UIPI probe
    │   ├── TargetWindowStower.cs                               # Offscreen/ZBottom stow, DeleteTab, WS_EX_TOOLWINDOW read-back, Boss Key, crash-hooked steps
    │   ├── WasapiSessionAudio.cs                               # Multi-session per-PID ISimpleAudioVolume + isolation + error boundaries
    │   └── SpikeInputForwarder.cs                              # Tier 1 PostMessage + Experimental Tier 2 verified keyboard SendInput
    ├── GhostGal.SpikeTargetDummy/                              # Animated + controllable default-muted WASAPI audio + input logger + --reject-toolwindow
    │   └── Program.cs
    ├── GhostGal.SpikeCrashController/                          # Dedicated fault-injection child controller for real cross-process crash-recovery tests
    │   └── Program.cs                                          # Executes stow/boss/restore with --failfast-at=<point> OR --recover-only=<journal>
    ├── GhostGal.SpikeWin32.Tests/                              # Cross-process integration + REAL crash recovery + WASAPI isolation tests
    │   ├── DummyProcessFixture.cs
    │   ├── TargetWindowStowerTests.cs
    │   ├── RealCrashRecoveryTests.cs                           # Kills SpikeCrashController at 5 fault points, recovers in fresh process
    │   ├── WasapiSessionAudioTests.cs                          # Mute/unmute, pre-muted, no-session, disappeared-session, 2nd-process isolation
    │   └── SpikeInputForwarderTests.cs                         # Cross-process PostMessage coords/keys/wheel + Tier 2 zero-leak
    ├── GhostGal.SpikeCapture/                                  # Shared WGC -> Vortice ID3D11Texture2D capture + thread-safe lifecycle
    │   └── WgcCaptureSession.cs                                # 4-way Borderless probe, Pause barrier, Resume timeout, FramePool lifecycle
    ├── GhostGal.Spike1.WgcStow/                                # Spike 1: Baseline, Offscreen, ZBottom, BossKey (pause->hide->restore->resume), Diagnostic vs Zero-Readback
    │   └── Program.cs
    ├── GhostGal.Spike2.WpfD3D11/                               # Spike 2: WPF WS_EX_LAYERED + D3D11 SwapChain (flip|dcomp) + tracked ReadbackTracker + visual/click-through tests
    │   ├── app.manifest
    │   ├── Shaders/CropBlit.hlsl
    │   ├── D3D11ReadbackTracker.cs                             # Real tracked wrapper proving StagingReadbackCount increments on readback and stays 0 in formal run
    │   ├── D3D11StageHost.cs
    │   ├── OverlayWindowInterop.cs
    │   ├── MainWindow.xaml / MainWindow.xaml.cs
    │   └── App.xaml / App.xaml.cs
    └── GhostGal.Spike3.InputDpi/                               # Spike 3: Multi-DPI input + Tier 2 experimental guard + Batch GateReportAggregator
        ├── app.manifest
        ├── DpiContextProbe.cs
        ├── GateReportAggregator.cs
        └── Program.cs
```

---

### Task 1: Environment Baseline & Pure Spike Logic (`GhostGal.SpikeCommon` + Unit Tests)

**Files:**
- Create: `.gitignore`
- Create: `spikes/Directory.Build.props`
- Create: `spikes/GhostGal.Spikes.sln`
- Create: `spikes/GhostGal.SpikeCommon/GhostGal.SpikeCommon.csproj`
- Create: `spikes/GhostGal.SpikeCommon/Geometry/NormalizedRect.cs`
- Create: `spikes/GhostGal.SpikeCommon/Geometry/CoordinateMapper.cs`
- Create: `spikes/GhostGal.SpikeCommon/Recovery/RecoveryModels.cs`
- Create: `spikes/GhostGal.SpikeCommon/Recovery/RecoveryStateMachine.cs`
- Create: `spikes/GhostGal.SpikeCommon/Recovery/RecoveryJournalStore.cs`
- Create: `spikes/GhostGal.SpikeCommon/Telemetry/SpikeMetrics.cs`
- Test: `spikes/GhostGal.SpikeCommon.Tests/GhostGal.SpikeCommon.Tests.csproj`
- Test: `spikes/GhostGal.SpikeCommon.Tests/CoordinateMapperTests.cs`
- Test: `spikes/GhostGal.SpikeCommon.Tests/RecoveryStateMachineTests.cs`
- Test: `spikes/GhostGal.SpikeCommon.Tests/RecoveryJournalStoreTests.cs`
- Test: `spikes/GhostGal.SpikeCommon.Tests/SpikeMetricsTests.cs`

**Interfaces:**
- Consumes: None.
- Produces:
  - `NormalizedRect`, `PixelSize`, `PixelPoint`, `PixelRect`, `CoordinateMapper.MapOverlayToTargetClient(...) -> PixelPoint?`
  - `MutationStage` (`None`, `Intent`, `Applied`, `Restored`, `NotApplicable`, `DegradedNoEffect`, `RestoreUncertain`)
  - `MutationKey` (`TaskbarTab`, `AltTabExStyle`, `WindowBounds`, `BossKeyVisibility`, `AudioMute`)
  - `IdentityVerificationStatus` (`IdentityMatched`, `TargetProcessConfirmedExited`, `ProcessAliveHwndMismatch`, `IdentityUnverifiable`)
  - `SpikeVerdict` (`Pass`, `Degraded`, `Blocked`, `NotExecuted`)
  - `TargetIdentityFingerprint`, `OriginalWindowSnapshot`, `PreBossState`, `RecoveryJournal`
  - `RecoveryStateMachine`: `EvaluateIdentity(...)`, `GetKeysRequiringRestore(...)`, `CanDeleteJournal(RecoveryJournal, IdentityVerificationStatus)`, `ComputeUnbossAudioRestore(...)`, `ComputeUnbossWindowRestore(...)`
  - `RecoveryJournalStore`: `WriteAtomic(...)`, `EnsureNoUnresolvedJournal(...)`, `TryLoad(...)`, `TryDeleteIfSafe(...)`
  - `SpikeMetricsCalculator`: `ComputeFrameTimeline(IReadOnlyList<long> timestampsMs, long startMs, long endMs) -> FrameTimelineStats` (returns `FirstFrameLatencyMs`, `TotalFrames`, `AverageFps`, `MaxFrameGapMs`, `LastFrameToEndGapMs`, `LongestNoFrameStreakMs`), `PathSanitizer.SanitizePath(string?)`, and strongly-typed `Spike1BatchReport`, `Spike2BatchReport`, `Spike3BatchReport`, `WgcBorderlessProbeResult`.

- [ ] **Step 1: Create `.gitignore`, `Directory.Build.props` (`net10.0-windows10.0.26100.0` + `SupportedOSPlatformVersion=10.0.19041.0`), `GhostGal.Spikes.sln`, and project files; verify `.NET 10` restore & build with existing SDK**
- [ ] **Step 2: Write failing TDD unit tests (`CoordinateMapperTests`, `RecoveryStateMachineTests`, `RecoveryJournalStoreTests`, `SpikeMetricsTests`) covering Review Focus #1, #2, #3, #4**
- [ ] **Step 3: Run `dotnet test` to verify RED**
- [ ] **Step 4: Implement minimal `GhostGal.SpikeCommon` code**
- [ ] **Step 5: Run `dotnet test` to verify GREEN (0 failures, 0 warnings)**

---

### Task 2: Win32/WASAPI Helpers, Audio-Capable Dummy Target, Real Cross-Process Crash Recovery & WASAPI Tests (`GhostGal.SpikeWin32`, `SpikeTargetDummy`, `SpikeCrashController`, `GhostGal.SpikeWin32.Tests`)

**Files:**
- Create: `spikes/GhostGal.SpikeWin32/*` (`NativeMethods.txt/json`, `TargetWindowInspector.cs`, `TargetWindowStower.cs`, `WasapiSessionAudio.cs`, `SpikeInputForwarder.cs`)
- Create: `spikes/GhostGal.SpikeTargetDummy/*` (PerMonitorV2 WinForms target with moving color bar + frame counter + input logger + `--reject-toolwindow` + controllable default-muted WASAPI audio stream via `--audio-mode=muted-stream`!)
- Create: `spikes/GhostGal.SpikeCrashController/*` (CLI test controller supporting `--stow-and-crash=<faultPoint>` and `--recover-journal=<path>`)
- Test: `spikes/GhostGal.SpikeWin32.Tests/*` (`DummyProcessFixture.cs`, `TargetWindowStowerTests.cs`, `RealCrashRecoveryTests.cs`, `WasapiSessionAudioTests.cs`, `SpikeInputForwarderTests.cs`)

**Interfaces:**
- Consumes: All models, `RecoveryStateMachine`, `RecoveryJournalStore` from `GhostGal.SpikeCommon`.
- Produces:
  - `TargetWindowInspector`: `EnumerateCandidateWindows`, `EvaluateLiveIdentity(TargetIdentityFingerprint)`, `TryCaptureIdentity`, `TryCaptureSnapshot`, `IsLikelyElevatedMismatch`
  - `TargetWindowStower`: `Stow` (refuses overwrite if unresolved journal exists; optional `Action<string>? faultHook` for real crash-controller fault points), `EnterBossHidden`, `ExitBossHidden`, `RestoreFromJournal` (handles all 4 `IdentityVerificationStatus` branches cleanly; idempotent repeat execution!)
  - `WasapiSessionAudio`: `TryGetProcessAudioState(int pid)` (aggregates all active audio sessions for PID on default `eRender`/`eMultimedia`), `TrySetProcessMute(int pid, bool mute)`
  - `SpikeInputForwarder`: `SendPostMessageClick`, `SendPostMessageKey`, `SendPostMessageWheel`, `SendExperimentalTier2Key` (default off, activation verified before `SendInput`)

- [ ] **Step 1: Add `GhostGal.SpikeWin32` (`Microsoft.Windows.CsWin32` `0.3.382`), `GhostGal.SpikeTargetDummy`, `GhostGal.SpikeCrashController`, and `GhostGal.SpikeWin32.Tests` to solution and verify build/restore**
- [ ] **Step 2: Write failing integration tests covering:**
  - Normal stow & restore + `DegradedNoEffect` (`--reject-toolwindow`) + unresolved journal overwrite refusal
  - **4-way identity checks**: `TargetProcessConfirmedExited` cleans journal; `ProcessAliveHwndMismatch` & `IdentityUnverifiable` refuse blind writeback AND retain journal
  - **Real cross-process crash recovery** via `SpikeCrashController` (`Environment.FailFast` / kill on test controller ONLY) at 5 fault points (`AfterIntent`, `AfterMutateBeforeApplied`, `AfterApplied`, `DuringBossHidden`, `MidRecovery`), recovered by a fresh `SpikeCrashController --recover-journal` process, plus idempotent second recovery call
  - **WASAPI audio tests**: mute & unmute Dummy A, preserve originally-muted Dummy A, handle no-session Dummy, handle disappeared session on exit, and verify Dummy B's audio session is untouched
  - **Cross-process input**: `PostMessage` key/click/wheel received by Dummy with exact coordinates and 0 foreground switch; Tier 2 `SendInput` activation failure sends 0 keys
- [ ] **Step 3: Run tests to verify RED**
- [ ] **Step 4: Implement `GhostGal.SpikeWin32`, `SpikeTargetDummy`, and `SpikeCrashController`**
- [ ] **Step 5: Run full `dotnet test spikes/GhostGal.Spikes.sln` to verify GREEN (and confirm 0 orphaned test processes). Report **Node A** summary!**

---

### Task 3: Shared WGC Capture (`GhostGal.SpikeCapture`) & Spike 1 Harness (`GhostGal.Spike1.WgcStow`)

**Files:**
- Create: `spikes/GhostGal.SpikeCapture/GhostGal.SpikeCapture.csproj`
- Create: `spikes/GhostGal.SpikeCapture/WgcCaptureSession.cs`
- Create: `spikes/GhostGal.Spike1.WgcStow/GhostGal.Spike1.WgcStow.csproj`
- Create: `spikes/GhostGal.Spike1.WgcStow/Program.cs`

**Interfaces:**
- Consumes: `GhostGal.SpikeCommon`, `GhostGal.SpikeWin32`.
- Produces:
  - `WgcCaptureSession`: strict thread-safe lifecycle (`lock` + generation token + `ManualResetEventSlim` pause barrier confirming callback stopped before `EnterBossHidden`), 4-way `WgcBorderlessProbeResult` (`ApiAvailable`, `AccessStatus`, `PropertySetSucceeded`, `VisualBorderObservedAbsent`), `Resume(TimeSpan timeout)` with timeout error handling, clean `Dispose` of frames/textures/pool/session, and `TargetClosed` event.
  - `Spike1.WgcStow`: supports `--run-dir <batchDir>`, `--dummy-smoke`, `--diagnostic-content-check` (separate diagnostic pass verifying real changing pixels vs duplicates vs black frames on `SpikeTargetDummy`, strictly separated from the zero-readback pass!), `--pid <pid>`, `--title <substr>`, `--duration-sec <n>`, `--boss-hide-mode=hide|minimize`. Unified `try/finally` recovery on init failure, target close, cancellation, or unhandled exception. Writes `spike1-<target>.json` & `.md` into `<batchDir>`.

- [ ] **Step 1: Add `GhostGal.SpikeCapture` and `GhostGal.Spike1.WgcStow` (`Vortice.Direct3D11`/`Vortice.DXGI` `3.9.0`) to solution**
- [ ] **Step 2: Implement `WgcCaptureSession.cs` with explicit lifecycle/thread-safety contract & 4-way Borderless probe**
- [ ] **Step 3: Implement `Spike1.WgcStow/Program.cs` separating zero-readback timing run from diagnostic content-change run, and enforcing pause-before-hide / restore-before-resume with timeout**
- [ ] **Step 4: Build & run Spike 1 against `SpikeTargetDummy` (both zero-readback pass AND separate diagnostic content-change pass + both `SW_HIDE` and `SW_MINIMIZE` Boss Key modes) into a fresh batch dir; inspect JSON/MD output**

---

### Task 4: Spike 2 — WPF `WS_EX_LAYERED` + Child D3D11 SwapChain Harness (`GhostGal.Spike2.WpfD3D11`)

**Files:**
- Create: `spikes/GhostGal.Spike2.WpfD3D11/*` (`app.manifest`, `Shaders/CropBlit.hlsl`, `D3D11ReadbackTracker.cs`, `D3D11StageHost.cs`, `OverlayWindowInterop.cs`, `MainWindow.xaml/.cs`, `App.xaml/.cs`)
- Test: add `D3D11ReadbackTracker` self-test (in `GhostGal.SpikeWin32.Tests` or Spike 2 self-check) proving `StagingReadbackCount` increments to `>= 1` when a diagnostic readback occurs and remains `0` during formal zero-readback runs!

**Interfaces:**
- Consumes: `GhostGal.SpikeCommon`, `GhostGal.SpikeWin32`, `GhostGal.SpikeCapture`.
- Produces:
  - `D3D11ReadbackTracker`: wraps D3D11 staging texture creation / `CopyResource` / `CopySubresourceRegion` / `Map`, maintaining an authentic thread-safe `StagingReadbackCount` verified by self-test!
  - `D3D11StageHost : HwndHost`: supports `--swapchain=flip|dcomp`, renders WGC SRV via `CropBlit.hlsl` with **0 staging readbacks**, tracks `PresentCount`, `PresentErrorCount`, frame intervals.
  - `OverlayWindowInterop`: `InitLayeredWindow`, `SetAlpha`, `SetClickThrough`, `TrySetExcludeFromCapture`.
  - `Spike2.WpfD3D11`: runs (a) **formal zero-readback 50-cycle 30Hz alpha ramp (`92% ↔ 10%`) + real click-through probe verified by clicks recorded in underlying `SpikeTargetDummy` + focus-unchanged check + memory/CPU telemetry (startup peak, ramp peak, steady mean, multi-core % + single-core peak %)**, (b) **separate diagnostic visual-composition check** (with `WDA_EXCLUDEFROMCAPTURE` OFF) sampling rendered composition to detect black/blank frames independently of `PresentErrorCount`, and (c) **separate `WDA_EXCLUDEFROMCAPTURE` ON test** distinguishing API return value from actual capture observation (`NotExecuted` for meeting/OBS in automated run). Writes `spike2-<mode>.json` & `.md` into `<batchDir>`.

- [ ] **Step 1: Add `GhostGal.Spike2.WpfD3D11` (`Vortice.Direct3D11`/`Vortice.DXGI`/`Vortice.D3DCompiler` `3.9.0`) to solution**
- [ ] **Step 2: Implement `D3D11ReadbackTracker.cs` (+ self-test proving counter increments on readback), `Shaders/CropBlit.hlsl`, `D3D11StageHost.cs` (`flip` + `dcomp`), and `OverlayWindowInterop.cs`**
- [ ] **Step 3: Implement `MainWindow.xaml/.cs` with separated formal zero-readback pass, diagnostic visual-composition pass, underlying-Dummy click-through verification, and `WDA_EXCLUDEFROMCAPTURE` pass**
- [ ] **Step 4: Build & run Spike 2 automated Dummy verification (`--swapchain=flip`, and `--swapchain=dcomp` comparison if needed) into current batch dir; verify `StagingReadbackCount == 0` in formal pass (and `> 0` in tracker self-test), underlying Dummy click receipt, and sanitized JSON/MD output. Report **Node B** summary!**

---

### Task 5: Spike 3 — Multi-DPI Input Mapping, Experimental Tier 2 Guard & Batch Gate Report (`GhostGal.Spike3.InputDpi`)

**Files:**
- Create: `spikes/GhostGal.Spike3.InputDpi/GhostGal.Spike3.InputDpi.csproj`
- Create: `spikes/GhostGal.Spike3.InputDpi/app.manifest`
- Create: `spikes/GhostGal.Spike3.InputDpi/DpiContextProbe.cs`
- Create: `spikes/GhostGal.Spike3.InputDpi/GateReportAggregator.cs`
- Create: `spikes/GhostGal.Spike3.InputDpi/Program.cs`

**Interfaces:**
- Consumes: `GhostGal.SpikeCommon`, `GhostGal.SpikeWin32`.
- Produces:
  - `DpiContextProbe`: records sanitized OS Build/UBR, CPU/GPU model, monitor count & resolutions, window DPI (`GetDpiForWindow`), explicitly marking multi-monitor testing `NotExecuted` on single-monitor rigs.
  - `Spike3.InputDpi`: supports `--run-dir <batchDir>`, `--dummy-smoke` (20 keys + 10 mapped clicks + 5 wheel events + forced-failure Tier 2 zero-leak check, distinguishing API success vs Dummy actual receipt + pixel delta + focus check), safe interactive real-game mode (`--pid` / `--title`, single-step user-confirmed, NO blind bulk clicks), and `--aggregate-report --run-dir <batchDir>`.
  - `GateReportAggregator`: aggregates ONLY JSON results inside `<batchDir>` into `<batchDir>/phase0-gate-report.md` with explicit `Pass` / `Degraded` / `Blocked` / `NotExecuted` verdicts, sanitized paths, separated Dummy vs Real-Game sections, explicit list of unexecuted real-game/meeting/RenderDoc items, and pending real-game Phase 0 threshold sign-off table.

- [ ] **Step 1: Add `GhostGal.Spike3.InputDpi` to `spikes/GhostGal.Spikes.sln`**
- [ ] **Step 2: Implement `DpiContextProbe.cs`, `GateReportAggregator.cs`, and `Program.cs`**
- [ ] **Step 3: Build entire `spikes/GhostGal.Spikes.sln`, run ALL automated tests (`dotnet test`), run a clean end-to-end Dummy batch across Spike 1 + Spike 2 + Spike 3 into a fresh `docs/superpowers/spikes/runs/<run-id>/`, and run `--aggregate-report`**
- [ ] **Step 4: Perform independent final review of all Phase 0 artifacts & tests (via fresh reviewer subagent or exhaustive audit), fix any Critical/Important findings with RED→GREEN verification, and report **Node C** summary + pending real-game confirmation checklist!**
