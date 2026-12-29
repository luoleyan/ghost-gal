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
    /// <summary>
    /// Safe default M1 one-handed global hotkey preset (zero-conflict Ctrl+Alt chords).
    /// </summary>
    public static IReadOnlyList<HotkeyBinding> DefaultM1() =>
    [
        new(HotkeyAction.BossKey, HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.NoRepeat, 0x42 /* B */),
        new(HotkeyAction.ToggleClickThrough, HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.NoRepeat, 0x4C /* L */),
        new(HotkeyAction.AdvanceNext, HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.NoRepeat, 0x20 /* SPACE */),
        new(HotkeyAction.BacklogUp, HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.NoRepeat, 0x26 /* UP */),
        new(HotkeyAction.BacklogDown, HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.NoRepeat, 0x28 /* DOWN */),
        new(HotkeyAction.EmergencyRestore, HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.NoRepeat, 0x52 /* R */),
    ];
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
