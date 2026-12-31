using System.Net;
using System.Text.Json.Nodes;
using System.Text.Json;
using sc2arcade.crawler.V2;
using dsstats.shared;
using dsstats.shared.Arcade;
using dsstats.dbServices;
using dsstats.shared.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using sc2arcade.crawler;

namespace dsstats.tests;

[TestClass]
public class ArcadeProductionCrawlerTests
{
    [TestMethod]
    [DataRow("3V3", GameMode.Standard)]
    [DataRow("Weekly Brawl Cmdrs", GameMode.BrawlCommanders)]
    public async Task ProductionPageImportsSixPlayersAndRevisitsUnresolvedLobbiesOnLaterRuns(string variant, GameMode mode)
    {
        var lobby = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "sc2arcade-v2-lobby.json")))!;
        lobby["variant"]!["name"] = variant;
        var players = lobby["match"]!["match"]!["players"]!.AsArray();
        var winner = players.Single(p => (string?)p!["result"] == "win")!;
        winner.AsObject().Remove("result");
        var imports = new Mock<IImportService>();
        var submitted = new List<ArcadeReplayDto>();
        imports.Setup(s => s.ImportArcadeReplays(It.IsAny<List<ArcadeReplayDto>>(), It.IsAny<CancellationToken>()))
            .Callback<List<ArcadeReplayDto>, CancellationToken>((replays, _) => submitted.AddRange(replays))
            .Returns(Task.CompletedTask);
        using var services = new ServiceCollection().AddSingleton(imports.Object)
            .AddSingleton(Mock.Of<IRatingService>()).BuildServiceProvider();
        var handler = new Handler(req => new(HttpStatusCode.OK)
        {
            Content = new StringContent(req.RequestUri!.AbsolutePath.Contains("/maps/1/")
                ? new JsonObject { ["items"] = new JsonArray(lobby.DeepClone()), ["next"] = null }.ToJsonString()
                : """{"items":[],"next":null}""")
        });
        var crawler = Crawler(services, handler, new(new Clock()));
        var cutoff = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);
        await crawler.GetLobbyHistory(cutoff, CancellationToken.None);
        Assert.IsEmpty(submitted);
        winner["result"] = "win";
        lobby["match"]!["match"]!["randomSeed"] = uint.MaxValue;
        lobby["match"]!["match"]!["durationSeconds"] = 841;
        lobby["match"]!["match"]!["lobbyMode"] = "private";
        await crawler.GetLobbyHistory(cutoff, CancellationToken.None);
        var replay = submitted.Single();
        Assert.AreEqual(new ArcadeReplayKey(1, 1782861089, 20641668), new(replay.RegionId, replay.BnetBucketId, replay.BnetRecordId));
        Assert.AreEqual(mode, replay.GameMode);
        Assert.AreEqual("d1d7eb51bae26f818089c13c3fd93db6e6167d617ba20ef56d5a52883ecd0bc3", replay.S2gsHash);
        Assert.AreEqual(872, replay.Duration);
        Assert.AreEqual((long)uint.MaxValue, replay.RandomSeed);
        Assert.AreEqual(841, replay.DurationSeconds);
        Assert.AreEqual(ArcadeLobbyMode.Private, replay.LobbyMode);
        Assert.AreEqual(new DateTime(2026, 12, 7, 16, 46, 9, DateTimeKind.Utc), replay.EndedAt);
        Assert.AreEqual(DateTimeKind.Utc, replay.EndedAt!.Value.Kind);
        Assert.AreEqual(1, replay.WinnerTeam);
        Assert.AreEqual(6, replay.Players.Count);
        var player = replay.Players.Single(p => p.SlotNumber == 3);
        Assert.AreEqual("NotJayAgain", player.Player.Name);
        Assert.AreEqual(new ToonIdDto { Region = 1, Realm = 1, Id = 12818065 }, player.Player.ToonId);
        Assert.AreEqual(1, player.Team);
    }

    [TestMethod]
    public void WeeklyBrawlStandardRemainsExcluded()
    {
        var row = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "sc2arcade-v2-lobby.json")))!;
        row["variant"]!["name"] = "Weekly Brawl";
        var lobby = Lobby.Parse(JsonSerializer.SerializeToElement(row), DateTimeOffset.UtcNow);
        Assert.IsNull(ArcadeReplayConverter.Convert(lobby));
    }

    [TestMethod]
    [DataRow(null, null, false)]
    [DataRow("null", null, false)]
    [DataRow("0", 0L, false)]
    [DataRow("2147483648", 2147483648L, false)]
    [DataRow("4294967295", 4294967295L, false)]
    [DataRow("4294967296", null, true)]
    [DataRow("-1", null, true)]
    [DataRow("0.5", null, true)]
    [DataRow("\"123\"", null, true)]
    [DataRow("{}", null, true)]
    public void OptionalSeedDoesNotInvalidateLobby(string? json, long? expected, bool invalid)
    {
        var row = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "sc2arcade-v2-lobby.json")))!;
        var match = row["match"]!["match"]!;
        if (json != null) match["randomSeed"] = JsonNode.Parse(json);
        List<string> errors = [];
        var lobby = Lobby.Parse(JsonSerializer.SerializeToElement(row), DateTimeOffset.UtcNow, errors.Add);
        var replay = ArcadeReplayConverter.Convert(lobby)!;
        Assert.AreEqual(expected, replay.RandomSeed);
        Assert.AreEqual(invalid, errors.Contains("randomSeed"));
        Assert.IsNull(replay.LobbyMode);
        Assert.IsNull(replay.DurationSeconds);
        match["lobbyMode"] = "unknown";
        match["durationSeconds"] = -1;
        lobby = Lobby.Parse(JsonSerializer.SerializeToElement(row), DateTimeOffset.UtcNow, errors.Add);
        Assert.AreEqual(ArcadeLobbyMode.Unknown, ArcadeReplayConverter.Convert(lobby)!.LobbyMode);
        Assert.IsNull(lobby.DurationSeconds);
        CollectionAssert.Contains(errors, "durationSeconds");
    }

    [TestMethod]
    public void OneBasedTeamTwoWinsAndMismatchedMapIsRejected()
    {
        var row = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "sc2arcade-v2-lobby.json")))!;
        var match = row["match"]!["match"]!;
        foreach (var player in match["players"]!.AsArray())
        {
            int team = player!["team"]!.GetValue<int>() + 1;
            player["team"] = team;
            player["result"] = team == 2 ? "win" : "loss";
        }
        var lobby = Lobby.Parse(JsonSerializer.SerializeToElement(row), DateTimeOffset.UtcNow);
        Assert.AreEqual(2, ArcadeReplayConverter.Convert(lobby)!.WinnerTeam);
        match["map"]!["id"] = 140436;
        Assert.ThrowsExactly<InvalidDataException>(() => Lobby.Parse(JsonSerializer.SerializeToElement(row), DateTimeOffset.UtcNow));
    }

    [TestMethod]
    [DataRow(403)]
    [DataRow(429)]
    [DataRow(500)]
    public async Task HttpFailureStopsAllRegionsWithoutRetry(int status)
    {
        int requests = 0;
        var clock = new Clock();
        var gate = new Sc2ArcadeRequestGate(clock);
        var handler = new Handler(_ => { requests++; return new((HttpStatusCode)status) { Content = new StringContent("denied") }; });
        using var services = Services();
        var crawler = Crawler(services, handler, gate);
        await crawler.GetLobbyHistory(DateTime.UtcNow.AddDays(-5), CancellationToken.None);
        Assert.AreEqual(1, requests);
    }

    [TestMethod]
    public async Task SuccessfulCutoffPageWaitsBeforeEu_RespectsRetryAfter()
    {
        int requests = 0;
        var clock = new Clock();
        var gate = new Sc2ArcadeRequestGate(clock);
        var start = clock.GetUtcNow();
        DateTimeOffset secondAt = default;
        string? secondQuery = null;
        var handler = new Handler(request =>
        {
            requests++;
            if (requests == 2)
            {
                secondAt = clock.GetUtcNow();
                secondQuery = request.RequestUri!.PathAndQuery;
                return new(HttpStatusCode.Forbidden) { Content = new StringContent("denied") };
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"next":"older","items":[{"regionId":1,"map":{"id":208271},"epoch":10,"id":5,"createdAt":"2026-05-01T00:00:00Z","status":"abandoned","match":{"state":"pending"}}]}
                    """)
            };
            response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "29");
            response.Headers.TryAddWithoutValidation("Retry-After", "17");
            return response;
        });
        using var services = Services();
        await Crawler(services, handler, gate).GetLobbyHistory(new DateTime(2026, 6, 1), CancellationToken.None);
        Assert.AreEqual(2, requests);
        Assert.IsTrue(secondAt >= start.AddSeconds(17));
        StringAssert.Contains(secondQuery!, "/api/v2/maps/2/140436/lobbies?state=concluded&order=desc&include=roster,match&limit=50");
    }

    [TestMethod]
    public async Task NormalPagesAreSpacedThreeSecondsAndCursorIsEncoded()
    {
        int requests = 0;
        var clock = new Clock();
        var start = clock.GetUtcNow();
        DateTimeOffset secondAt = default;
        string? secondQuery = null;
        var handler = new Handler(request =>
        {
            if (++requests == 2)
            {
                secondAt = clock.GetUtcNow();
                secondQuery = request.RequestUri!.PathAndQuery;
                return new(HttpStatusCode.Forbidden) { Content = new StringContent("stop") };
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""
                {"next":"a+/=","items":[{"regionId":1,"map":{"id":208271},"epoch":10,"id":5,"createdAt":"2026-10-07T00:00:00Z","status":"started","match":{"state":"pending"}}]}
                """) };
            response.Headers.TryAddWithoutValidation("x-ratelimit-remaining", "29");
            return response;
        });
        using var services = Services();
        await Crawler(services, handler, new(clock)).GetLobbyHistory(new DateTime(2026, 10, 1), CancellationToken.None);
        Assert.AreEqual(2, requests);
        Assert.IsTrue(secondAt >= start.AddSeconds(3));
        StringAssert.Contains(secondQuery!, "after=a%2B%2F%3D");
    }

    private static ServiceProvider Services() => new ServiceCollection().AddSingleton(Mock.Of<IImportService>())
        .AddSingleton(Mock.Of<IRatingService>()).BuildServiceProvider();

    private static CrawlerService Crawler(ServiceProvider services, HttpMessageHandler handler, Sc2ArcadeRequestGate gate)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() =>
            new HttpClient(handler, false) { BaseAddress = new Uri("https://sc2arcade.com/api/v2/") });
        return new CrawlerService(services, factory.Object, NullLogger<CrawlerService>.Instance, gate);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(response(request));
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.Parse("2026-10-07T00:00:00Z");
        public override DateTimeOffset GetUtcNow() => now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            now += dueTime;
            return new Timer(callback, state, 1, Timeout.Infinite);
        }
    }
}
