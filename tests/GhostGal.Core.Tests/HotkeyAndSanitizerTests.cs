using GhostGal.Core.Diagnostics;
using GhostGal.Core.Hotkeys;
using Xunit;

namespace GhostGal.Core.Tests;

public sealed class HotkeyAndSanitizerTests
{
    [Fact]
    public void HotkeyConflictDetector_AcceptsDefaultM1Preset_AndFlagsDuplicateChords()
    {
        var preset = HotkeyPresets.DefaultM1();
        Assert.NotEmpty(preset);
        Assert.Empty(HotkeyConflictDetector.FindDuplicates(preset));

        var duplicated = preset.Append(new HotkeyBinding(HotkeyAction.EmergencyRestore, preset[0].Modifiers, preset[0].VirtualKey)).ToList();
        var conflicts = HotkeyConflictDetector.FindDuplicates(duplicated);
        Assert.Single(conflicts);
    }

    [Fact]
    public void PathSanitizer_AndDiagnosticLogRing_RedactPrivatePathsAndPreserveExeName()
    {
        Assert.Equal(@"<REDACTED>\game.exe", PathSanitizer.SanitizeExecutablePath(@"C:\Users\Alice\Games\MyGal\game.exe"));
        Assert.DoesNotContain("Alice", PathSanitizer.SanitizeText(@"Failed loading C:\Users\Alice\secret\game.exe"), StringComparison.OrdinalIgnoreCase);

        string rootAndUnc = PathSanitizer.SanitizeText(@"Failed C:\secret.txt and \\corp-nas\share\gal.exe");
        Assert.DoesNotContain("C:\\", rootAndUnc, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("corp-nas", rootAndUnc, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("share", rootAndUnc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"<REDACTED>\secret.txt", rootAndUnc);
        Assert.Contains("<REDACTED_UNC>", rootAndUnc);
        Assert.Equal(@"Failed <REDACTED>\game.exe", PathSanitizer.SanitizeText(@"Failed C:\Program Files\My Galgame\game.exe"));

        var log = new DiagnosticLogRing(capacity: 3);
        log.Add("Info", @"Attached C:\Users\Alice\game.exe");
        log.Add("Warn", "Second");
        log.Add("Warn", "Third");
        log.Add("Error", "Fourth");

        var entries = log.Snapshot();
        Assert.Equal(3, entries.Count);
        Assert.Equal("Second", entries[0].Message);
        Assert.Equal("Fourth", entries[2].Message);
    }
}
