using dsstats.db;
using dsstats.dbServices.Stats;
using dsstats.shared;
using dsstats.shared.Interfaces;
using dsstats.weblib.Stats;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net;
using static dsstats.tests.SynergyStatsProviderTests;

namespace dsstats.tests;

public sealed partial class BrawlStatsTests
{
    private static void Picks(DsstatsContext db, int id, params BrawlAura[] picks) =>
        db.ReplayPlayerAuras.AddRange(picks.Select((a, i) => new ReplayPlayerAura
        {
            ReplayPlayerId = id, Ordinal = i, AuraId = a, GameLoop = i + 1,
            UnknownName = a == BrawlAura.Unknown ? "FuturePick" : null
        }));

    private static StatsRequest Auras(int? slots = null, params string[] exact)
    {
        var request = Request(exact);
        request.Brawl = request.Brawl! with { View = BrawlStatsView.Auras, AuraSlots = slots, Exact = exact.Length > 0 };
        return request;
    }

    [TestMethod]
    public async Task OnlyCompleteDecodedBuildsContributeAndCopiesAreNotAppearances()
    {
        var counter = new QueryCount();
        await using var fixture = await TestFixture.CreateAsync(counter);
        var db = fixture.Context;
        Commander[] team = [Commander.Abathur, Commander.Abathur, Commander.Abathur];
        await SeedReplayAsync(db, 1, Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl, team1: team, team2: team);
        Add(db, 1, BrawlModifier.Aura, BrawlModifier.Aura, BrawlModifier.Aura, BrawlModifier.Aura);
        Picks(db, 1001, BrawlAura.Ice, BrawlAura.Force, BrawlAura.Water, BrawlAura.Ice);
        Picks(db, 1002, BrawlAura.Ice, BrawlAura.Force, BrawlAura.Water);
        Picks(db, 1003, BrawlAura.Fire, BrawlAura.Fire, BrawlAura.Fire, BrawlAura.Unknown);
        Picks(db, 1004, BrawlAura.Fire, BrawlAura.Force, BrawlAura.Water, BrawlAura.Water);
        Picks(db, 1005, BrawlAura.Ice, BrawlAura.Ice, BrawlAura.Ice, BrawlAura.Ice, BrawlAura.Ice);
        Picks(db, 1006, BrawlAura.Fire, BrawlAura.Fire, BrawlAura.Fire, BrawlAura.Fire);
        var last = db.ReplayPlayerAuras.Local.Single(a => a.ReplayPlayerId == 1006 && a.Ordinal == 3);
        db.ReplayPlayerAuras.Remove(last);
        db.ReplayPlayerAuras.Add(new() { ReplayPlayerId = 1006, Ordinal = 4, AuraId = BrawlAura.Fire });
        await SeedReplayAsync(db, 2, Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl);
        Picks(db, 2001, BrawlAura.Ice); // Scheduled only
        await SeedReplayAsync(db, 3, Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl);
        Add(db, 3, BrawlModifier.Aura);
        await SeedReplayAsync(db, 4, Date, GameMode.BrawlCommanders, ratingType: RatingType.Brawl);
        Add(db, 4, BrawlModifier.Aura, BrawlModifier.Aura);
        Picks(db, 4001, BrawlAura.Fire, BrawlAura.Fire);
        await db.SaveChangesAsync();

        counter.Reads = 0;
        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.MemoryCache);
        var result = await provider.GetStatsAsync(Auras());
        Assert.AreEqual(3, counter.Reads);
        var matrix = result.Auras!;
        Assert.AreEqual(4, matrix.Slots);
        Assert.AreEqual(0, matrix.CompleteBySlots[1]);
        Assert.AreEqual(1, matrix.CompleteBySlots[2]);
        Assert.AreEqual(2, matrix.Picks.Complete);
        Assert.AreEqual(1, matrix.Picks.Partial);
        Assert.AreEqual(1, matrix.Picks.Unknown);
        Assert.AreEqual(1, matrix.Picks.Excess);
        Assert.AreEqual(1, matrix.Picks.InvalidOrder);
        Assert.AreEqual(1, result.Baselines[Commander.Abathur].Replays);
        var cells = matrix.Cells[Commander.Abathur];
        var ice = cells[BrawlAura.Ice];
        Assert.AreEqual(1, ice.With.Appearances);
        Assert.AreEqual(2, ice.Copies);
        Assert.AreEqual(1, ice.MatchedWithout.Appearances);
        Assert.AreEqual(15, ice.Difference);
        Assert.IsNull(ice.AdjustedDifference);
        Assert.AreEqual(BrawlSupport.Insufficient, ice.Support);
        Assert.AreEqual(BrawlSupport.NoAlternative, cells[BrawlAura.Force].Support);
        Assert.AreEqual(2, cells[BrawlAura.Force].With.Appearances);
        Assert.AreEqual(BrawlSupport.NoData, cells[BrawlAura.Air].Support);
        Assert.AreEqual(6, (await provider.GetStatsAsync(Auras(1))).Auras!.Picks.Missing);
        Assert.AreEqual(0, (await provider.GetStatsAsync(Auras(6))).Baselines.Count);
        Assert.AreEqual(9, (await provider.GetStatsAsync(Request())).Columns.Single(c => c.Key == "Aura")
            .Cells[Commander.Abathur].With.Appearances);

        var detail = Auras(4);
        detail.Interest = Commander.Abathur;
        detail.Brawl = detail.Brawl! with { View = BrawlStatsView.AuraExamples, Aura = BrawlAura.Ice };
        var example = (await provider.GetStatsAsync(detail)).Examples.Single();
        Assert.AreEqual(1, example.Appearances);
        Assert.AreEqual(10, example.AvgGain);
        Assert.AreEqual(3, counter.Reads);
        Picks(db, 3001, BrawlAura.Water);
        await db.SaveChangesAsync();
        Assert.AreSame(result, await provider.GetStatsAsync(Auras()));
        ((MemoryCache)fixture.MemoryCache).Clear();
        var refreshed = await provider.GetStatsAsync(Auras());
        Assert.AreEqual(1, refreshed.Auras!.Slots);
        Assert.AreEqual(1, refreshed.Auras.Picks.Complete);
    }

    [TestMethod]
    public async Task MatchingReversesPooledRankingAndWeightsBothMeansBySmallerGroup()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var db = fixture.Context;
        int id = 0;
        async Task Group(string companion, BrawlAura aura, int count, double gain)
        {
            for (int i = 0; i < count; i++)
            {
                await SeedReplayAsync(db, ++id, Date.AddMinutes(id), GameMode.BrawlCommanders,
                    ratingType: RatingType.Brawl, ratingDeltas: [gain, 0, 0, 0, 0, 0]);
                Add(db, id, BrawlModifier.Aura);
                db.ReplayBrawlModifiers.Add(new() { ReplayId = id, Ordinal = 1, UnknownName = companion });
                Picks(db, id * 1000 + 1, aura);
            }
        }
        await Group("Low", BrawlAura.Ice, 8, -8);
        await Group("Low", BrawlAura.Fire, 2, -10);
        await Group("High", BrawlAura.Ice, 4, 14);
        await Group("High", BrawlAura.Fire, 8, 10);
        await Group("Other", BrawlAura.Water, 1, 100);
        await db.SaveChangesAsync();
        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.MemoryCache);
        var response = await provider.GetStatsAsync(Auras());
        var cells = response.Auras!.Cells[Commander.Abathur];
        var ice = cells[BrawlAura.Ice];
        var fire = cells[BrawlAura.Fire];
        Assert.IsTrue(ice.With.AvgGain < fire.With.AvgGain);
        Assert.AreEqual(2, ice.MatchedContexts);
        Assert.AreEqual(1, ice.ExcludedContexts);
        CollectionAssert.AreEquivalent(new[] { "Aura,Low", "Aura,High" }, ice.MatchedKeys);
        Assert.AreEqual(12, ice.MatchedWith.Appearances);
        Assert.AreEqual(10, ice.MatchedWithout.Appearances);
        Assert.AreEqual(40d / 6, ice.WithMean);
        Assert.AreEqual(20d / 6, ice.WithoutMean);
        Assert.AreEqual(20d / 6, ice.Difference);
        Assert.AreEqual(20d / 6 / 11, ice.AdjustedDifference!.Value, 1e-10);
        Assert.AreEqual(-ice.AdjustedDifference, fire.AdjustedDifference);
        Assert.AreEqual(BrawlSupport.VerySparse, ice.Support);
        var water = cells[BrawlAura.Water];
        Assert.AreEqual(BrawlSupport.NoAlternative, water.Support);
        Assert.AreEqual(100, water.With.AvgGain);
        Assert.IsNull(water.Difference);
        Assert.IsNull(water.AdjustedDifference);

        var exact = await provider.GetStatsAsync(Auras(1, "Low", "Aura"));
        Assert.AreSame(exact, await provider.GetStatsAsync(Auras(1, "Aura", "Low")));
        Assert.AreEqual(10, exact.Auras!.Picks.Complete);
        Assert.AreEqual(3, exact.Auras.Combinations.Count);
        Assert.AreEqual(2, exact.Auras.Cells[Commander.Abathur][BrawlAura.Ice].Difference);
        var detail = Auras(1, "Aura", "High");
        detail.Interest = Commander.Abathur;
        detail.Brawl = detail.Brawl! with { View = BrawlStatsView.AuraExamples, Aura = BrawlAura.Ice };
        Assert.AreEqual(4, (await provider.GetStatsAsync(detail)).ExampleCount);
        detail.Brawl = detail.Brawl with { Aura = BrawlAura.Fire, Page = 1 };
        Assert.AreEqual(3, (await provider.GetStatsAsync(detail)).Examples.Count);
        detail.Brawl = detail.Brawl with { Aura = BrawlAura.Unknown };
        Assert.IsNotNull(BrawlStatsOptions.Validate(detail));

        var html = await RenderAuras(provider, "cmdr=Abathur");
        StringAssert.Contains(html, "Most popular");
        StringAssert.Contains(html, "No recommendation");
        StringAssert.Contains(html, ">Ice</button>");
        Assert.IsTrue(html.IndexOf(">Ice</button>", StringComparison.Ordinal) < html.IndexOf(">Fire</button>", StringComparison.Ordinal));
        html = await RenderAuras(provider, "cmdr=Abathur&aura=Ice&detail=1");
        StringAssert.Contains(html, "22 / 23 appearances matched");
        StringAssert.Contains(html, "Aura · Other");
        StringAssert.Contains(html, "Excluded");
        html = await RenderAuras(provider, "cmdr=Abathur&slots=1&combo=High,Aura&aura=Ice&detail=1");
        StringAssert.Contains(html, "Abathur · Ice");
        StringAssert.Contains(html, "+15 life");
        StringAssert.Contains(html, "12 / 12 appearances matched");
        StringAssert.Contains(html, "/replays?Replay=hash-14");
        Assert.IsFalse(html.Contains("hash-8"));
    }

    [TestMethod]
    public async Task AuraComparisonsAndExamplesRespectCommonFiltersAndMirrorGames()
    {
        await using var fixture = await TestFixture.CreateAsync();
        var db = fixture.Context;
        for (int id = 1; id <= 4; id++)
        {
            await SeedReplayAsync(db, id, Date.AddDays(id), GameMode.BrawlCommanders,
                ratingType: RatingType.Brawl, leaverType: id == 3 ? LeaverType.OneLeaver : LeaverType.None,
                ratingBefore: id == 4 ? 1400 : 2100, team1: [Commander.Abathur, Commander.Abathur, Commander.Abathur]);
            Add(db, id, BrawlModifier.Aura);
            Picks(db, id * 1000 + 1, BrawlAura.Ice);
            Picks(db, id * 1000 + 2, BrawlAura.Ice);
            Picks(db, id * 1000 + 3, BrawlAura.Water);
        }
        db.Replays.Local.Single(r => r.ReplayId == 2).RegionId = 2;
        await db.SaveChangesAsync();
        var provider = new BrawlStatsProvider(fixture.ContextFactory, fixture.MemoryCache);
        var request = Auras(1);
        request.Brawl = request.Brawl! with { RegionId = 1 };
        request.Filter = new()
        {
            DateRange = new() { From = Date.Date, To = Date.Date.AddDays(5) },
            RatingRange = new() { From = 1800, To = Data.MaxBuildRating }
        };
        var filtered = await provider.GetStatsAsync(request);
        var cell = filtered.Auras!.Cells[Commander.Abathur][BrawlAura.Ice];
        Assert.AreEqual(2, cell.MatchedWith.Appearances);
        Assert.AreEqual(1, cell.MatchedWith.Replays);
        Assert.AreEqual(1, cell.MatchedWithout.Appearances);
        Assert.AreEqual(-15, cell.Difference);
        request.WithLeavers = true;
        Assert.AreEqual(6, (await provider.GetStatsAsync(request)).Auras!.Picks.Complete);
        request.Filter.DateRange.To = Date.Date.AddDays(3);
        request.Interest = Commander.Abathur;
        request.Brawl = request.Brawl with { View = BrawlStatsView.AuraExamples, Aura = BrawlAura.Ice };
        var example = (await provider.GetStatsAsync(request)).Examples.Single();
        Assert.AreEqual("hash-1", example.ReplayHash);
        Assert.AreEqual(2, example.Appearances);
        Assert.AreEqual(15, example.AvgGain);
    }

    private static Task<string> RenderAuras(BrawlStatsProvider provider, string query) =>
        RenderDashboard(provider, "view=auras&" + query);

    private static async Task<string> RenderDashboard(BrawlStatsProvider provider, string query)
    {
        await using var services = new ServiceCollection().AddLogging().AddSingleton<IStatsService>(new StatsService([provider]))
            .AddSingleton<NavigationManager>(new TestNavigation(query)).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            WebUtility.HtmlDecode((await renderer.RenderComponentAsync<BrawlDashboard>()).ToHtmlString()));
    }
}
