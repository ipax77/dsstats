using dsstats.shared;
using dsstats.weblib.Replays;

namespace dsstats.tests;

[TestClass]
public sealed class ReplaySharePreviewTests
{
    [TestMethod]
    public void GroupsCommandersByTeamAndGamePosition()
    {
        var replay = new ReplayDto
        {
            GameMode = GameMode.Commanders,
            Duration = 481,
            WinnerTeam = 2,
            Players =
            [
                new() { TeamId = 2, GamePos = 5, Name = "Dawn", Race = Commander.Nova },
                new() { TeamId = 1, GamePos = 2, Name = "Breeze", Race = Commander.Kerrigan },
                new() { TeamId = 2, GamePos = 4, Name = "Cloud", Race = Commander.Raynor },
                new() { TeamId = 1, GamePos = 1, Name = "Ash", Race = Commander.Zagara }
            ]
        };

        var preview = ReplayHelper.FormatSharePreview(replay);

        Assert.AreEqual("Direct Strike Commanders · Team 2 wins in 8:01 | dsstats", preview.Title);
        Assert.AreEqual("Team 1 — Ash (Zagara), Breeze (Kerrigan)\nTeam 2 — Cloud (Raynor), Dawn (Nova)", preview.Description);
    }

    [TestMethod]
    public void ShowsStandardRacesWithoutGuessingAnUnknownWinner()
    {
        var replay = new ReplayDto
        {
            GameMode = GameMode.Standard,
            Duration = 3661,
            Players =
            [
                new() { TeamId = 1, Name = "A&B", Race = Commander.Terran },
                new() { TeamId = 2, Name = "雪", Race = Commander.Protoss }
            ]
        };

        var preview = ReplayHelper.FormatSharePreview(replay);

        Assert.AreEqual("Direct Strike Standard · 01:01:01 | dsstats", preview.Title);
        Assert.AreEqual("Team 1 — A&B (Terran)\nTeam 2 — 雪 (Protoss)", preview.Description);
    }

    [TestMethod]
    public void UnavailableReplayKeepsGenericPreview()
    {
        var preview = ReplayHelper.FormatSharePreview(null);
        Assert.AreEqual("Direct Strike replay | dsstats", preview.Title);
        Assert.AreEqual("Open this replay on dsstats.", preview.Description);
    }
}
