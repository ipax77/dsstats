using dsstats.shared;
using dsstats.shared.UpgradeImpact;
using dsstats.weblib.UpgradeImpact;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace dsstats.tests;

[TestClass]
public sealed class UpgradeImpactCalculatorTests
{
    private static readonly ImpactWeapon Rifle = new(1, "C-14 Gauss Rifle", 1,
        WeaponTarget.Ground | WeaponTarget.Air, 6, 1, []);
    private static readonly ImpactUnit Zergling = new(1, Commander.Zerg, "Zergling", 35, 0,
        0, 0, DsUnitType.Light | DsUnitType.Biological, WeaponTarget.Ground, []);
    private static readonly ImpactUnit Zealot = Zergling with
        { Commander = Commander.Protoss, Name = "Zealot", Life = 100, Armor = 1, Shields = 50 };

    private static UpgradeImpactCalculator Resolve(ImpactWeapon weapon, ImpactUnit target)
    {
        var (calculator, reason) = UpgradeImpactCalculator.Resolve(weapon, target);
        Assert.IsNotNull(calculator, reason);
        return calculator;
    }

    [TestMethod]
    public void SlicingGlaveUnlocksTheAuditedAirWeaponWithoutAddingDamageTwice()
    {
        var unit = Zergling with
        {
            Commander = Commander.Dehaka, Name = "Primal Mutalisk", UpgradeNames = ["Slicing Glave"],
            Weapons = [
                new(1, "Glave Wurm", 1, WeaponTarget.Ground | WeaponTarget.Air, 14, 1, []),
                new(2, "Slicing Glave", 1, WeaponTarget.Air, 28, 2, [])
            ]
        };
        var army = new ImpactArmy([unit], []);
        Assert.AreEqual("Glave Wurm", army.Units.Single().Weapons.Single().Name);
        army.Set(army.Research.Single(), true);
        var weapon = army.Units.Single().Weapons.Single(w => w.Targets == WeaponTarget.Air);
        var attack = Resolve(weapon, Zergling with { Movement = WeaponTarget.Air });
        Assert.AreEqual((28, 2), (attack.Damage, attack.Scaling));
    }

    [TestMethod]
    public void MarineMatrixAndBanelingBreakpoint()
    {
        var attack = Resolve(Rifle, Zergling);
        long[,] expected = { { 6, 5, 5, 4 }, { 7, 6, 5, 5 }, { 9, 7, 6, 5 }, { 12, 9, 7, 6 } };
        for (int armor = 0; armor < 4; armor++)
        for (int weapon = 0; weapon < 4; weapon++)
            Assert.AreEqual(expected[armor, weapon], attack.Volleys(new(weapon, armor, 0)));

        var baneling = Resolve(Rifle, Zergling with { Life = 30 });
        Assert.AreEqual(5L, baneling.Volleys(new(1, 0, 0)));
        Assert.AreEqual(4L, baneling.Volleys(new(2, 0, 0)));
    }

    [TestMethod]
    public void ShieldAndHealthArmorAreIndependent()
    {
        var attack = Resolve(Rifle, Zealot);
        CollectionAssert.AreEqual(new long[] { 29, 34, 42, 59 },
            Enumerable.Range(0, 4).Select(a => attack.Volleys(new(0, a, 0))).ToArray());
        CollectionAssert.AreEqual(new long[] { 29, 30, 33, 37 },
            Enumerable.Range(0, 4).Select(s => attack.Volleys(new(0, 0, s))).ToArray());
        Assert.AreEqual(24L, attack.Volleys(new(1, 0, 0)));
        var sentry = Resolve(Rifle with { Name = "Disruption Beam (+4 vs shields)" }, Zealot);
        Assert.AreEqual(22L, sentry.Volleys(new(1, 0, 0)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => attack.Volleys(new(0, 0, 4)));
    }

    [TestMethod]
    public void ShieldBreakAndPartialFinalVolley()
    {
        var pair = Rifle with { Hits = 2 };
        // Hit 1 exactly removes six shields. Hit 2 does five to life. A third hit is needed.
        Assert.AreEqual(2L, Resolve(pair, Zealot with { Shields = 6, Life = 6 }).Volleys(default));
        // Hit 1 now carries two points across the shield, reduced to one by health armor.
        Assert.AreEqual(1L, Resolve(pair, Zealot with { Shields = 4, Life = 6 }).Volleys(default));
        Assert.AreEqual(2L, Resolve(pair, Zealot with { Shields = 4, Life = 6, ShieldArmor = 1 }).Volleys(default));
    }

    [TestMethod]
    public void ApplyArmorToEachHitAndUseBonusTotals()
    {
        var reaper = Resolve(Rifle with { Damage = 4, Hits = 2 }, Zergling with { Life = 500, Armor = 2 });
        CollectionAssert.AreEqual(new long[] { 500, 500, 250, 125 },
            Enumerable.Range(0, 4).Select(w => reaper.Volleys(new(w, 3, 0))).ToArray());
        var weapon = Rifle with { Scaling = 0, Bonuses = [new(DsUnitType.Light, 10, 2)] };
        Assert.AreEqual(3L, Resolve(weapon, Zergling).Volleys(new(1, 0, 0)));
        Assert.AreEqual(6L, Resolve(weapon, Zergling with { Attributes = DsUnitType.Armored }).Volleys(new(3, 0, 0)));
        var ambiguous = weapon with { Bonuses = [.. weapon.Bonuses, new(DsUnitType.Biological, 9, 1)] };
        Assert.IsNull(UpgradeImpactCalculator.Resolve(ambiguous, Zergling).Calculator);
        Assert.IsNull(UpgradeImpactCalculator.Resolve(Rifle with { Hits = 0 }, Zergling).Calculator);
        Assert.IsNull(UpgradeImpactCalculator.Resolve(Rifle with { Targets = WeaponTarget.Air }, Zergling).Calculator);
    }

    [TestMethod]
    public async Task BuildsSelectionOpensTheMatchingDefensiveGroupAndMatrix()
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var marine = Zergling with { Commander = Commander.Terran, Name = "Marine", Weapons = [Rifle] };
        var focus = new ImpactSelection(1, 1, 1, "", "", ImpactAxis.Shields, new(1, 0, 0), 24, 26, [], []);
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var rendered = await renderer.RenderComponentAsync<UpgradeImpact>(
                ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(UpgradeImpact.Attackers)] = new[] { marine },
                    [nameof(UpgradeImpact.Defenders)] = new[] { Zealot },
                    [nameof(UpgradeImpact.Selection)] = focus
                }));
            var html = System.Net.WebUtility.HtmlDecode(rendered.ToHtmlString());
            StringAssert.Contains(html, "Shield levels");
            StringAssert.Contains(html, "Marine → Zealot");
            StringAssert.Contains(html, "from 24 to 26 volleys");
        });
    }

    [TestMethod]
    public async Task MatrixLabelsAndHighlightsFollowEachAxis()
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var attacker = Zergling with { Commander = Commander.Terran, Name = "Marine", Weapons = [Rifle] };
        var pair = ImpactMatchup.Create([attacker], [Zealot]).Single();
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            foreach (var axis in Enum.GetValues<ImpactAxis>())
            {
                var rendered = await renderer.RenderComponentAsync<ImpactMatrix>(
                    ParameterView.FromDictionary(new Dictionary<string, object?>
                    {
                        [nameof(ImpactMatrix.Pair)] = pair,
                        [nameof(ImpactMatrix.Axis)] = axis,
                        [nameof(ImpactMatrix.Levels)] = new ImpactLevels(1, 0, 0)
                    }));
                var html = System.Net.WebUtility.HtmlDecode(rendered.ToHtmlString());
                for (int w = 0; w <= 3; w++) StringAssert.Contains(html, $">W{w}</th>");
                StringAssert.Contains(html, axis == ImpactAxis.Shields ? "Shields ↓" : "Armor ↓");
                var after = axis switch { ImpactAxis.Weapons => 21, ImpactAxis.Armor => 28, _ => 26 };
                StringAssert.Contains(html, $"from 24 to {after} volleys");
                StringAssert.Contains(html, "<td class=\"before\"");
                StringAssert.Contains(html, "<td class=\"after\"");
            }
        });
    }

    [TestMethod]
    [DataRow(ImpactAxis.Armor)]
    [DataRow(ImpactAxis.Weapons)]
    public async Task ComparisonShowsBothDirectionsFromUpgradingUnitsPerspective(ImpactAxis axis)
    {
        var marine = Zergling with { Id = 2, Commander = Commander.Terran, Name = "Marine", Life = 45, Weapons = [Rifle] };
        var hydra = Zergling with { Name = "Hydralisk", Life = 90,
            Weapons = [Rifle with { Id = 3, Name = "Needle Spines", Damage = 12 }] };
        var pair = axis == ImpactAxis.Armor
            ? ImpactMatchup.Create([marine], [hydra]).Single()
            : ImpactMatchup.Create([hydra], [marine]).Single();

        var html = await RenderComparison(pair, axis);
        StringAssert.Contains(html, "Marine volleys to kill you");
        StringAssert.Contains(html, "Volleys to kill Marine");
        foreach (var value in new[] { "15", "18", "23", "30", "4", "3" })
            StringAssert.Contains(html, $">{value}</strong>");
        foreach (var delta in new[] { "+3", "+5", "+7", "-1", "+20.0%", "+27.8%", "+30.4%", "-25.0%" })
            StringAssert.Contains(html, $">{delta}</");
    }

    [TestMethod]
    [DataRow("Twin Gatling Cannon", WeaponTarget.Ground, "Ground gun", "Air gun")]
    [DataRow("Lanzer Torpedoes", WeaponTarget.Air, "Air gun", "Ground gun")]
    public async Task ComparisonRestrictsCounterattacksToTheFiringVikingForm(
        string weapon, WeaponTarget movement, string expected, string excluded)
    {
        var viking = Zergling with
        {
            Commander = Commander.Terran, Name = "Viking", Movement = WeaponTarget.Air | WeaponTarget.Ground,
            Weapons = [Rifle with { Name = weapon, Targets = movement }]
        };
        var enemy = Zergling with
        {
            Id = 2, Movement = movement,
            Weapons = [Rifle with { Id = 2, Name = "Ground gun", Targets = WeaponTarget.Ground },
                       Rifle with { Id = 3, Name = "Air gun", Targets = WeaponTarget.Air }]
        };
        var pair = ImpactMatchup.Create([viking], [enemy]).Single();
        var html = await RenderComparison(pair, ImpactAxis.Weapons);
        StringAssert.Contains(html, $"uses {expected}");
        Assert.IsFalse(html.Contains(excluded));
    }

    [TestMethod]
    public async Task CombatImpactMatchesMarineAndHydraliskTimingsFromEitherPerspective()
    {
        var marine = Zergling with { Id = 2, Commander = Commander.Terran, Name = "Marine", Life = 55,
            Weapons = [Rifle with { IntervalSeconds = 0.61m }] };
        var hydra = Zergling with { Name = "Hydralisk", Life = 90,
            Weapons = [Rifle with { Id = 3, Damage = 12, IntervalSeconds = 0.59m }] };
        var incoming = ImpactMatchup.Create([marine], [hydra]).Single();
        var outgoing = ImpactMatchup.Create([hydra], [marine]).Single();
        var result = CombatImpact.Compare(incoming, outgoing, ImpactAxis.Armor, default, default);
        Assert.AreEqual(15L, result.Before);
        Assert.AreEqual(18L, result.After);
        Assert.AreEqual(8.54m, result.SecondsBefore);
        Assert.AreEqual(10.37m, result.SecondsAfter);
        Assert.AreEqual(1.83m, result.ExtraSurvival);
        Assert.AreEqual(3.10m, decimal.Round(result.ExtraAttacks!.Value, 2));
        Assert.AreEqual(37.2m, decimal.Round(result.ExtraDamage!.Value, 1));
        foreach (var html in new[] { await RenderComparison(incoming, ImpactAxis.Armor),
                                     await RenderComparison(outgoing, ImpactAxis.Weapons) })
        {
            StringAssert.Contains(html, ">Combat Impact</summary>");
            StringAssert.Contains(html, "15 → 18");
            StringAssert.Contains(html, $"+{1.83m:0.00} s");
            StringAssert.Contains(html, $"+{3.1m:0.00}");
            StringAssert.Contains(html, $"+{37.2m:0.0}");
        }
    }

    [TestMethod]
    public void CombatImpactAccountsForMultiHitAttacksShieldsAndMissingIntervals()
    {
        var enemy = Zergling with { Weapons = [Rifle with { IntervalSeconds = 1 }], Armor = 1 };
        var own = Zealot with { Weapons = [Rifle with { IntervalSeconds = 0.5m, Hits = 2 }] };
        var incoming = ImpactMatchup.Create([enemy], [own]).Single();
        var outgoing = ImpactMatchup.Create([own], [enemy]).Single();
        var result = CombatImpact.Compare(incoming, outgoing, ImpactAxis.Shields, default, new(2, 1, 0));
        // Two hits of 6 per volley, two volleys per second.
        Assert.IsTrue(result.ExtraSurvival > 0);
        Assert.AreEqual(result.ExtraSurvival * 2, result.ExtraAttacks);
        Assert.AreEqual(result.ExtraSurvival * 24, result.ExtraDamage);
        var oneWay = CombatImpact.Compare(incoming, null, ImpactAxis.Shields, default, default);
        Assert.AreEqual(result.ExtraSurvival, oneWay.ExtraSurvival);
        Assert.IsNull(oneWay.ExtraAttacks);
        Assert.IsNull(oneWay.ExtraDamage);
        var unknown = CombatImpact.Compare(incoming with { Weapon = Rifle }, outgoing, ImpactAxis.Shields, default, default);
        Assert.IsNull(unknown.ExtraSurvival);
        Assert.IsNull(unknown.ExtraDamage);
    }

    [TestMethod]
    public async Task ComparisonRetainsSupportedDirectionWhenOpponentCannotFireBack()
    {
        var marine = Zergling with { Id = 2, Commander = Commander.Terran, Name = "Marine", Weapons = [Rifle] };
        var pair = ImpactMatchup.Create([marine], [Zergling]).Single();
        var html = await RenderComparison(pair, ImpactAxis.Weapons);
        StringAssert.Contains(html, "No weapon data for Zergling.");
        StringAssert.Contains(html, "Volleys to kill Zergling");
        StringAssert.Contains(html, ">6</strong>");
    }

    private static async Task<string> RenderComparison(ImpactMatchup pair, ImpactAxis axis)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var rendered = await renderer.RenderComponentAsync<UpgradeComparison>(
                ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    [nameof(UpgradeComparison.Pair)] = pair,
                    [nameof(UpgradeComparison.Axis)] = axis
                }));
            return System.Net.WebUtility.HtmlDecode(rendered.ToHtmlString());
        });
    }

    [TestMethod]
    public void MatchupsFilterTargetsAndFlagUncertainOrUnsupportedCases()
    {
        var marine = Zergling with { Commander = Commander.Terran, Name = "Marine",
            Weapons = [Rifle, Rifle with { Targets = WeaponTarget.Air }] };
        var nova = Zergling with { Commander = Commander.Nova, Name = "Nova" };
        var row = ImpactMatchup.Create([marine], [nova]).Single();
        Assert.AreEqual("Infantry weapons", row.Upgrade(ImpactAxis.Weapons));
        Assert.IsNull(row.Assumption(default, ImpactAxis.Weapons));
        Assert.IsNotNull(row.Assumption(default, ImpactAxis.Armor));
        var tank = marine with
        {
            Name = "Siege Tank",
            Weapons = [Rifle with { Name = "90mm Cannons" }, Rifle with { Name = "Crucio Shock Cannon" }]
        };
        CollectionAssert.AreEqual(new[] { "Tank mode", "Siege mode" },
            ImpactMatchup.Create([tank], [nova]).Select(p => p.Form).ToArray());
        var strike = marine with { Weapons = [Rifle with { Name = "Precision Strike" }] };
        var unsupported = ImpactMatchup.Create([strike], [Zergling]).Single();
        Assert.IsNull(unsupported.Calculator);
        Assert.IsNotNull(unsupported.Unsupported);
    }
}
