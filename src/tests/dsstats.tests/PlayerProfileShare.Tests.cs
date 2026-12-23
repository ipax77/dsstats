using dsstats.shared;
using dsstats.shared.Extensions;
using dsstats.weblib.Players.Profile;
using System.Collections.Frozen;

namespace dsstats.tests;

[TestClass]
public sealed class PlayerProfileShareTests
{
    [TestMethod]
    public void PreviewShowsCategoryRankWinRateAndMain()
    {
        var profile = new PlayerProfilePreview("pax", 2, new()
        {
            RatingType = RatingType.Commanders, Rating = 1846.9, Pos = 124,
            Games = 3421, Wins = 1943, Main = Commander.Kerrigan
        });
        var preview = PlayerProfileShare.FormatPreview(profile, RatingType.Commanders);
        Assert.AreEqual("pax (EU) · Direct Strike · Commanders | dsstats", preview.Title);
        Assert.AreEqual("🏆 Rank #124 · Rating 1,847\n🎮 3,421 games · 56.8% win rate\n⭐ Main commander — Kerrigan", preview.Description);
    }

    [TestMethod]
    public void UnrankedAndUnratedProfilesDoNotInventStats()
    {
        var profile = new PlayerProfilePreview("Alpha", 1, new() { Games = 1, Wins = 1, Rating = 1250, Main = Commander.Protoss });
        var preview = PlayerProfileShare.FormatPreview(profile, RatingType.StandardTE);
        Assert.AreEqual("Alpha (NA) · Direct Strike · Standard TE | dsstats", preview.Title);
        Assert.AreEqual("🏆 Unranked · Rating 1,250\n🎮 1 game · 100.0% win rate\n⭐ Main race — Protoss", preview.Description);
        foreach (var rating in new PlayerRatingListItem?[] { null, new() })
        {
            var empty = PlayerProfileShare.FormatPreview(profile with { Rating = rating }, RatingType.All);
            Assert.AreEqual("No rated games in this category yet.", empty.Description);
        }
    }

    [TestMethod]
    public void ProfileCategoryOverridesUrlWithoutChangingLeaderboard()
    {
        var map = new Dictionary<string, string>
        {
            ["RatingType"] = "Rt", ["RegionId"] = "Region", ["Name"] = "Name", ["ToonIdString"] = "Player"
        }.ToFrozenDictionary();
        var request = new PlayerRatingsRequest { RatingType = RatingType.Standard, ToonIdString = "226401x2x1" };
        var query = request.BuildQueryParams(map, RatingType.Commanders);
        Assert.AreEqual("226401x2x1", query["Player"]);
        Assert.AreEqual((int)RatingType.Commanders, query["Rt"]);
        Assert.IsNull(request.BuildQueryParams(map, RatingType.All)["Rt"]);
        Assert.AreEqual((int)RatingType.Standard, request.BuildQueryParams(map)["Rt"]);
    }
}
