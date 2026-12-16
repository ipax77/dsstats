using dsstats.shared;

namespace dsstats.tests;

[TestClass]
public sealed class ReplayDuplicateMatcherTests
{
    private static ReplayEvidence Sample()
    {
        var replay = ReplayHashTests.GetTestReplay(new DateTime(2026, 12, 16, 11, 59, 59));
        replay.MiddleChanges = [1, 25, 60, 120];
        return ReplayEvidence.From(replay);
    }

    [TestMethod]
    public void CrossingBucketUsesSeedOrCorroboratedTimeline()
    {
        var a = Sample();
        var dto = ReplayHashTests.GetTestReplay(a.End.AddSeconds(2));
        dto.MiddleChanges = [1, 25, 60, 120, 200];
        var b = ReplayEvidence.From(dto);
        Assert.AreNotEqual(a.Hash, b.Hash);
        Assert.AreEqual(DateTimeKind.Utc, a.End.Kind);
        Assert.AreEqual(ReplayMatchKind.Fallback, ReplayDuplicateMatcher.Compare(a, b));
        Assert.AreEqual(ReplayMatchKind.Fallback, ReplayDuplicateMatcher.Compare(b, a with { Seed = 0 }));
        Assert.AreEqual(ReplayMatchKind.Seed, ReplayDuplicateMatcher.Compare(a with { Seed = 0 }, b with { Seed = 0, Middle = [] }));
        Assert.AreEqual(ReplayMatchKind.Separate, ReplayDuplicateMatcher.Compare(a with { Seed = 0 }, b with { Seed = uint.MaxValue }));
        Assert.AreEqual(ReplayMatchKind.InsufficientEvidence, ReplayDuplicateMatcher.Compare(a, b with { Middle = [1, 25, 60] }));
        Assert.AreEqual(ReplayMatchKind.InsufficientEvidence, ReplayDuplicateMatcher.Compare(a, b with { Middle = [1, 25, 60, 121] }));
        Assert.AreEqual(ReplayMatchKind.InsufficientEvidence, ReplayDuplicateMatcher.Compare(a, b with { Duration = 4 }));
        Assert.AreEqual(ReplayMatchKind.InsufficientEvidence, ReplayDuplicateMatcher.Compare(a, b with { Build = 1 }));
    }

    [TestMethod]
    [DataRow("v2", 0, ReplayMatchKind.Fallback)]
    [DataRow("v2", 123, ReplayMatchKind.InsufficientEvidence)]
    [DataRow("5.0.14", 0, ReplayMatchKind.InsufficientEvidence)]
    [DataRow("", 0, ReplayMatchKind.InsufficientEvidence)]
    public void OnlyLegacyV2ZeroCanSubstituteForAKnownBuild(string version, int build, ReplayMatchKind expected)
    {
        var current = Sample();
        var dto = ReplayHashTests.GetTestReplay(current.End);
        dto.Version = version;
        dto.BaseBuild = build;
        dto.MiddleChanges = [.. current.Middle];
        var other = ReplayEvidence.From(dto, "other");

        Assert.AreEqual(expected, ReplayDuplicateMatcher.Compare(other, current));
        Assert.AreEqual(expected, ReplayDuplicateMatcher.Compare(current with { Seed = 0 }, other));
    }

    [TestMethod]
    public void MissingV2BuildRequiresIdenticalTimesAndFullHistory()
    {
        var current = Sample();
        var legacy = current with { Hash = "legacy", Build = null };
        ReplayMatchKind Compare(ReplayEvidence other) => ReplayDuplicateMatcher.Compare(legacy, other);

        Assert.AreEqual(ReplayMatchKind.InsufficientEvidence, Compare(current with { End = current.End.AddSeconds(1) }));
        Assert.AreEqual(ReplayMatchKind.InsufficientEvidence, Compare(current with { Duration = current.Duration + 1 }));
        Assert.AreEqual(ReplayMatchKind.InsufficientEvidence, Compare(current with { Middle = [.. current.Middle, 200] }));
        Assert.AreEqual(ReplayMatchKind.InsufficientEvidence, Compare(current with { Middle = [1, 25, 60, 121] }));
        Assert.AreEqual(ReplayMatchKind.InsufficientEvidence, Compare(current with { Middle = [1, 25, 60] }));
        Assert.AreEqual(ReplayMatchKind.Separate, ReplayDuplicateMatcher.Compare(legacy with { Seed = 0 }, current with { Seed = 1 }));
    }

    [TestMethod]
    public void SeedCannotOverrideRosterModeRegionOrTime()
    {
        var a = Sample() with { Seed = uint.MaxValue };
        var b = a with { Hash = "other", End = a.End.AddMinutes(6), Duration = a.Duration + 360 };
        Assert.AreEqual(ReplayMatchKind.Seed, ReplayDuplicateMatcher.Compare(a, b));
        Assert.AreEqual(ReplayMatchKind.EarlyLeaver, ReplayDuplicateMatcher.Compare(a, b with { Seed = null }));
        Assert.AreEqual(ReplayMatchKind.Separate, ReplayDuplicateMatcher.Compare(a, b with { Region = 2 }));
        Assert.AreEqual(ReplayMatchKind.Separate, ReplayDuplicateMatcher.Compare(a, b with { Mode = GameMode.Commanders }));
        Assert.AreEqual(ReplayMatchKind.Separate, ReplayDuplicateMatcher.Compare(a, b with { Title = "Direct Strike TE" }));
        Assert.AreEqual(ReplayMatchKind.Separate, ReplayDuplicateMatcher.Compare(a, b with { Roster = [a.Roster[0] with { Realm = 2 }, a.Roster[1]] }));
        Assert.AreEqual(ReplayMatchKind.InsufficientEvidence, ReplayDuplicateMatcher.Compare(a, b with { Duration = a.Duration }));
        Assert.AreEqual(ReplayMatchKind.Separate, ReplayDuplicateMatcher.Compare(a, b with { End = a.End.AddDays(1) }));
        Assert.AreEqual(ReplayMatchKind.InvalidSeed, ReplayDuplicateMatcher.Compare(a, b with { Seed = -1 }));
        Assert.AreEqual(ReplayMatchKind.InvalidSeed, ReplayDuplicateMatcher.Compare(a, b with { Seed = 4294967296 }));
        Assert.AreEqual(ReplayMatchKind.Conflict, ReplayDuplicateMatcher.Compare(a, a with { Seed = 0 }));
    }
}
