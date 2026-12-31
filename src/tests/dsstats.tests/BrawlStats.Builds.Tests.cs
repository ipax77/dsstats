using dsstats.dbServices.Stats;
using dsstats.shared;
using Microsoft.Extensions.Caching.Memory;
using static dsstats.tests.SynergyStatsProviderTests;
using static dsstats.shared.BrawlAura;

namespace dsstats.tests;

public sealed partial class BrawlStatsTests
{
    private static StatsRequest Builds(int slots, params string[] exact)
    {
        var request = Auras(slots, exact);
        request.Interest = Commander.Abathur;
        request.Brawl = request.Brawl! with { View = BrawlStatsView.Builds, Aura = Ice };
        return request;
    }

    [TestMethod]
    public async Task BuildPermutationsKeepCopiesAndExamplesAndPartitionStacks()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var db = fixture.Context;
        var team = new[] { Commander.Abathur, Commander.Abathur, Commander.Abathur };
        for (int id = 1; id <= 2; id++)
        {
            await SeedReplayAsync(db, id, Date.AddDays(id), GameMode.BrawlCommanders,
                ratingType: RatingType.Brawl, team1: team, team2: team);
            Add(db, id, BrawlModifier.Aura, BrawlModifier.Aura, BrawlModifier.Aura, BrawlModifier.Aura);
            if (id == 2)
                db.ReplayBrawlModifiers.Add(new() { ReplayId = id, Ordinal = 4, ModifierId = BrawlModifier.Synergy });
        }
        Picks(db, 1001, Ice, Force, Water, Ice);
        Picks(db, 1002, Ice, Ice, Force, Water);
        Picks(db, 1003, Ice, Ice, Force);
        Picks(db, 1004, Water, Ice, Ice, Force);
        Picks(db, 1005, Water, Force, Fire, Ice);
        Picks(db, 2001, Ice, Force, Water, Ice);
        Picks(db, 2002, Fire, Fire, Fire, Fire);
        foreach (var pick in db.ReplayPlayerAuras.Local.Where(a => a.ReplayPlayerId == 1001)) pick.GameLoop *= 560;
        await db.SaveChangesAsync();

        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.MemoryCache);
        var request = Builds(4);
        var result = await provider.GetStatsAsync(request);
        Assert.AreSame(result, await provider.GetStatsAsync(request));
        var report = result.Builds!;
        Assert.AreEqual(12, report.Appearances);
        Assert.AreEqual(6, report.Complete);
        Assert.AreEqual(4, report.BuildCount);
        Assert.AreEqual(5, report.Stacks.Count);
        CollectionAssert.AreEqual(new[] { 1, 1, 4, 0, 0 }, report.Stacks.Select(s => s.Estimate.Sample.Appearances).ToArray());
        var twice = report.Stacks[2];
        Assert.AreEqual(4, twice.OtherPicks[Force]);
        Assert.AreEqual(4, twice.OtherPicks[Water]);
        Assert.AreEqual(3, twice.Estimate.Matched.Appearances);
        Assert.AreEqual(1, twice.Estimate.Reference.Appearances);
        Assert.AreEqual(25d / 3 + 10, twice.Estimate.Difference!.Value, 1e-10);
        Assert.IsNull(twice.Estimate.DifferenceInterval);
        Assert.IsNull(report.Stacks[1].Estimate.Difference);
        Assert.AreEqual(5, report.Timing.Early.Appearances);
        Assert.AreEqual(1, report.Timing.Late.Appearances);
        Assert.AreEqual(10, report.Timing.Late.AvgGain);
        Assert.AreEqual(4, report.Rows.First().Total);
        Assert.AreEqual("Force,Ice,Ice,Water", report.Rows.First().Key);
        Assert.AreEqual(3, report.Rows.First().Estimate.Sample.Appearances);
        Assert.AreEqual(1, report.Rows.First().Estimate.Sample.Replays);
        Assert.AreEqual(3.75, report.Rows.First().Baseline);
        Assert.IsNull(report.Rows.First().AdjustedGain);
        foreach (var context in report.Rows.GroupBy(r => r.Combination))
            Assert.AreEqual(1d, context.Sum(r => (double)r.Estimate.Sample.Appearances / r.Total), 1e-10);

        var detail = Builds(4, "Aura", "Aura", "Aura", "Aura");
        detail.Brawl = detail.Brawl! with { View = BrawlStatsView.BuildExamples, Aura = Unknown, Build = [Water, Ice, Force, Ice] };
        var game = (await provider.GetStatsAsync(detail)).Examples.Single();
        Assert.AreEqual("hash-1", game.ReplayHash);
        Assert.AreEqual(3, game.Appearances);
        var key = detail.GetMemKey(StatsType.Brawl);
        detail.Brawl = detail.Brawl with { Build = [Ice, Ice, Force, Water] };
        Assert.AreEqual(key, detail.GetMemKey(StatsType.Brawl));
        detail.Brawl = detail.Brawl with { Build = [Ice, Ice, Force] };
        Assert.IsNotNull(BrawlStatsOptions.Validate(detail));
        detail.Brawl = detail.Brawl with { Build = [Ice, Ice, Force, Unknown] };
        Assert.IsNotNull(BrawlStatsOptions.Validate(detail));
    }

    [TestMethod]
    public async Task WholeReplayBootstrapKeepsTeammatesAndMirrorsTogetherAndDetectsPlayerSensitivity()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var db = fixture.Context;
        var team = new[] { Commander.Abathur, Commander.Abathur, Commander.Abathur };
        for (int id = 1; id <= 12; id++)
        {
            await SeedReplayAsync(db, id, Date.AddMinutes(id), GameMode.BrawlCommanders,
                ratingType: RatingType.Brawl, team1: team, team2: team, ratingDeltas: [30, -10, -5, -12, 0, 0]);
            Add(db, id, BrawlModifier.Aura);
            for (int i = 1; i <= 4; i++) Picks(db, id * 1000 + i, i == 3 ? Fire : Ice);
            if (id > 1)
            {
                db.ReplayPlayers.Local.Single(p => p.ReplayPlayerId == id * 1000 + 1).PlayerId = 101;
                db.ReplayPlayerRatings.Local.Single(p => p.ReplayPlayerId == id * 1000 + 1).PlayerId = 101;
            }
        }
        await db.SaveChangesAsync();
        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.MemoryCache);
        var report = (await provider.GetStatsAsync(Builds(1))).Builds!;
        var ice = report.Stacks[1].Estimate;
        Assert.AreEqual(12, ice.Sample.TopPlayerAppearances);
        Assert.AreEqual(36, ice.Sample.Appearances);
        Assert.AreEqual(12, ice.Sample.Replays);
        Assert.AreEqual(8d / 3, ice.GainInterval!.Low);
        Assert.AreEqual(8d / 3, ice.GainInterval.High);
        Assert.AreEqual(8d / 3 + 5, ice.DifferenceInterval!.Low, 1e-10);
        Assert.AreEqual(ice.DifferenceInterval.Low, ice.DifferenceInterval.High);
        Assert.AreEqual(-11, ice.WithoutTopGain);
        Assert.AreEqual(-6, ice.WithoutTopDifference);
        Assert.IsTrue(ice.EqualPlayerGain < 0);
        Assert.IsTrue(ice.Unstable);
        var row = report.Rows.Single(b => b.Key == "Ice");
        Assert.AreEqual(.75, row.Baseline);
        Assert.AreEqual(.75 + 12d / 112 * (8d / 3 - .75), row.AdjustedGain!.Value, 1e-10);
        ((MemoryCache)fixture.MemoryCache).Clear();
        var again = (await provider.GetStatsAsync(Builds(1))).Builds!;
        Assert.AreEqual(ice.DifferenceInterval, again.Presence!.DifferenceInterval);
    }

    [TestMethod]
    public async Task ResamplingSuppressesDifferencesWhenTooManyDrawsLoseContextOverlap()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var db = fixture.Context;
        // Each context has only one game on either side. A draw needs both games in at least one pair.
        for (int id = 1; id <= 4; id++)
        {
            await SeedReplayAsync(db, id, Date.AddMinutes(id), GameMode.BrawlCommanders,
                ratingType: RatingType.Brawl, ratingDeltas: [id, 0, 0, 0, 0, 0]);
            Add(db, id, BrawlModifier.Aura, id <= 2 ? BrawlModifier.Bastion : BrawlModifier.Synergy);
            Picks(db, id * 1000 + 1, id % 2 == 0 ? Ice : Fire);
        }
        await db.SaveChangesAsync();
        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.MemoryCache);
        var estimate = (await provider.GetStatsAsync(Builds(1))).Builds!.Presence!;
        Assert.AreEqual(2, estimate.MatchedContexts);
        Assert.AreEqual(1, estimate.Difference);
        Assert.IsNull(estimate.DifferenceInterval);
        Assert.IsNotNull(estimate.GainInterval);
    }

    [TestMethod]
    public async Task BuildPagesKeepSparseChoicesAndStableTies()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var db = fixture.Context;
        for (int id = 1; id <= 11; id++)
        {
            await SeedReplayAsync(db, id, Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl);
            Add(db, id, BrawlModifier.Aura);
            Picks(db, id * 1000 + 1, (BrawlAura)id);
        }
        await db.SaveChangesAsync();
        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.MemoryCache);
        var request = Builds(1);
        var first = (await provider.GetStatsAsync(request)).Builds!;
        Assert.AreEqual(10, first.Rows.Count);
        Assert.AreEqual(11, first.BuildCount);
        Assert.IsTrue(first.Rows.All(r => r.AdjustedGain == null));
        request.Brawl = request.Brawl! with { Page = 1 };
        Assert.AreEqual("Water", (await provider.GetStatsAsync(request)).Builds!.Rows.Single().Key);
        var html = await RenderDashboard(provider, "view=builds&cmdr=Abathur&slots=1&aura=Ice");
        StringAssert.Contains(html, "Abathur · Ice stacks");
        StringAssert.Contains(html, "Page 1 of 2");
    }
}
