using Sc2DirectStrike.Parser;
using dsstats.shared;
using dsstats.parser;
using GameMode = Sc2DirectStrike.Parser.GameMode;

namespace Sc2DirectStrike.Tests;

[TestClass]
public sealed class BrawlTests
{
    private static async Task<ReplayDto> Parse(int number)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "testdata", $"Direct Strike ({number}).SC2Replay");
        return DsstatsParser.ParseReplay((await DsstatsParser.GetSc2Replay(path))!);
    }

    [TestMethod]
    public async Task MixedBrawlUsesControlPlayerIdentityAndRawLoops()
    {
        var dto = await Parse(10912);
        Assert.AreEqual(dsstats.shared.GameMode.BrawlCommanders, dto.GameMode);
        CollectionAssert.AreEqual(new[] { "Aura", "Aura", "Aura", "Aura", "Synergy", "Bastion" }, dto.BrawlModifiers);
        Assert.IsTrue(dto.Players.All(p => p.AuraPicks?.Count == 4));
        AuraPick[] expected = [new("Ice", 3773), new("Force", 3838), new("Water", 3897), new("Ice", 3959)];
        CollectionAssert.AreEqual(expected, dto.Players.Single(p => p.GamePos == 1).AuraPicks);
    }

    [TestMethod]
    public async Task BrawlWithoutAuraAndNormalCommandersDoNotCreatePicks()
    {
        var brawl = await Parse(10147);
        CollectionAssert.AreEqual(new[] { "Brilliance", "Insight", "Sap" }, brawl.BrawlModifiers);
        Assert.IsTrue(brawl.Players.All(p => p.AuraPicks == null));
        var regular = await Parse(10858);
        Assert.IsNull(regular.BrawlModifiers);
        Assert.IsTrue(regular.Players.All(p => p.AuraPicks == null));
        Assert.AreEqual("skipped", await ReplayMetadataReader.EnrichBrawlAsync(Stream.Null, regular, default));
    }

    [TestMethod]
    public void EffectsStackAndIgnoreUnknownAuras()
    {
        var picks = Enum.GetNames<BrawlAura>().Select(name => new AuraPick(name, 100));
        Assert.AreEqual(new AuraBonus(1.5, 3, 45, 4, 3, 8, 50, 23, 40), AuraEffects.Total(picks));
        Assert.AreEqual(default(AuraBonus), AuraEffects.For("Future"));
    }

    [TestMethod]
    public void RepeatedModifiersAndPicksKeepTrackerOrder()
    {
        var replay = new DirectStrikeReplay { GameMode = GameMode.BrawlCommanders };
        var player = new DirectStrikePlayer { GamePos = 3 };
        var tracker = new BrawlTracker(replay);
        for (int n = 0; n < 6; n++)
            for (int id = 0; id < 16; id++)
                tracker.Observe(0, id, "MutationAura", 1, null);
        tracker.Observe(0, 0, "MutationCommanders", 1, null);
        tracker.Observe(0, 1, "WorkerAuraAvailable", 6, player);
        tracker.Observe(100, 1, "WorkerAuraAvailable", -1, player);
        string[] names = ["Force", "Ice", "Force", "Fire", "Fire", "Ice"];
        for (int i = 0; i < names.Length; i++)
            tracker.Observe(15000 + i, 1, "Aura" + names[i], 1, player);

        Assert.AreEqual(6, replay.BrawlModifiers!.Count);
        CollectionAssert.AreEqual(names, player.AuraPicks!.Select(x => x.Name).ToArray());
        Assert.AreEqual(15004, player.AuraPicks![4].GameLoop);
        var total = AuraEffects.Total(player.AuraPicks);
        Assert.AreEqual(new AuraBonus(Range: 2, MoveSpeed: 4, Life: 30, Armor: 2, Damage: 4), total);
    }
}
