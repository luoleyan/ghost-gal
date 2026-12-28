# Spike 2 Report — WPF Layered + D3D11 (FlipDiscard)

- **RunId**: `20261228-spike2-lwa-diag` | **Target**: `Dummy` (GhostGal.SpikeTargetDummy.exe) | **DPI**: `144`
- **OS / Runtime / GPU**: `Microsoft Windows NT 10.0.26300.0` | `.NET 10.0.16` | `AMD Radeon RX 9070 XT`
- **Overall Verdict**: **Blocked**

## 1. Formal Zero-Readback 50-Cycle 30Hz Alpha Ramp
- Cycles Completed: `50/50` | Presents: `236` | PresentErrors: `0`

## 2. Three-Bucket GPU->CPU Readback Evidence
1. **Code Boundary**: **Pass** — D3D11StageHost contains zero ResourceUsage.Staging textures and zero CopyResource/Map calls.
2. **Runtime Counter**: **Pass** — `StagingReadbackCount=0`, `TrackerSelfTestVerified=True`
3. **Single-Frame Graphics Tooling**: **NotExecuted** — NotExecuted in automated CLI run; RenderDoc/PIX single-frame capture is restricted strictly to self-owned SpikeTargetDummy only (never real games or protected processes).

## 3. Click-Through & Independent Visual Composition
- **Click-Through**: **Blocked** (`Sent=0`, `UnderlyingDummyReceived=0`, `OverlayStoleFocus=False`)
- **Diagnostic Visual Composition (WDA=OFF)**: **Pass** — Desktop BitBlt stage samples (WDA=OFF): sampled=10, black=0, meanLuma=[86,95,86,77,86,82,90,78,86,78]
- **WDA_EXCLUDEFROMCAPTURE (Separate Pass)**: API=**Pass** (`Succeeded=True`), Actual Capture Observation=`NotExecuted (requires human verification with Snipping Tool / OBS / meeting software)`

## 4. Performance Snapshot (Segmented)
- Startup Peak Working Set: `145.57 MB`
- Ramp Peak Working Set: `148.61 MB`
- Steady Mean Working Set: `146.81 MB`
- Steady Multi-Core CPU%: `0.23%` | Ramp Single-Core Peak CPU%: `12.77%`

## 5. Notes
- SetClickThroughDiag: lwa=False, afterSetLong=0x8000028, afterSwp=0x8000028, lastErr=87.
- HitTest(516,443): UI=UnderlyingDummy, BG=ChildD3D11Hwnd, ovEx=0x8000028, chEx=0x20.
- PresentErrorCount==0 is necessary but NOT sufficient; Pass C independently verified composited desktop pixels over the stage region across 10 fade-restore cycles.
- WDA_EXCLUDEFROMCAPTURE actual capture exclusion in Snipping Tool / OBS / meeting share requires manual desktop confirmation (marked NotExecuted).
- Dummy visual validation does NOT substitute for real borderless host game + real Galgame verification.
