using GhostGal.SpikeCommon.Geometry;
using GhostGal.SpikeCommon.Recovery;
using Xunit;

namespace GhostGal.SpikeCommon.Tests;

public sealed class RecoveryJournalStoreTests : IDisposable
{
    private readonly string _tempDir;

    public RecoveryJournalStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_JournalTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static RecoveryJournal SampleJournal(MutationStage stage) => new(
        SchemaVersion: 1,
        Identity: new TargetIdentityFingerprint(1234, DateTimeOffset.UtcNow, @"C:\Games\A\a.exe", 0x100, "WndA"),
        OriginalSnapshot: new OriginalWindowSnapshot(new PixelRect(0, 0, 800, 600), 1, true, false, 0, false, true, false, 1.0f),
        Stages: new Dictionary<MutationKey, MutationStage> { [MutationKey.WindowBounds] = stage },
        UpdatedAtUtc: DateTimeOffset.UtcNow);

    [Fact]
    public void WriteAtomic_WritesReadableJournalAndLeavesNoTmpFile()
    {
        string path = Path.Combine(_tempDir, "active-session.json");
        var journal = SampleJournal(MutationStage.Intent);

        RecoveryJournalStore.WriteAtomic(path, journal);

        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));

        var loaded = RecoveryJournalStore.TryLoad(path);
        Assert.NotNull(loaded);
        Assert.Equal(1234, loaded!.Identity.Pid);
        Assert.Equal(MutationStage.Intent, loaded.Stages[MutationKey.WindowBounds]);
    }

    [Fact]
    public void EnsureNoUnresolvedJournal_ThrowsWhenUnresolvedJournalExists()
    {
        string path = Path.Combine(_tempDir, "active-session.json");
        RecoveryJournalStore.WriteAtomic(path, SampleJournal(MutationStage.Applied));

        var ex = Assert.Throws<InvalidOperationException>(() => RecoveryJournalStore.EnsureNoUnresolvedJournal(path));
        Assert.Contains("unresolved", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryDeleteIfSafe_RefusesWhenMismatchOrUnresolved_DeletesWhenSafe()
    {
        string path = Path.Combine(_tempDir, "active-session.json");
        var applied = SampleJournal(MutationStage.Applied);
        RecoveryJournalStore.WriteAtomic(path, applied);

        Assert.False(RecoveryJournalStore.TryDeleteIfSafe(path, applied, IdentityVerificationStatus.ProcessAliveHwndMismatch));
        Assert.True(File.Exists(path));

        Assert.False(RecoveryJournalStore.TryDeleteIfSafe(path, applied, IdentityVerificationStatus.IdentityUnverifiable));
        Assert.True(File.Exists(path));

        var restored = SampleJournal(MutationStage.Restored);
        Assert.True(RecoveryJournalStore.TryDeleteIfSafe(path, restored, IdentityVerificationStatus.IdentityMatched));
        Assert.False(File.Exists(path));
    }
}
