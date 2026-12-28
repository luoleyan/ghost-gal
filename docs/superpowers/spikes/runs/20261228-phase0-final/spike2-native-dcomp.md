# Spike 2 Report — NativeWin32+WpfChild+DirectComposition

- **RunId**: `20261228-phase0-final` | **Target**: `Dummy` (GhostGal.SpikeTargetDummy.exe) | **DPI**: `144`
- **OS / Runtime / GPU**: `Microsoft Windows NT 10.0.26300.0` | `.NET 10.0.16` | `AMD Radeon RX 9070 XT`
- **Overall Verdict**: **Pass**

## 1. Formal Zero-Readback 50-Cycle 30Hz Alpha Ramp
- Cycles Completed: `50/50` | Presents: `242` | PresentErrors: `0`

## 2. Three-Bucket GPU->CPU Readback Evidence
1. **Code Boundary**: **Pass** — NativeLayeredOverlayHost contains zero ResourceUsage.Staging textures and zero CopyResource/Map calls.
2. **Runtime Counter**: **Pass** — `StagingReadbackCount=0`, `TrackerSelfTestVerified=True`
3. **Single-Frame Graphics Tooling**: **NotExecuted** — NotExecuted in automated CLI run; RenderDoc/PIX single-frame capture is restricted strictly to self-owned SpikeTargetDummy only (never real games or protected processes).

## 3. Click-Through & Independent Visual Composition
- **Click-Through**: **Pass** (`Sent=3`, `UnderlyingDummyReceived=3`, `OverlayStoleFocus=False`)
- **Diagnostic Visual Composition (WDA=OFF)**: **Pass** — Desktop BitBlt stage samples (WDA=OFF): sampled=10, black=0, highLuma=[74,82,79,69,76,72,83,76,84,79]
- **WDA_EXCLUDEFROMCAPTURE (Separate Pass)**: API=**Pass** (`Succeeded=True`), Actual Capture Observation=`NotExecuted (requires human verification with Snipping Tool / OBS / meeting software)`

## 4. Performance Snapshot (Segmented)
- Startup Peak Working Set: `138.88 MB`
- Ramp Peak Working Set: `141.83 MB`
- Steady Mean Working Set: `140.18 MB`
- Steady Multi-Core CPU%: `0.49%` | Ramp Single-Core Peak CPU%: `33.67%`

## 5. Notes
- NativeLayered SetClickThroughDiag: lwa=True, afterSetLong=0x80800A8, afterSwp=0x80800A8, alphaApiFailures=0, BG_HitTest=UnderlyingDummy.
- Architectural finding: Standard WPF <Window AllowsTransparency=False> rejects WS_EX_LAYERED on SetWindowLongPtr (SetLayeredWindowAttributes fails with Win32 err 87, breaking both alpha dodge and OS click-through). Using a plain Win32 WS_EX_LAYERED top-level HWND hosting a child WPF HwndSource (chrome/text skins) + child D3D11 SwapChain (stage) — identical to ghost-tv — fixes both cleanly.
- Alpha visual transition check (alpha=26 vs alpha=235 desktop BitBlt): lowLuma=[87,101,88,82,99,88,101,95,103,90], highLuma=[74,82,79,69,76,72,83,76,84,79].
- WDA_EXCLUDEFROMCAPTURE actual capture exclusion in Snipping Tool / OBS / meeting share requires manual desktop confirmation (marked NotExecuted).
