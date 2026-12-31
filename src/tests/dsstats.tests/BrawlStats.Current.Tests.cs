using dsstats.dbServices.Stats;
using dsstats.shared;
using static dsstats.tests.SynergyStatsProviderTests;

namespace dsstats.tests;

public sealed partial class BrawlStatsTests
{
    private sealed class BrawlClock(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private static StatsRequest Current(int region = 0, params string[] exact)
    {
        var request = Request(exact);
        request.Brawl = request.Brawl! with
        {
            View = BrawlStatsView.Current, LatestRun = true, RegionId = region,
            Exact = exact.Length > 0, IncludeScheduled = false
        };
        return request;
    }

    [TestMethod]
    public void DetectionCountsDistinctDecodedGamesAndRequiresRegionalAgreement()
    {
        int id = 0;
        var games = new List<BrawlGame>();
        void Games(int count, int region, string key, int minutes, BrawlModifierSource source = BrawlModifierSource.Decoded)
        {
            for (int i = 0; i < count; i++)
                games.Add(new(++id, Date.AddMinutes(-minutes), region, 900, null, source, new(key, 0), ""));
        }
        BrawlCurrent Detect(int region = 0) => BrawlDetection.Select(BrawlDetection.Regions(games, Date), Date, Current(region).Brawl!);
        Assert.IsNull(Detect().Selected);
        Games(15, 1, "Synergy", 1500);
        Games(12, 1, "Synergy", -1);
        Games(15, 1, "Bastion", 15, BrawlModifierSource.Scheduled);
        Games(2, 1, "Synergy", 1440);
        Games(7, 1, "Bastion", 60);
        games.Add(games[^1]);
        var sparse = Detect(1);
        Assert.AreEqual(9, sparse.Regions[0].Known);
        Assert.AreEqual(24, sparse.Regions[0].Total);
        Assert.IsNull(sparse.Selected);
        Games(1, 1, "Bastion", 50);
        Assert.AreEqual("Bastion", Detect(1).Detected);
        Assert.IsNull(Detect().Detected);
        Games(10, 2, "Synergy", 800);
        Assert.AreEqual(BrawlDetectionStatus.Stale, Detect(2).Regions[1].Status);
        Games(1, 2, "Synergy", 40);
        Assert.AreEqual("Synergy", Detect(2).Detected);
        Assert.IsNull(Detect().Detected);
        Games(1, 1, "Synergy", 30);
        Assert.AreEqual(BrawlDetectionStatus.Split, Detect(1).Regions[0].Status);
        Games(50, 1, "Synergy", 20);
        Assert.AreEqual("Synergy", Detect().Detected);
        Games(1, 2, "Bastion", 5);
        Assert.IsNull(Detect().Selected);
    }

    [TestMethod]
    public async Task CurrentRefreshesUnratedRotationsIndependentlyAndNeverFallsBackToPastRatings()
    {
        var counter = new QueryCount();
        await using var fixture = await TestFixture.CreateAsync(counter);
        var db = fixture.Context;
        var clock = new BrawlClock(Date);
        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.MemoryCache, clock);
        await SeedReplayAsync(db, 1, Date.AddDays(-50), GameMode.BrawlCommanders, ratingType: RatingType.Brawl);
        db.Replays.Local.Single().Imported = Date;
        Add(db, 1, BrawlModifier.Bastion);
        await db.SaveChangesAsync();

        var history = await provider.GetStatsAsync(Request());
        var empty = await provider.GetStatsAsync(Current(1));
        Assert.IsNull(empty.Current!.Detected);
        Assert.AreEqual(0, empty.Columns.Count);
        for (int i = 2; i <= 11; i++)
        {
            await SeedReplayAsync(db, i, Date.AddMinutes(-i), GameMode.BrawlCommanders, ratingType: RatingType.Brawl);
            Add(db, i, BrawlModifier.Bastion);
            db.ReplayRatings.Local.Single(r => r.ReplayId == i).IsPreRating = true;
        }
        await db.SaveChangesAsync();
        counter.Reads = 0;
        clock.Now = Date.AddMinutes(14);
        Assert.IsNull((await provider.GetStatsAsync(Current(1))).Current!.Detected);
        Assert.AreEqual(0, counter.Reads);
        clock.Now = Date.AddMinutes(15);
        var detected = await provider.GetStatsAsync(Current(1));
        Assert.AreEqual("Bastion", detected.Current!.Detected);
        Assert.AreEqual(0, detected.Current.Regions[0].Choices.Single().Rated);
        Assert.AreEqual(10, detected.History.Single().Games);
        Assert.AreEqual(0, detected.Columns.Single().Games);
        Assert.IsNull(detected.Current.LastRated);
        Assert.AreEqual(Date.AddMinutes(-11), detected.Latest!.First);
        var automatic = Request();
        automatic.Brawl = new() { View = BrawlStatsView.Current, RegionId = 1, IncludeScheduled = false };
        Assert.AreEqual(0, (await provider.GetStatsAsync(automatic)).Columns.Single().Games);
        automatic.Brawl = automatic.Brawl with { LatestRun = false };
        Assert.AreEqual(1, (await provider.GetStatsAsync(automatic)).Columns.Single().Games);
        Assert.AreSame(history, await provider.GetStatsAsync(Request()));
        var all = Current(1, "Bastion");
        all.Brawl = all.Brawl! with { LatestRun = false };
        var repeated = await provider.GetStatsAsync(all);
        Assert.AreEqual(2, repeated.History.Count);
        Assert.AreEqual(1, repeated.Columns.Single().Games);
        Assert.AreEqual(Date.AddDays(-50), repeated.Current!.LastRated);
        all.Brawl = all.Brawl with { LatestRun = true };
        all.Filter = new() { DateRange = new() { From = Date.Date.AddDays(-60), To = Date.Date } };
        Assert.AreEqual(0, (await provider.GetStatsAsync(all)).Columns.Single().Games);

        foreach (var r in db.ReplayRatings.Local) r.IsPreRating = false;
        await db.SaveChangesAsync();
        clock.Now = Date.AddMinutes(31);
        var rated = await provider.GetStatsAsync(Current(1));
        Assert.AreEqual(10, rated.Columns.Single().Games);
        Assert.AreEqual(10, rated.Columns.Single().Cells[Commander.Abathur].AdjustedGain);
        Assert.AreEqual(Date.AddMinutes(-2), rated.Current!.LastRated);
        var never = await provider.GetStatsAsync(Current(1, "Aura", "Bastion", "Aura"));
        Assert.AreEqual("Aura,Aura,Bastion", never.Current!.Selected);
        Assert.IsNull(never.Latest);
        Assert.AreEqual(0, never.Columns.Single().Games);
        var html = await RenderDashboard(provider, "view=current&decoded=1&region=1&cmdr=Abathur");
        StringAssert.Contains(html, "Current Brawl · Bastion");
        Assert.IsFalse(html.Contains("Recorded Auras and builds"));
        html = await RenderDashboard(provider, "view=current&decoded=1");
        StringAssert.Contains(html, "Current Brawl uncertain");
        Assert.IsFalse(html.Contains("Adjusted ↓"));
    }

    [TestMethod]
    public async Task ExactChoicesFollowTheSelectedRunAndRespectRepeatedSlots()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var db = fixture.Context;
        for (int i = 1; i <= 3; i++)
        {
            await SeedReplayAsync(db, i, i == 1 ? Date.AddDays(-45) : Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl);
            Add(db, i, BrawlModifier.Aura, BrawlModifier.Synergy, i == 3 ? BrawlModifier.Bastion : BrawlModifier.Aura);
            if (i == 3) Picks(db, 3001, BrawlAura.Fire);
            else Picks(db, i * 1000 + 1, BrawlAura.Ice, i == 1 ? BrawlAura.Ice : BrawlAura.Water);
        }
        await db.SaveChangesAsync();
        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.MemoryCache, new BrawlClock(Date.AddMinutes(5)));
        var request = Current(1, "Aura", "Synergy", "Aura");
        request.Interest = Commander.Abathur;
        var latest = await provider.GetStatsAsync(request);
        Assert.AreEqual(1, latest.Builds!.Complete);
        Assert.AreEqual("Ice,Water", latest.Builds.Rows.Single().Key);
        Assert.AreEqual(1, latest.Auras!.Cells[Commander.Abathur][BrawlAura.Ice].Copies);
        request.Brawl = request.Brawl! with { Modifiers = ["Aura", "Aura", "Synergy"] };
        Assert.AreSame(latest, await provider.GetStatsAsync(request));
        request.Brawl = request.Brawl with { LatestRun = false };
        var all = await provider.GetStatsAsync(request);
        Assert.AreEqual(2, all.Builds!.Complete);
        Assert.AreEqual(3, all.Auras!.Cells[Commander.Abathur][BrawlAura.Ice].Copies);
        var builds = Builds(2, "Aura", "Synergy", "Aura");
        builds.Brawl = builds.Brawl! with { LatestRun = true, IncludeScheduled = false };
        var analysis = await provider.GetStatsAsync(builds);
        Assert.AreEqual(latest.Latest, analysis.Latest);
        Assert.AreEqual(1, analysis.Builds!.Complete);
    }
}
