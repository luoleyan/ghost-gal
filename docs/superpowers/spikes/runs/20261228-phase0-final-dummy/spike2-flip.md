# Spike 2 Report — WPF Layered + D3D11 (FlipDiscard)

- **RunId**: `20261228-phase0-final-dummy` | **Target**: `Dummy` (GhostGal.SpikeTargetDummy.exe) | **DPI**: `144`
- **OS / Runtime / GPU**: `Microsoft Windows NT 10.0.26300.0` | `.NET 10.0.16` | `AMD Radeon RX 9070 XT`
- **Overall Verdict**: **Blocked**

## 1. Formal Zero-Readback 50-Cycle 30Hz Alpha Ramp
- Cycles Completed: `50/50` | Presents: `242` | PresentErrors: `0`

## 2. Three-Bucket GPU->CPU Readback Evidence
1. **Code Boundary**: **Pass** — D3D11StageHost contains zero ResourceUsage.Staging textures and zero CopyResource/Map calls.
2. **Runtime Counter**: **Pass** — `StagingReadbackCount=0`, `TrackerSelfTestVerified=True`
3. **Single-Frame Graphics Tooling**: **NotExecuted** — NotExecuted in automated CLI run; RenderDoc/PIX single-frame capture is restricted strictly to self-owned SpikeTargetDummy only (never real games or protected processes).

## 3. Click-Through & Independent Visual Composition
- **Click-Through**: **Blocked** (`Sent=3`, `UnderlyingDummyReceived=0`, `OverlayStoleFocus=False`)
- **Diagnostic Visual Composition (WDA=OFF)**: **Pass** — Desktop BitBlt stage samples (WDA=OFF): sampled=10, black=0, meanLuma=[98,89,80,89,82,90,78,86,78,87]
- **WDA_EXCLUDEFROMCAPTURE (Separate Pass)**: API=**Pass** (`Succeeded=True`), Actual Capture Observation=`NotExecuted (requires human verification with Snipping Tool / OBS / meeting software)`

## 4. Performance Snapshot (Segmented)
- Startup Peak Working Set: `144.97 MB`
- Ramp Peak Working Set: `148.14 MB`
- Steady Mean Working Set: `146.39 MB`
- Steady Multi-Core CPU%: `0.49%` | Ramp Single-Core Peak CPU%: `16.88%`

## 5. Notes
- Click-Through HitTest at (516,443) resolved to: UnderlyingDummy (OverlayRect=210,210..990,780; UnderRect=100,100..822,676).
- PresentErrorCount==0 is necessary but NOT sufficient; Pass C independently verified composited desktop pixels over the stage region across 10 fade-restore cycles.
- WDA_EXCLUDEFROMCAPTURE actual capture exclusion in Snipping Tool / OBS / meeting share requires manual desktop confirmation (marked NotExecuted).
- Dummy visual validation does NOT substitute for real borderless host game + real Galgame verification.
