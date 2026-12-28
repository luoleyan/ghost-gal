# Spike 3 Report — Multi-DPI Input & Tier 2 Guard (Dummy)

- **RunId**: `20261228-phase0-consolidated` | **Target**: `Dummy` (GhostGal.SpikeTargetDummy.exe)
- **DPI**: Overlay=`144` / Target=`144` | **MultiMonitorTested**: `False`
- **Overall Verdict**: **Pass**

## 1. Tier 1 PostMessage Delivery (API vs Target Receipt)
- Keys (`VK_RETURN`): API returned true=`20` | Target received=`20`
- Mapped Clicks (5 Full + 5 Cropped): API returned true=`10` | Target matched (`<=1.5px`)=`10` | Max Pixel Error=`0px`
- Wheel (`WM_MOUSEWHEEL`): API returned true=`5` | Target received=`5`
- Foreground Changed During Tier 1: `False`
- Real Game Observation: `NotExecuted (Dummy run only; real Galgame requires user-confirmed target and safe repeatable scene)`

## 2. Experimental Tier 2 Keyboard SendInput
- Live Executed: `False` | Keys Sent On Failed Activation: `0`
- Notes: Live Tier 2 SendInput default OFF (NotExecuted); verified 5/5 forced-activation-failure calls emitted 0 keys.

## 3. Notes
- Window DPI measured via GetDpiForWindow: Overlay=144, Target=144 (150% scale).
- Multi-monitor cross-DPI layout: NotExecuted (single-monitor machine).
- Dummy PostMessage pass validates coordinate math & Win32 message delivery only; real Galgame engine response requires interactive confirmation.
