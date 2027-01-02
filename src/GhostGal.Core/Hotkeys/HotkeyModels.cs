namespace GhostGal.Core.Hotkeys;

[Flags]
public enum HotkeyModifiers : uint
{
    None = 0x0000,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008,
    NoRepeat = 0x4000,
}

public enum HotkeyPresetKind
{
    DefaultSafe = 0,
    Numpad = 1,
    FunctionKeys = 2,
    Custom = 3,
}

public enum HotkeyAction
{
    BossKey = 1,
    ToggleClickThrough = 2,
    AdvanceNext = 3,
    BacklogUp = 4,
    BacklogDown = 5,
    EmergencyRestore = 6,
    ToggleCropStrip = 7,
    NextCorner = 8,
    NextMonitor = 9,
    AutoToggle = 10,
    SkipToggle = 11,
    HideGameUi = 12,
    OpacityUp = 13,
    OpacityDown = 14,
    ToggleTextDisguise = 15,
    PeekVisual = 16,
    CycleDisguiseSkin = 17,
    ForceOcrRescan = 18,
}

public sealed record HotkeyBinding(
    HotkeyAction Action,
    HotkeyModifiers Modifiers,
    uint VirtualKey)
{
    public HotkeyModifiers NormalizedModifiers => Modifiers & ~HotkeyModifiers.NoRepeat;
}

public sealed record HotkeyConflict(
    HotkeyAction FirstAction,
    HotkeyAction SecondAction,
    HotkeyModifiers Modifiers,
    uint VirtualKey);

public static class HotkeyPresets
{
    private const HotkeyModifiers CtrlAlt = HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.NoRepeat;
    private const HotkeyModifiers CtrlAltShift = HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.NoRepeat;
    private const HotkeyModifiers AltOnly = HotkeyModifiers.Alt | HotkeyModifiers.NoRepeat;

    /// <summary>
    /// Safe default M1 one-handed global hotkey preset (zero-conflict Ctrl+Alt chords).
    /// </summary>
    public static IReadOnlyList<HotkeyBinding> DefaultM1() =>
    [
        new(HotkeyAction.BossKey, CtrlAlt, 0x42 /* B */),
        new(HotkeyAction.ToggleClickThrough, CtrlAlt, 0x4C /* L */),
        new(HotkeyAction.AdvanceNext, CtrlAlt, 0x20 /* SPACE */),
        new(HotkeyAction.BacklogUp, CtrlAlt, 0x26 /* UP */),
        new(HotkeyAction.BacklogDown, CtrlAlt, 0x28 /* DOWN */),
        new(HotkeyAction.EmergencyRestore, CtrlAltShift, 0x52 /* R */),
    ];

    public static IReadOnlyList<HotkeyBinding> GetPreset(HotkeyPresetKind kind) =>
        kind switch
        {
            HotkeyPresetKind.Numpad =>
            [
                new(HotkeyAction.BossKey, AltOnly, 0x60 /* Num0 */),
                new(HotkeyAction.AdvanceNext, AltOnly, 0x61 /* Num1 */),
                new(HotkeyAction.ToggleClickThrough, AltOnly, 0x62 /* Num2 */),
                new(HotkeyAction.ToggleCropStrip, AltOnly, 0x63 /* Num3 */),
                new(HotkeyAction.AutoToggle, AltOnly, 0x64 /* Num4 */),
                new(HotkeyAction.SkipToggle, AltOnly, 0x65 /* Num5 */),
                new(HotkeyAction.HideGameUi, AltOnly, 0x66 /* Num6 */),
                new(HotkeyAction.NextCorner, AltOnly, 0x67 /* Num7 */),
                new(HotkeyAction.BacklogUp, AltOnly, 0x68 /* Num8 */),
                new(HotkeyAction.NextMonitor, AltOnly, 0x69 /* Num9 */),
                new(HotkeyAction.BacklogDown, AltOnly, 0x6E /* Num. */),
                new(HotkeyAction.OpacityUp, AltOnly, 0x6B /* Num+ */),
                new(HotkeyAction.OpacityDown, AltOnly, 0x6D /* Num- */),
                new(HotkeyAction.ToggleTextDisguise, AltOnly, 0x6A /* Num* */),
                new(HotkeyAction.PeekVisual, AltOnly, 0x6F /* Num/ */),
                new(HotkeyAction.CycleDisguiseSkin, CtrlAlt, 0x6A /* Ctrl+Alt+Num* */),
                new(HotkeyAction.ForceOcrRescan, CtrlAlt, 0x6F /* Ctrl+Alt+Num/ */),
                new(HotkeyAction.EmergencyRestore, CtrlAltShift, 0x52 /* R */),
            ],
            HotkeyPresetKind.FunctionKeys =>
            [
                new(HotkeyAction.BossKey, AltOnly, 0x7B /* F12 */),
                new(HotkeyAction.ToggleClickThrough, AltOnly, 0x7A /* F11 */),
                new(HotkeyAction.AdvanceNext, AltOnly, 0x75 /* F6 */),
                new(HotkeyAction.BacklogUp, AltOnly, 0x76 /* F7 */),
                new(HotkeyAction.BacklogDown, AltOnly, 0x77 /* F8 */),
                new(HotkeyAction.ToggleCropStrip, AltOnly, 0x78 /* F9 */),
                new(HotkeyAction.NextCorner, AltOnly, 0x79 /* F10 */),
                new(HotkeyAction.NextMonitor, CtrlAlt, 0x79 /* F10 */),
                new(HotkeyAction.AutoToggle, CtrlAlt, 0x75 /* F6 */),
                new(HotkeyAction.SkipToggle, CtrlAlt, 0x76 /* F7 */),
                new(HotkeyAction.HideGameUi, CtrlAlt, 0x77 /* F8 */),
                new(HotkeyAction.OpacityUp, CtrlAlt, 0x78 /* F9 */),
                new(HotkeyAction.OpacityDown, CtrlAlt, 0x7A /* F11 */),
                new(HotkeyAction.ToggleTextDisguise, CtrlAlt, 0x7B /* F12 */),
                new(HotkeyAction.PeekVisual, AltOnly, 0x74 /* F5 */),
                new(HotkeyAction.CycleDisguiseSkin, CtrlAlt, 0x74 /* Ctrl+Alt+F5 */),
                new(HotkeyAction.ForceOcrRescan, AltOnly, 0x72 /* Alt+F3 */),
                new(HotkeyAction.EmergencyRestore, CtrlAltShift, 0x52 /* R */),
            ],
            _ =>
            [
                new(HotkeyAction.BossKey, CtrlAlt, 0x42 /* B */),
                new(HotkeyAction.ToggleClickThrough, CtrlAlt, 0x4C /* L */),
                new(HotkeyAction.AdvanceNext, CtrlAlt, 0x20 /* SPACE */),
                new(HotkeyAction.BacklogUp, CtrlAlt, 0x26 /* UP */),
                new(HotkeyAction.BacklogDown, CtrlAlt, 0x28 /* DOWN */),
                new(HotkeyAction.EmergencyRestore, CtrlAltShift, 0x52 /* R */),
                new(HotkeyAction.ToggleCropStrip, CtrlAlt, 0x43 /* C */),
                new(HotkeyAction.NextCorner, CtrlAlt, 0x4E /* N */),
                new(HotkeyAction.NextMonitor, CtrlAlt, 0x4D /* M */),
                new(HotkeyAction.AutoToggle, CtrlAlt, 0x41 /* A */),
                new(HotkeyAction.SkipToggle, CtrlAlt, 0x53 /* S */),
                new(HotkeyAction.HideGameUi, CtrlAlt, 0x48 /* H */),
                new(HotkeyAction.OpacityUp, CtrlAlt, 0xBB /* OemPlus */),
                new(HotkeyAction.OpacityDown, CtrlAlt, 0xBD /* OemMinus */),
                new(HotkeyAction.ToggleTextDisguise, CtrlAlt, 0x54 /* T */),
                new(HotkeyAction.PeekVisual, CtrlAlt, 0x50 /* P */),
                new(HotkeyAction.CycleDisguiseSkin, CtrlAlt, 0x4B /* K */),
                new(HotkeyAction.ForceOcrRescan, CtrlAlt, 0x4F /* O */),
            ],
        };

    /// <summary>
    /// Migrates older CustomHotkeys lists (e.g., M2 14-action profiles) by preserving all existing
    /// bindings in order and appending any newly added HotkeyAction values as unbound (VK=0).
    /// </summary>
    public static IReadOnlyList<HotkeyBinding> EnsureAllActionsPresent(IReadOnlyList<HotkeyBinding> bindings)
    {
        var list = new List<HotkeyBinding>(bindings.Count + 4);
        var seen = new HashSet<HotkeyAction>();
        foreach (var b in bindings)
        {
            if (seen.Add(b.Action))
            {
                list.Add(b);
            }
        }

        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            if (seen.Add(action))
            {
                list.Add(new HotkeyBinding(action, HotkeyModifiers.None, 0));
            }
        }

        return list;
    }
}

public static class HotkeyFormatter
{
    public static string Format(HotkeyModifiers modifiers, uint virtualKey)
    {
        if (virtualKey == 0)
        {
            return "Unbound";
        }

        var parts = new List<string>(5);
        var clean = modifiers & ~HotkeyModifiers.NoRepeat;
        if (clean.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (clean.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (clean.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (clean.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(FormatVirtualKey(virtualKey));
        return string.Join(" + ", parts);
    }

    public static string FormatVirtualKey(uint vk) =>
        vk switch
        {
            0 => "Unbound",
            >= 0x41 and <= 0x5A => ((char)vk).ToString(),
            >= 0x30 and <= 0x39 => ((char)vk).ToString(),
            >= 0x60 and <= 0x69 => $"Num{vk - 0x60}",
            >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x11 => "Ctrl",
            0x1B => "Esc",
            0x20 => "Space",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2D => "Insert",
            0x2E => "Delete",
            0x6A => "Num*",
            0x6B => "Num+",
            0x6D => "Num-",
            0x6E => "Num.",
            0x6F => "Num/",
            0xA0 => "Left Shift",
            0xA1 => "Right Shift",
            0xA2 => "Left Ctrl",
            0xA3 => "Right Ctrl",
            0xA4 => "Left Alt",
            0xA5 => "Right Alt",
            0xBB => "+",
            0xBD => "-",
            _ => $"VK_0x{vk:X2}",
        };
}

public static class HotkeyConflictDetector
{
    public static IReadOnlyList<HotkeyConflict> FindDuplicates(IReadOnlyList<HotkeyBinding> bindings)
    {
        var seen = new Dictionary<(HotkeyModifiers Mods, uint Vk), HotkeyAction>();
        var conflicts = new List<HotkeyConflict>();

        foreach (var b in bindings)
        {
            if (b.VirtualKey == 0)
            {
                continue;
            }

            var key = (b.NormalizedModifiers, b.VirtualKey);
            if (seen.TryGetValue(key, out var existing))
            {
                conflicts.Add(new HotkeyConflict(existing, b.Action, b.NormalizedModifiers, b.VirtualKey));
            }
            else
            {
                seen[key] = b.Action;
            }
        }

        return conflicts;
    }
}
