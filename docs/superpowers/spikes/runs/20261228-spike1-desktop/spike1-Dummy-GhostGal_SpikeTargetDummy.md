# Spike 1 Report — Dummy (GhostGal.SpikeTargetDummy.exe)

- **RunId**: `20261228-spike1-desktop`
- **Timestamp (UTC)**: `2026-12-28T09:21:42.7942859+00:00`
- **Target**: `Dummy` / `<REDACTED>\GhostGal.SpikeTargetDummy.exe`
- **OS / Runtime / GPU**: `Microsoft Windows NT 10.0.26300.0` | `.NET 10.0.16` | `AMD Radeon RX 9070 XT`
- **Overall Verdict**: **Blocked**

## 1. WGC Borderless Four-Way Probe
- `ApiAvailable`: `True`
- `AccessStatus`: `Allowed`
- `PropertySetSucceeded`: `True` (Readback: `False`)
- `VisualBorderObservedAbsent`: `NotExecuted (requires human desktop visual observation)`
- Notes: Property write+readback completed; per MS Docs, unpackaged or denied consent may still render yellow border despite property setter succeeding.

## 2. Strategy Frame Continuity (Formal Zero-Readback vs Diagnostic Content)
| Strategy | RunKind | Frames | AvgFPS | FirstFrameMs | MaxGapMs | LastToEndMs | LongestNoFrameMs | AltTabDegraded | ContentDiagnostic |
|---|---|---:|---:|---:|---:|---:|---:|---|---|
| Baseline_InPlace | FormalZeroReadback | 86 | 20.89 | 122 | 57 | 33 | 122 | False | N/A (0-readback) |
| OffscreenAndHideTaskbar | FormalZeroReadback | 1 | 0.25 | 19 | 0 | 4003 | 4003 | False | N/A (0-readback) |
| OffscreenAndHideTaskbar | DiagnosticContentSampling | 1 | 0.33 | 18 | 0 | 3004 | 3004 | False | sampled=1, distinct=1, dup=0, black=0 |
| ZBottomAndHideTaskbar | FormalZeroReadback | 86 | 21.4 | 17 | 57 | 15 | 57 | False | N/A (0-readback) |

## 3. Boss Key Pause -> Hide -> Restore -> WGC Resume Cycles
| HideMode | PausedBeforeHide | CallbacksAfterPause | ResumeFirstFrameMs | TimedOut | PostResumeFrames | AudioRestored |
|---|---|---:|---:|---|---:|---|
| SW_HIDE | True | 0 | 20 | False | 44 | True |
| SW_MINIMIZE | True | 0 | 16 | False | 43 | True |

## 4. Final Restore & Notes
- `FinalRestoreSucceeded`: `True`, `JournalDeletedAfterRestore`: `True`
- Summary: Identity matched; all mutated attributes restored and journal safely deleted.
- Note: Dummy pass validates mechanism only and does NOT substitute for real Galgame validation.
