using dsstats.api.Controllers;
using dsstats.db;
using dsstats.dbServices;
using dsstats.shared;
using dsstats.shared.Interfaces;
using dsstats.weblib;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using System.Net;
using System.Net.Http.Json;
using static dsstats.shared.YearHighlight;

namespace dsstats.tests;

[TestClass]
public sealed class YearReviewTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static ReviewPlayer[] Roster(double first, double second) =>
        Enumerable.Range(1, 6).Select(i => new ReviewPlayer(1, RatingType.Standard, i,
            i <= 3 ? 1 : 2, 1000, i <= 3 ? first : second)).ToArray();

    [TestMethod]
    public async Task ProfileLinkAndApiKeepTheSelectedPlayerAndRatingType()
    {
        var toon = new ToonIdDto { Region = 2, Realm = 1, Id = 42 };
        const RatingType type = RatingType.CommandersTE;
        const string url = "/year-in-review/2026/2/1/42?Rt=4";
        Assert.AreEqual(url, YearReviewLinks.PlayerPath(toon, type));
        Assert.AreEqual(url, YearReviewLinks.Summary(new(), toon, type));
        var host = new HostOptions { Kind = HostAppKind.MauiBlazor, WebOrigin = "https://example.org/" };
        Assert.AreEqual("https://example.org" + url, YearReviewLinks.Summary(host, toon, type));

        var service = new Mock<IYearReviewService>();
        var award = new ReplayHighlight("match", Start, 1845.25m);
        var stats = new YearReviewStatistics(1, 850, Wins: 1, PeakRating: 1800.5);
        var contacts = new YearReviewConnections(new("Ally", toon with { Id = 20 }, Commander.Nova, 1, 0), null, null);
        service.Setup(s => s.GetPlayerAsync(toon, type, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new YearReview(type, new() { [StrongestWin] = award }, "Player",
                Statistics: stats, Connections: contacts));
        var controller = new YearReviewController(service.Object);
        Assert.IsInstanceOfType<BadRequestResult>((await controller.Global((RatingType)42, default)).Result);
        using var client = new HttpClient(new ReviewHandler(controller)) { BaseAddress = new("http://localhost/") };
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient("api")).Returns(client);
        var proxy = new apiServices.YearReviewService(factory.Object);
        Assert.IsNull(await proxy.GetGlobalAsync(type));
        var review = await proxy.GetPlayerAsync(toon, type);
        Assert.AreEqual(award, review!.Highlights[StrongestWin]);
        Assert.AreEqual(stats, review.Statistics);
        Assert.AreEqual(contacts, review.Connections);
    }

    private sealed class ReviewHandler(YearReviewController controller) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            if (message.Method == HttpMethod.Get)
            {
                Assert.AreEqual("/api10/YearReview/2026/CommandersTE", message.RequestUri!.AbsolutePath);
                Assert.IsInstanceOfType<NotFoundResult>((await controller.Global(RatingType.CommandersTE, token)).Result);
                return new(HttpStatusCode.NotFound);
            }
            Assert.AreEqual("/api10/YearReview/2026/player", message.RequestUri!.AbsolutePath);
            var request = await message.Content!.ReadFromJsonAsync<PlayerProfileRequest>(token);
            var result = await controller.Player(request!, token);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(((OkObjectResult)result.Result!).Value) };
        }
    }

    [TestMethod]
    public void PersonalWinsAndLossesUseTheOppositeTeamsPregameAverage()
    {
        var personal = new YearReviewCalculator(1);
        var global = new YearReviewCalculator(null);
        void Add(string hash, int duration, int winner, int[] middle, double first, double second)
        {
            var match = new ReviewMatch(1, hash, Start, duration, winner, middle);
            global.Consider(match, Roster(first, second));
            personal.Consider(match, Roster(first, second));
        }

        Add("upset", 900, 1, [2, 60, 810], 1200, 1700);
        Add("strong", 600, 1, [1, 10], 2000, 2100);
        Add("loss", 900, 2, [1, 1], 2300, 1100);
        Add("long", 1000, 2, [2, 30, 200, 300, 450], 2100, 2200);

        var p = personal.Highlights;
        Assert.AreEqual(8, p.Count);
        Assert.AreEqual(2m, p[LongestWinStreak].Value);
        Assert.AreEqual("strong", p[LongestWinStreak].ReplayHash);
        Assert.AreEqual(2m, p[LongestLossStreak].Value);
        Assert.AreEqual("long", p[LongestLossStreak].ReplayHash);
        Assert.AreEqual("long", p[Longest].ReplayHash);
        Assert.AreEqual(3m, p[MostCompetitive].Value);
        Assert.AreEqual(10m, p[GreatestComeback].Value);
        Assert.AreEqual(500m, p[GreatestUnderdogWin].Value);
        Assert.AreEqual(2100m, p[StrongestWin].Value);
        Assert.AreEqual(1100m, p[HardestLoss].Value);
        var g = global.Highlights;
        Assert.AreEqual(6, g.Count);
        Assert.AreEqual(0m, g[GreatestComeback].Value);
        Assert.AreEqual(1200m, g[GreatestUnderdogWin].Value);
        Assert.AreEqual(2150m, g[StrongestReplay].Value);
    }

    [TestMethod]
    public void OnlyGreatestComebackRequiresAtLeastFifteenMinutes()
    {
        var roster = Roster(1400, 1500);
        var shortGame = new ReviewMatch(1, "short", Start, 899, 1, [2, 10, 850, 851]);
        var fullGame = new ReviewMatch(2, "full", Start.AddDays(1), 900, 1, [2, 10, 810]);
        foreach (var review in new[] { new YearReviewCalculator(null), new YearReviewCalculator(1) })
        {
            review.Consider(shortGame, roster);
            Assert.IsFalse(review.Highlights.ContainsKey(GreatestComeback));

            review.Consider(fullGame, roster);
            Assert.AreEqual("full", review.Highlights[GreatestComeback].ReplayHash);
            Assert.AreEqual(10m, review.Highlights[GreatestComeback].Value);
            Assert.AreEqual("short", review.Highlights[MostCompetitive].ReplayHash);
            Assert.AreEqual(2, review.Statistics.Games);
        }
    }

    [TestMethod]
    public void MissingDataOnlyExcludesDependentAwardsAndTiesAreStable()
    {
        var calc = new YearReviewCalculator(null);
        var match = new ReviewMatch(1, "z", Start, 900, 1, []);
        var roster = Roster(1700, 1600);
        calc.Consider(match, roster);
        calc.Consider(match with { Hash = "b", Middle = [2, 1, 500, 300] }, roster);
        calc.Consider(match with { Hash = "a", Time = Start.AddDays(1) }, roster);
        Assert.AreEqual(3, calc.Highlights.Count);
        Assert.AreEqual("b", calc.Highlights[Longest].ReplayHash);
        Assert.IsFalse(calc.Highlights.ContainsKey(GreatestUnderdogWin));

        roster[4] = roster[4] with { Rating = null };
        calc.Consider(match with { Hash = "partial", Middle = [1, 90, 180] }, roster);
        Assert.AreEqual(4m, calc.Highlights[LongestWinStreak].Value);
        Assert.AreEqual(10m, calc.Highlights[GreatestComeback].Value);
        Assert.AreEqual(1m, calc.Highlights[MostCompetitive].Value);
        Assert.AreEqual("b", calc.Highlights[StrongestReplay].ReplayHash);
        Assert.IsFalse(calc.Highlights.ContainsKey(GreatestUnderdogWin));
    }

    [TestMethod]
    public void StatisticsAndContactsFollowQualifyingGamesAndSeparateTeammatesFromOpponents()
    {
        var personal = new YearReviewCalculator(1);
        var global = new YearReviewCalculator(null);
        void Play(int day, bool win, int teammate, int opponent, Commander commander, double? rating, double delta)
        {
            var match = new ReviewMatch(day, $"match{day}", Start.AddDays(day), 600, win ? 1 : 2, []);
            var roster = Roster(1700, 1800);
            roster[0] = roster[0] with { Rating = rating, RatingDelta = delta };
            roster[1] = roster[1] with { PlayerId = teammate, Commander = commander };
            roster[2] = roster[2] with { PlayerId = 10 + day };
            roster[3] = roster[3] with { PlayerId = opponent, Commander = commander };
            roster[4] = roster[4] with { PlayerId = 20 + day };
            roster[5] = roster[5] with { PlayerId = 30 + day };
            personal.Consider(match, roster);
            global.Consider(match, roster);
        }

        Play(1, true, 2, 4, Commander.Nova, null, 6);
        Assert.IsNull(personal.Statistics.PeakRating);
        Assert.IsNull(personal.Nemesis);
        Play(2, true, 2, 4, Commander.Alarak, 1780, 20.25);
        Play(3, false, 2, 5, Commander.Nova, 1810, -15);
        Play(4, false, 4, 5, Commander.Raynor, 1780, -10);

        Assert.AreEqual(new YearReviewStatistics(4, 2400, Wins: 2, PeakRating: 1800.25), personal.Statistics);
        Assert.AreEqual(2, personal.Partner!.PlayerId);
        Assert.AreEqual(3, personal.Partner.Games);
        Assert.AreEqual(2, personal.Partner.Wins);
        Assert.AreEqual(Commander.Nova, personal.Partner.MostPlayed);
        Assert.AreEqual(5, personal.Nemesis!.PlayerId);
        Assert.AreEqual(2, personal.Nemesis.Losses);
        Assert.AreEqual(4, personal.FavoriteVictim!.PlayerId);
        Assert.AreEqual(2, personal.FavoriteVictim.Wins);
        Assert.AreEqual(0, personal.FavoriteVictim.Losses);
        Assert.AreEqual(new YearReviewStatistics(4, 2400, UniquePlayers: 16), global.Statistics);
        Assert.IsNull(global.Partner);
        Assert.IsNull(global.FavoriteVictim);
        Assert.IsNull(global.Nemesis);
    }

    [TestMethod]
    public void StreaksFollowPlayersAcrossTeamChangesAndKeepFirstTies()
    {
        var global = new YearReviewCalculator(null);
        var personal = new YearReviewCalculator(4);
        var roster = Roster(1400, 1500);
        void Play(int day, int winner)
        {
            var match = new ReviewMatch(day, $"day{day}", Start.AddDays(day), 600, winner, []);
            global.Consider(match, roster);
            personal.Consider(match, roster);
        }

        Play(1, 1);
        Assert.IsFalse(personal.Highlights.ContainsKey(LongestWinStreak));
        roster[0] = roster[0] with { Team = 2 };
        roster[3] = roster[3] with { Team = 1 };
        Play(2, 2);
        roster[5] = roster[5] with { Duration = 100 };
        Play(3, 1); // Leaver game is skipped.
        roster[5] = roster[5] with { Duration = 600 };
        Play(4, 2);
        Play(5, 1);
        Play(6, 1);
        Play(7, 2);

        var win = global.Highlights[LongestWinStreak];
        Assert.AreEqual(new HighlightStreak(Start.AddDays(1), 1), win.Streak);
        Assert.AreEqual("day4", win.ReplayHash);
        Assert.AreEqual(3m, win.Value);
        Assert.IsFalse(global.Highlights.ContainsKey(LongestLossStreak));
        var loss = personal.Highlights[LongestLossStreak];
        Assert.AreEqual(new HighlightStreak(Start.AddDays(1), 4), loss.Streak);
        Assert.AreEqual(3m, loss.Value);
        Assert.AreEqual("day4", loss.ReplayHash);
        Assert.AreEqual(2m, personal.Highlights[LongestWinStreak].Value);
        Assert.AreEqual("day6", personal.Highlights[LongestWinStreak].ReplayHash);
        Play(8, 2);
        Play(9, 2);
        Assert.AreEqual(loss, personal.Highlights[LongestLossStreak]);
    }

    [TestMethod]
    public void RejectsUnbalancedTeamsAndLeaversOutsideTheGracePeriod()
    {
        var calc = new YearReviewCalculator(null);
        var match = new ReviewMatch(1, "match", Start, 600, 1, []);
        var roster = Roster(1400, 1800);
        calc.Consider(match, roster[..5]);
        roster[2] = roster[2] with { Team = 2 };
        calc.Consider(match, roster);
        roster[2] = roster[2] with { Team = 1, Duration = 509 };
        calc.Consider(match, roster);
        Assert.AreEqual(0, calc.Highlights.Count);
        Assert.AreEqual(new YearReviewStatistics(0, 0, UniquePlayers: 0), calc.Statistics);
        roster[2] = roster[2] with { Duration = 510 };
        calc.Consider(match, roster);
        Assert.AreEqual(400m, calc.Highlights[GreatestUnderdogWin].Value);
    }

    [TestMethod]
    public async Task GlobalSnapshotAndLiveProfileRespectRatingTypeEligibilityAndJanuaryCutoff()
    {
        await using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        var factory = new TestDbContextFactory<DsstatsContext>(
            new DbContextOptionsBuilder<DsstatsContext>().UseSqlite(connection).Options);
        await using var db = factory.CreateDbContext();
        await db.Database.EnsureCreatedAsync();
        var directory = Directory.CreateTempSubdirectory("dsstats-review-");
        YearReviewService Service() => new(factory,
            Options.Create(new YearReviewOptions { Directory = directory.FullName, Weekly = true }),
            NullLogger<YearReviewService>.Instance);
        var service = Service();
        var toon = new ToonIdDto { Region = 2, Realm = 1, Id = 1 };
        var players = Enumerable.Range(1, 6).Select(id => new Player
        {
            Name = $"Player{id}", ToonId = new() { Region = 2, Realm = 1, Id = id }
        }).ToArray();

        Replay Add(string hash, DateTime date, int duration)
        {
            var game = new Replay
            {
                ReplayHash = hash, Gametime = date, Imported = date, Duration = duration, WinnerTeam = 1,
                PlayerCount = 6, MiddleChanges = [2, 10, 90], GameMode = GameMode.Standard,
                Players = players.Select((player, index) => new ReplayPlayer
                {
                    Player = player, TeamId = index < 3 ? 1 : 2, Duration = duration,
                    Name = $"ReplayName{index}", GamePos = index < 3 ? 3 - index : 9 - index,
                    Race = index == 0 ? Commander.Terran : Commander.Zerg
                }).ToList()
            };
            foreach (var type in new[] { RatingType.Standard, RatingType.All })
            {
                var rr = new ReplayRating { RatingType = type };
                foreach (var p in game.Players)
                {
                    rr.ReplayPlayerRatings.Add(new ReplayPlayerRating
                    {
                        RatingType = type, Player = p.Player, ReplayPlayer = p,
                        RatingBefore = p.TeamId == 1 ? 1300 : type == RatingType.All ? 1520 : 1600,
                        RatingDelta = hash == "january" ? 22.75 : 0
                    });
                }
                game.Ratings.Add(rr);
            }
            db.Replays.Add(game);
            return game;
        }

        try
        {
            Assert.IsNull(await service.GetGlobalAsync(RatingType.Standard));
            Add("first", Start, 610);
            Add("before", Start.AddSeconds(-1), 3000);
            Add("after", Start.AddYears(1), 3000);
            foreach (var rr in Add("preliminary", Start, 2000).Ratings)
                rr.IsPreRating = true;
            foreach (var rr in Add("leaver", Start, 2000).Ratings)
                rr.LeaverType = LeaverType.OneLeaver;
            var loss = Add("loss", Start.AddDays(10), 600);
            loss.WinnerTeam = 2;
            loss.Ratings.Single(r => r.RatingType == RatingType.All).IsPreRating = true;
            Add("earlier", Start.AddDays(5), 600);
            await db.SaveChangesAsync();

            var jan = Start.AddYears(1).AddDays(28);
            await service.RefreshAsync(jan, default);
            var first = await Service().GetGlobalAsync(RatingType.Standard);
            Assert.AreEqual("first", first!.Highlights[Longest].ReplayHash);
            Assert.AreEqual(new YearReviewStatistics(3, 1810, UniquePlayers: 6), first.Statistics);
            Assert.IsNull(first.Connections);
            var teams = first.Highlights[Longest].Teams!;
            Assert.AreEqual(2, teams.Length);
            Assert.IsTrue(teams[0].Won);
            Assert.IsFalse(teams[1].Won);
            CollectionAssert.AreEqual(new[] { "ReplayName2", "ReplayName1", "ReplayName0" },
                teams[0].Players.Select(p => p.Name).ToArray());
            Assert.AreEqual(new HighlightPlayer("ReplayName0", Commander.Terran, false, players[0].PlayerId, toon), teams[0].Players[2]);
            var streak = first.Highlights[LongestWinStreak];
            Assert.AreEqual(2m, streak.Value);
            Assert.AreEqual("earlier", streak.ReplayHash);
            Assert.AreEqual(new HighlightStreak(Start, players.Min(p => p.PlayerId)), streak.Streak);
            Assert.IsTrue(streak.Teams![0].Players.Any(p => p.PlayerId == streak.Streak!.PlayerId));
            Assert.AreEqual(3, teams[1].Players.Length);
            Assert.AreEqual(2, teams[1].TeamId);
            Assert.AreEqual(300m, first.Highlights[GreatestUnderdogWin].Value);
            Assert.AreEqual(220m, (await service.GetGlobalAsync(RatingType.All))!.Highlights[GreatestUnderdogWin].Value);
            Assert.AreEqual(0, (await service.GetGlobalAsync(RatingType.CommandersTE))!.Highlights.Count);
            var empty = await service.GetPlayerAsync(toon, RatingType.CommandersTE);
            Assert.AreEqual(new YearReviewStatistics(0, 0, Wins: 0), empty!.Statistics);
            Assert.IsNull(empty.Connections);
            Assert.IsNull(await service.GetPlayerAsync(toon with { Realm = 2 }, RatingType.Standard));

            var late = Add("january", Start.AddYears(1).AddSeconds(-1), 800);
            late.Imported = jan.AddDays(2);
            foreach (var rr in late.Ratings)
                rr.ReplayPlayerRatings.Remove(rr.ReplayPlayerRatings.Last());
            await db.SaveChangesAsync();
            await service.RefreshAsync(jan.AddDays(2), default);
            Assert.AreEqual("first", (await service.GetGlobalAsync(RatingType.Standard))!.Highlights[Longest].ReplayHash);
            var live = await service.GetPlayerAsync(toon, RatingType.Standard);
            Assert.AreEqual("Player1", live!.PlayerName);
            Assert.AreEqual(new YearReviewStatistics(4, 2610, Wins: 3, PeakRating: 1322.75), live.Statistics);
            Assert.AreEqual(new YearReviewContact("Player2", toon with { Id = 2 }, Commander.Zerg, 3, 1),
                live.Connections!.Partner);
            Assert.AreEqual(new YearReviewContact("Player4", toon with { Id = 4 }, Commander.Zerg, 3, 1),
                live.Connections.Nemesis);
            Assert.AreEqual(live.Connections.Nemesis, live.Connections.FavoriteVictim);
            Assert.AreEqual("january", live.Highlights[Longest].ReplayHash);
            var highlighted = live.Highlights[Longest].Teams!.SelectMany(t => t.Players).Single(p => p.IsProfilePlayer);
            Assert.AreEqual(new HighlightPlayer("ReplayName0", Commander.Terran, true, players[0].PlayerId, toon), highlighted);
            Assert.AreEqual("first", live.Highlights[StrongestWin].ReplayHash);
            Assert.AreEqual(2m, live.Highlights[LongestWinStreak].Value);
            Assert.AreEqual("loss", live.Highlights[LongestLossStreak].ReplayHash);
            var all = await service.GetPlayerAsync(toon, RatingType.All);
            Assert.AreEqual(3m, all!.Highlights[LongestWinStreak].Value);
            Assert.AreEqual(3, all.Statistics!.Games);
            Assert.IsNull(all.Connections!.Nemesis);
            Assert.IsFalse(all.Highlights.ContainsKey(LongestLossStreak));

            var february = Start.AddMonths(13);
            Add("february", Start.AddMonths(9), 1200).Imported = february;
            await db.SaveChangesAsync();
            await service.RefreshAsync(february, default);
            await Service().RefreshAsync(february.AddDays(10), default);
            var final = await service.GetGlobalAsync(RatingType.Standard);
            Assert.IsTrue(final!.IsFinal);
            Assert.AreEqual(february, final.RefreshedUtc);
            Assert.AreEqual("january", final.Highlights[Longest].ReplayHash);
            Assert.AreEqual("february", (await service.GetPlayerAsync(toon, RatingType.Standard))!.Highlights[Longest].ReplayHash);

            // A finalized snapshot from an older version won't be regenerated.
            final.Highlights[LongestLossStreak] = live.Highlights[LongestLossStreak];
            var oldTeam = final.Highlights[Longest].Teams![0];
            oldTeam.Players[2] = oldTeam.Players[2] with { ToonId = null };
            final.Highlights[LongestWinStreak] = final.Highlights[LongestWinStreak] with { Teams = null };
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "2026.json"),
                System.Text.Json.JsonSerializer.Serialize(new[] { final }));
            var legacy = await service.GetGlobalAsync(RatingType.Standard);
            Assert.IsFalse(legacy!.Highlights.ContainsKey(LongestLossStreak));
            Assert.AreEqual(toon, legacy.Highlights[Longest].Teams![0].Players[2].ToonId);
            Assert.AreEqual(toon, legacy.Highlights[LongestWinStreak].Teams![0].Players[2].ToonId);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
