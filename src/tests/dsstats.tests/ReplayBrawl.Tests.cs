using dsstats.shared;
using dsstats.weblib.Replays;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net;

namespace dsstats.tests;

[TestClass]
public sealed class ReplayBrawlTests
{
    [TestMethod]
    public async Task ShowsFinalPicksTimesAndEmptySlots()
    {
        var replay = new ReplayDto
        {
            GameMode = GameMode.BrawlCommanders,
            BrawlModifiers = ["Aura", "Aura", "Aura", "Superscan"],
            Players = [new() { Name = "Player", TeamId = 1, AuraPicks = [new("Fire", 224), new("Fire", 448)] }]
        };
        var html = await Render(replay);
        StringAssert.Contains(html, "Aura ×3");
        StringAssert.Contains(html, "Choose one of three bonuses for each Aura slot.");
        StringAssert.Contains(html, "Extra · Superscan");
        StringAssert.Contains(html, "Fire · 0:10 · +2 damage");
        StringAssert.Contains(html, "Fire · 0:20 · +2 damage");
        StringAssert.Contains(html, "+4 damage");
        StringAssert.Contains(html, "No Aura pick recorded");
    }

    [TestMethod]
    public async Task ModifierButtonsDescribeLegacyAndUnknownNames()
    {
        var html = await Render(new()
        {
            GameMode = GameMode.BrawlCommanders,
            BrawlModifiers = ["HeavensDevils", "Downtime", "Forceful", "Shroud", "FutureModifier"]
        });
        StringAssert.Contains(html, "class=\"modifier\"");
        StringAssert.Contains(html, "Heaven’s Devils");
        StringAssert.Contains(html, "Each player gets a random Tychus outlaw.");
        StringAssert.Contains(html, "Refineries have an initial cooldown");
        StringAssert.Contains(html, "Gain the Force Field ability.");
        StringAssert.Contains(html, "Now part of Insight.");
        StringAssert.Contains(html, "Future Modifier");
        StringAssert.Contains(html, "Effect unavailable.");
    }

    [TestMethod]
    [DataRow(GameMode.BrawlCommanders, "Bountiful", true)]
    [DataRow(GameMode.BrawlCommanders, null, true)]
    [DataRow(GameMode.BrawlCommanders, "Bastion", false)]
    [DataRow(GameMode.Commanders, "Bountiful", false)]
    public async Task GasDoublesOnlyBountifulIncomeBeforeCosts(GameMode mode, string? decoded, bool bountiful)
    {
        var replay = new ReplayDto
        {
            GameMode = mode, RegionId = 2, GameStartTime = new DateTime(2026, 1, 1),
            BrawlModifiers = decoded == null ? null : [decoded]
        };
        var player = new ReplayPlayerDto
        {
            Duration = 600, Refineries = [59, 200],
            Spawns = [new() { Breakpoint = Breakpoint.All, Income = 2000 }]
        };
        var html = await RenderComponent<RefineryInfoComponent>(new() { ["Replay"] = replay, ["Player"] = player });
        var (first, second) = bountiful ? (391, 175) : (120, -25);
        StringAssert.Contains(html, $">{first}</td>");
        StringAssert.Contains(html, $">{second}</td>");
        StringAssert.Contains(html, $"Total: {first + second:N0}");
        StringAssert.Contains(html, ((first + second) / 2000d).ToString("P1"));
        Assert.AreEqual(bountiful, html.Contains("2× refinery income"));
        Assert.AreEqual(decoded == null, html.Contains("Scheduled Bountiful"));
    }

    [TestMethod]
    public async Task LabelsScheduledModifiersAndLeavesSelectionsUnknown()
    {
        var replay = new ReplayDto
        {
            GameMode = GameMode.BrawlCommanders, RegionId = 1,
            GameStartTime = new DateTime(2026, 12, 25, 7, 59, 0), Players = [new()]
        };
        var html = await Render(replay);
        StringAssert.Contains(html, "Scheduled Brawl modifiers");
        StringAssert.Contains(html, "Aura ×6");
        StringAssert.Contains(html, "Individual Aura picks are unavailable");
        Assert.IsFalse(html.Contains("Final bonuses"));
        Assert.IsNull(replay.BrawlModifiers);

        replay.BrawlModifiers = ["Superscan", "Bastion"];
        html = await Render(replay);
        Assert.IsFalse(html.Contains("Scheduled Brawl modifiers"));
        Assert.IsFalse(html.Contains("Aura ×6"));
        StringAssert.Contains(html, "Extra · Superscan");
    }

    [TestMethod]
    public async Task DistinguishesLegacyDataFromNonAuraBrawl()
    {
        var replay = new ReplayDto { GameMode = GameMode.BrawlCommanders };
        StringAssert.Contains(await Render(replay), "Brawl information unavailable");
        replay.BrawlModifiers = ["Stockpile", "Stockpile"];
        var html = await Render(replay);
        StringAssert.Contains(html, "Stockpile ×2");
        StringAssert.Contains(html, "no Aura selections");
    }

    private static Task<string> Render(ReplayDto replay) =>
        RenderComponent<ReplayBrawl>(new() { ["Replay"] = replay });

    private static async Task<string> RenderComponent<T>(Dictionary<string, object?> values) where T : IComponent
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var result = await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(values));
            return WebUtility.HtmlDecode(result.ToHtmlString());
        });
    }
}
