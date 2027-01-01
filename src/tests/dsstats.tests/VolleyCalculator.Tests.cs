using dsstats.dbServices.Builds;
using dsstats.shared;

namespace dsstats.tests;

[TestClass]
public sealed class VolleyCalculatorTests
{
    [TestMethod]
    [DataRow("HornerSovereignBattlecruiser", "HeavySiegeTank", "Mini Yamato Gun", 0, "3222")]
    [DataRow("HornerSovereignBattlecruiser", "StrikeGoliath", "Mini Yamato Gun", 0, "3322")]
    [DataRow("HornerSovereignBattlecruiser", "StrikeGoliath", "Mini Yamato Gun", 3, "3322")]
    [DataRow("HornerSovereignBattlecruiser", "RaidLiberator", "Mini Yamato Gun", 0, "3322")]
    [DataRow("HornerSovereignBattlecruiser", "HeroNovaWaveUnit", "Mini Yamato Gun", 0, "2221")]
    [DataRow("HornerSovereignBattlecruiser", "SpecOpsGhost", "Mini Yamato Gun", 0, "2221")]
    [DataRow("HornerDeimosVikingAssault", "EliteMarine", "Gatling Cannon", 0, "9877")]
    [DataRow("HornerDeimosVikingFighter", "RaidLiberator", "Lanzer Torpedos", 0, "7665")]
    [DataRow("HornerDeimosVikingFighter", "RaidLiberator", "Lanzer Torpedos", 2, "7765")]
    [DataRow("HornerStrikeFighter", "MarauderCommando", "Precision Strike", 0, "2222")]
    [DataRow("HornerStrikeFighter", "HellbatRanger", "Precision Strike", 0, "4444")]
    [DataRow("HornerStrikeFighter", "HeavySiegeTank", "Precision Strike", 0, "3333")]
    [DataRow("HornerStrikeFighter", "StrikeGoliath", "Precision Strike", 0, "3333")]
    [DataRow("HornerStrikeFighter", "StrikeGoliath", "Precision Strike", 3, "3333")]
    public void PilotWeaponTable(string own, string enemy, string weapon, int armor, string counts)
    {
        var result = Scenario(own, enemy, UpgradeDirection.Weapons, armor);
        var match = result.Matchups.Single(p => p.Weapon == weapon);
        Assert.AreEqual(counts, string.Concat(match.Levels.Select(l => l.Volleys)));
        if (weapon is "Precision Strike" or "Gatling Cannon")
        {
            Assert.AreEqual(BreakpointEvidence.NeedsReview, match.Evidence);
            Assert.IsTrue(match.Changes.All(c => c.Priority == UpgradePriority.Unranked));
        }
        if (weapon == "Precision Strike" && armor == 3)
            Assert.IsTrue(match.Levels.All(l => l.DamagePerHit == 175 && l.Armor == 0));
        if (weapon == "Lanzer Torpedos" && armor == 2)
            Assert.AreEqual(444, match.Levels[1].DamagePerHit * 12);
        if (weapon == "Mini Yamato Gun" && enemy == "StrikeGoliath")
        {
            Assert.AreEqual(2, result.Matchups.Count);
            Assert.AreEqual("Overcharged Reactor", match.Prerequisite);
            Assert.AreEqual(armor == 0 ? 478 : 472, match.Levels[2].DamagePerHit * 2);
            Assert.AreEqual(UpgradePriority.High, match.Changes[1].Priority);
            Assert.AreEqual(UpgradePriority.Unranked, match.Changes[2].Priority);
            Assert.AreEqual(200, match.Changes[1].IncrementalCost);
            Assert.AreEqual(325, match.Changes[1].CumulativeCost);
            Assert.AreEqual(100, match.PrerequisiteCost);
        }
    }

    // Retain the proposal's original assumptions as regressions, separate from
    // the conflicting attack data in the published game catalog.
    [TestMethod]
    [DataRow(18, 2, 2, 150, 0, 0, "5444")]
    [DataRow(175, 18, 1, 350, 1, 0, "3222")]
    [DataRow(175, 18, 1, 550, 0, 0, "4333")]
    [DataRow(175, 18, 1, 400, 1, 0, "3322")]
    [DataRow(175, 18, 1, 450, 1, 0, "3332")]
    [DataRow(175, 18, 1, 450, 1, 3, "3332")]
    public void OriginalDatabasePredictions(int damage, int scaling, int hits, int hp, int armor, int enemy, string counts)
    {
        var attack = new AttackProfile(damage, scaling, hits, WeaponTarget.Ground, hp, armor, WeaponTarget.Ground);
        var (levels, _) = VolleyCalculator.Calculate(attack, UpgradeDirection.Weapons, enemy);
        Assert.AreEqual(counts, string.Concat(levels.Select(l => l.Volleys)));
        if (enemy == 3) Assert.AreEqual(450, levels[3].DamagePerHit * 2);
    }

    [TestMethod]
    [DataRow("HornerHellbat", 8, 3)]
    [DataRow("HornerHellion", 3, 3)]
    [DataRow("HornerReaper", 2, 2)]
    [DataRow("HornerWidowMine", 3, 3)]
    public void ArmorDependsOnEnemyLevel(string raw, int before, int remaining)
    {
        UpgradeMatchup Match(int level) => Scenario(raw, "StrikeGoliath", UpgradeDirection.Armor, level).Matchups.Single();
        var match = Match(1);
        Assert.AreEqual(before, match.Levels[0].Volleys);
        Assert.AreEqual(before + 1, match.Levels[1].Volleys);
        Assert.AreEqual(remaining, match.TargetLife - before * match.Levels[1].DamagePerHit);
        Assert.AreEqual(0, Match(2).Changes[0].Improvement);
        Assert.AreEqual(raw == "HornerHellbat", Match(0).Changes[0].Improvement > 0);
        if (raw == "HornerHellbat")
            Assert.AreEqual(1, match.TargetLife - 9 * Match(0).Levels[1].DamagePerHit);
    }

    [TestMethod]
    public void UnsupportedMechanicsAndAmbiguousFormsAreExcluded()
    {
        var valid = new AttackProfile(8, 1, 2, WeaponTarget.Ground, 45, 1, WeaponTarget.Ground);
        AttackProfile[] invalid = [valid with { Scaling = null }, valid with { Targets = WeaponTarget.None },
            valid with { Movement = WeaponTarget.Air }, valid with { Damage = 1 }, valid with { Shields = 1 },
            valid with { Hits = 0 }];
        foreach (var profile in invalid)
        {
            var result = VolleyCalculator.Calculate(profile, UpgradeDirection.Weapons, 0);
            Assert.IsEmpty(result.Levels);
            Assert.IsNotNull(result.Exclusion);
        }
        Assert.IsEmpty(Scenario("DeimosViking", "EliteMarine", UpgradeDirection.Weapons, 0).Matchups);
        Assert.IsEmpty(Scenario("HornerDeimosVikingFighter", "EliteMarine", UpgradeDirection.Weapons, 0).Matchups);
        Assert.IsEmpty(Scenario("HornerDeimosVikingAssault", "RaidLiberator", UpgradeDirection.Weapons, 0).Matchups);
    }

    [TestMethod]
    public void FixedWeaponsAndNonLethalChangesRemainVisible()
    {
        var profile = new AttackProfile(8, 0, 2, WeaponTarget.Ground, 45, 1, WeaponTarget.Ground);
        var (levels, _) = VolleyCalculator.Calculate(profile, UpgradeDirection.Weapons, 0);
        Assert.IsTrue(levels.All(l => l.Volleys == 4 && l.DamagePerHit == 7));
        var (scaled, _) = VolleyCalculator.Calculate(profile with { Scaling = 1 }, UpgradeDirection.Weapons, 0);
        Assert.AreEqual(3, scaled[1].Volleys);
        Assert.AreEqual(3, scaled[2].Volleys);
        Assert.AreNotEqual(scaled[1].DamagePerHit, scaled[2].DamagePerHit);
        VolleyChange First(double exposure) => VolleyCalculator.Compare(scaled, UpgradeDirection.Weapons,
            exposure, BreakpointEvidence.Verified, new(), [125, 200, 250])[0];
        Assert.AreEqual(UpgradePriority.High, First(.2).Priority);
        Assert.AreEqual(UpgradePriority.Medium, First(.1).Priority);
        Assert.AreEqual(UpgradePriority.Situational, First(.09).Priority);
        Assert.AreEqual(.05, First(.2).Score, .0001);
        var change = VolleyCalculator.Compare(scaled, UpgradeDirection.Weapons,
            1, BreakpointEvidence.Verified, new(), [125, 200, 250])[1];
        Assert.AreEqual(200, change.IncrementalCost);
        Assert.AreEqual(325, change.CumulativeCost);
        Assert.AreEqual(UpgradePriority.Unranked, change.Priority);
    }

    private static UpgradeBreakpointResponse Scenario(string own, string enemy, UpgradeDirection direction, int level)
    {
        var publication = PilotBalance.Current.Value;
        var sample = new PairedSampleBuilder { Count = 10, Own = { [own] = 2 }, Enemy = { [enemy] = 3 } };
        var pair = new PairedSampleBuilder.PairExposure { Count = 10 };
        pair.Replays.UnionWith(Enumerable.Range(1, 10));
        sample.Pairs[(own, enemy)] = pair;
        var builds = new BuildsRequest { Interest = Commander.Horner, Versus = Commander.Nova };
        return PilotMatchups.Calculate(new(builds, direction, level), Data.GetTimePeriodInfo(builds.TimePeriod),
            sample.Snapshot(), publication.Data, publication.Revision, publication.VerifiedCosts, new());
    }
}
