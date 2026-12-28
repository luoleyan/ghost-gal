# Spike 1 Report — Dummy (GhostGal.SpikeTargetDummy.exe)

- **RunId**: `20261228-spike1-smoke`
- **Timestamp (UTC)**: `2026-12-28T09:20:49.9880231+00:00`
- **Target**: `Dummy` / `<REDACTED>\GhostGal.SpikeTargetDummy.exe`
- **OS / Runtime / GPU**: `Microsoft Windows NT 10.0.26300.0` | `.NET 10.0.16` | `AMD Radeon RX 9070 XT`
- **Overall Verdict**: **Blocked**

## 1. WGC Borderless Four-Way Probe
- `ApiAvailable`: `False`
- `AccessStatus`: `NotRun`
- `PropertySetSucceeded`: `False` (Readback: ``)
- `VisualBorderObservedAbsent`: `NotExecuted`
- Notes: Not started.

## 2. Strategy Frame Continuity (Formal Zero-Readback vs Diagnostic Content)
| Strategy | RunKind | Frames | AvgFPS | FirstFrameMs | MaxGapMs | LastToEndMs | LongestNoFrameMs | AltTabDegraded | ContentDiagnostic |
|---|---|---:|---:|---:|---:|---:|---:|---|---|

## 3. Boss Key Pause -> Hide -> Restore -> WGC Resume Cycles
| HideMode | PausedBeforeHide | CallbacksAfterPause | ResumeFirstFrameMs | TimedOut | PostResumeFrames | AudioRestored |
|---|---|---:|---:|---|---:|---|

## 4. Final Restore & Notes
- `FinalRestoreSucceeded`: `True`, `JournalDeletedAfterRestore`: `True`
- Summary: Journal already cleanly deleted.
- Note: Exception during Spike 1: UnauthorizedAccessException: 拒绝访问。 (0x80070005 (E_ACCESSDENIED))
- Note: Dummy pass validates mechanism only and does NOT substitute for real Galgame validation.
