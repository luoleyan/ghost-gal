# Spike 1 Report — Dummy (GhostGal.SpikeTargetDummy.exe)

- **RunId**: `20261228-phase0-consolidated`
- **Timestamp (UTC)**: `2026-12-28T09:44:28.8510164+00:00`
- **Target**: `Dummy` / `<REDACTED>\GhostGal.SpikeTargetDummy.exe`
- **OS / Runtime / GPU**: `Microsoft Windows NT 10.0.26300.0` | `.NET 10.0.16` | `AMD Radeon RX 9070 XT`
- **Overall Verdict**: **Degraded**

## 1. WGC Borderless Four-Way Probe
- `ApiAvailable`: `True`
- `AccessStatus`: `Allowed`
- `PropertySetSucceeded`: `True` (Readback: `False`)
- `VisualBorderObservedAbsent`: `NotExecuted (requires human desktop visual observation)`
- Notes: Property write+readback completed; per MS Docs, unpackaged or denied consent may still render yellow border despite property setter succeeding.

## 2. Strategy Frame Continuity (Formal Zero-Readback vs Diagnostic Content)
| Strategy | RunKind | Frames | AvgFPS | FirstFrameMs | MaxGapMs | LastToEndMs | LongestNoFrameMs | AltTabDegraded | ContentDiagnostic |
|---|---|---:|---:|---:|---:|---:|---:|---|---|
| Baseline_InPlace | FormalZeroReadback | 86 | 20.89 | 119 | 57 | 46 | 119 | False | N/A (0-readback) |
| OffscreenFar(-24000,-24000) | FormalZeroReadback | 1 | 0.25 | 17 | 0 | 4001 | 4001 | False | N/A (0-readback) |
| Offscreen1PxEdge(2559,1439) | FormalZeroReadback | 1 | 0.25 | 18 | 0 | 4006 | 4006 | False | N/A (0-readback) |
| ZBottomAndHideTaskbar | FormalZeroReadback | 87 | 21.64 | 15 | 57 | 13 | 57 | False | N/A (0-readback) |
| ZBottomAndHideTaskbar | DiagnosticContentSampling | 66 | 21.87 | 18 | 57 | 2 | 57 | False | sampled=18, distinct=18, dup=0, black=0 |

## 3. Boss Key Pause -> Hide -> Restore -> WGC Resume Cycles
| HideMode | PausedBeforeHide | CallbacksAfterPause | ResumeFirstFrameMs | TimedOut | PostResumeFrames | AudioRestored |
|---|---|---:|---:|---|---:|---|
| SW_HIDE | True | 0 | 19 | False | 43 | True |
| SW_MINIMIZE | True | 0 | 18 | False | 44 | True |

## 4. Final Restore & Notes
- `FinalRestoreSucceeded`: `True`, `JournalDeletedAfterRestore`: `True`
- Summary: Identity matched; all mutated attributes restored and journal safely deleted.
- Note: Dummy pass validates mechanism only and does NOT substitute for real Galgame validation.
- Note: At least one stowing strategy froze (e.g. OffscreenFar with 0px monitor overlap on Win11 DWM), while another non-occluding strategy kept continuous frames -> Degraded strategy-specific fallback verified.
