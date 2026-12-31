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
        StringAssert.Contains(html, "Extra · Superscan");
        StringAssert.Contains(html, "Fire · 0:10 · +2 damage");
        StringAssert.Contains(html, "Fire · 0:20 · +2 damage");
        StringAssert.Contains(html, "+4 damage");
        StringAssert.Contains(html, "No Aura pick recorded");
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

    private static async Task<string> Render(ReplayDto replay)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { ["Replay"] = replay });
            var result = await renderer.RenderComponentAsync<ReplayBrawl>(parameters);
            return WebUtility.HtmlDecode(result.ToHtmlString());
        });
    }
}
