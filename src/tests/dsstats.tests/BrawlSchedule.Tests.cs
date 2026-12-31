using dsstats.db;
using dsstats.shared;

namespace dsstats.tests;

[TestClass]
public sealed class BrawlScheduleTests
{
    [TestMethod]
    [DataRow(2025, 1, 1, 0, 2, "Bountiful,Brilliance,Bastion")]
    [DataRow(2025, 1, 2, 23, 2, "Bountiful,Brilliance,Bastion")]
    [DataRow(2025, 1, 3, 0, 2, "Aura,Hallowed,Stronghold")]
    [DataRow(2026, 1, 1, 0, 2, "Bountiful,Brilliance,Bastion")]
    [DataRow(2026, 1, 2, 0, 2, "Aura,Hallowed,Stronghold")]
    [DataRow(2026, 1, 2, 7, 1, "Bountiful,Brilliance,Bastion")]
    [DataRow(2026, 1, 2, 8, 1, "Aura,Hallowed,Stronghold")]
    [DataRow(2025, 7, 25, 12, 2, "Aura,Aura,Aura,Aura,Synergy,Bastion")]
    [DataRow(2026, 7, 24, 12, 2, "Aura,Aura,Aura,Aura,Synergy,Bastion")]
    [DataRow(2025, 11, 14, 12, 2, "Synergy,Stockpile,Stockpile,Stockpile")]
    [DataRow(2026, 12, 25, 7, 1, "Aura,Aura,Aura,Aura,Aura,Aura")]
    [DataRow(2026, 12, 25, 8, 1, "Aura,Aura,Aura,Aura,Bountiful,Synergy")]
    [DataRow(2026, 12, 31, 23, 2, "Aura,Aura,Aura,Aura,Bountiful,Synergy")]
    [DataRow(2026, 1, 1, 7, 1, "Aura,Aura,Aura,Aura,Bountiful,Synergy")]
    public void UsesRegionalStartAndPreservesSlots(int year, int month, int day, int hour, int region, string expected)
    {
        var start = new DateTime(year, month, day, hour, 0, 0);
        var result = BrawlSchedule.Resolve(GameMode.BrawlCommanders, null, region, start);
        Assert.AreEqual(BrawlModifierSource.Scheduled, result.Source);
        Assert.AreEqual(expected, string.Join(",", result.Names));
        Assert.AreEqual(expected.Split(',').Count(x => x == "Aura"), result.AuraSlots);
    }

    [TestMethod]
    public void AllRotationsRepeatOneDayEarlierIn2026()
    {
        for (var day = new DateTime(2025, 1, 2); day.Year == 2025; day = day.AddDays(1))
        {
            var a = BrawlSchedule.Resolve(GameMode.BrawlCommanders, null, 2, day);
            var b = BrawlSchedule.Resolve(GameMode.BrawlCommanders, [], 2, day.AddDays(364));
            Assert.AreEqual(BrawlModifierSource.Scheduled, a.Source);
            Assert.IsTrue(a.Names.SequenceEqual(b.Names));
            Assert.IsTrue(a.Names.Count is >= 3 and <= 6);
            Assert.IsFalse(a.Names.Contains("Superscan"));
        }
    }

    [TestMethod]
    public void RequiresSupportedModeRegionStartAndYearForInference()
    {
        var day = new DateTime(2026, 6, 1);
        Assert.AreEqual(BrawlModifierSource.Unavailable, BrawlSchedule.Resolve(GameMode.BrawlStandard, null, 2, day).Source);
        Assert.AreEqual(BrawlModifierSource.Unavailable, BrawlSchedule.Resolve(GameMode.Commanders, null, 2, day).Source);
        Assert.AreEqual(BrawlModifierSource.Unavailable, BrawlSchedule.Resolve(GameMode.BrawlCommanders, [], 3, day).Source);
        Assert.AreEqual(BrawlModifierSource.Unavailable, BrawlSchedule.Resolve(GameMode.BrawlCommanders, null, 1, null).Source);
        foreach (var date in new[] { new DateTime(2024, 12, 31), new DateTime(2025, 1, 1), new DateTime(2027, 1, 1) })
        {
            var result = BrawlSchedule.Resolve(GameMode.BrawlCommanders, null, 1, date);
            Assert.AreEqual(BrawlModifierSource.Unavailable, result.Source);
            Assert.AreEqual(0, result.Names.Count);
        }
    }

    [TestMethod]
    public void StartTakesPriorityOverEndAndLegacyDuration()
    {
        var game = new ReplayDto
        {
            GameMode = GameMode.BrawlCommanders, RegionId = 2,
            Gametime = new DateTime(2026, 12, 25, 0, 10, 0, DateTimeKind.Utc),
            Duration = 599, WinnerTeam = 1
        };
        Assert.AreEqual(6, BrawlSchedule.Resolve(game).AuraSlots); // Legacy win correction crosses midnight.
        game.WinnerTeam = 0;
        Assert.AreEqual(4, BrawlSchedule.Resolve(game).AuraSlots);
        game.RecordingDurationMs = 610000;
        Assert.AreEqual(6, BrawlSchedule.Resolve(game).AuraSlots);
        game.GameStartTime = game.Gametime.AddMinutes(-9);
        Assert.AreEqual(4, BrawlSchedule.Resolve(game).AuraSlots);
    }

    [TestMethod]
    public void DecodedDataSupersedesInferenceWithoutWritingToReplay()
    {
        var game = new ReplayDto
        {
            GameMode = GameMode.BrawlCommanders, RegionId = 2, GameStartTime = new DateTime(2026, 12, 19),
            Players = [new()]
        };
        Assert.AreEqual(BrawlModifierSource.Unavailable, BrawlSchedule.Resolve(game, includeScheduled: false).Source);
        Assert.AreEqual(6, BrawlSchedule.Resolve(game).AuraSlots);
        Assert.IsNull(game.BrawlModifiers);
        Assert.IsNull(game.Players.Single().AuraPicks);
        Assert.IsNull(BrawlData.Modifiers(game));

        game.BrawlModifiers = ["FutureModifier", "Superscan", "Aura", "Aura"];
        var result = BrawlSchedule.Resolve(game);
        Assert.AreEqual(BrawlModifierSource.Decoded, result.Source);
        Assert.AreEqual(2, result.AuraSlots);
        Assert.IsTrue(game.BrawlModifiers.SequenceEqual(result.Names));
        game.GameStartTime = null;
        game.RegionId = 3;
        Assert.AreEqual(BrawlModifierSource.Decoded, BrawlSchedule.Resolve(game, includeScheduled: false).Source);
    }
}
