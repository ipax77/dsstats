using sc2arcade.crawler.V2;
using sc2arcade.crawler;
using System.Net;
using System.Text.Json;
using sc2arcade.v2test;

namespace sc2arcade.v2test.tests;

[TestClass]
public class V2Tests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-03T10:00:00Z");
    private string directory = null!;

    [TestInitialize]
    public void Initialize() => directory = Path.Combine(Path.GetTempPath(), "dsstats-v2-tests-" + Guid.NewGuid().ToString("N"));

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    [TestMethod]
    public async Task FetchPaginatesFiltersWindowAndPreservesCutoffPage()
    {
        int requests = 0;
        var (snapshot, urls) = await Fetch(_ => ++requests switch
        {
            1 => Response(Page([Row(1, 1, Start.AddMinutes(1)), Row(1, 2, Start.AddDays(-1))], "a+/=")),
            2 => Response(Page([Row(1, 3, Start.AddDays(-6))])),
            _ => Response(Page([Row(2, 4, Start.AddDays(-2)), Row(2, 5, Start.AddDays(-6))]))
        });
        Assert.IsTrue(snapshot.Complete);
        Assert.AreEqual(2, snapshot.Lobbies.Count);
        Assert.AreEqual(Start.UtcDateTime.Date.AddDays(-5), snapshot.Cutoff.UtcDateTime);
        StringAssert.Contains(urls[1], "after=a%2B%2F%3D");
        StringAssert.Contains(urls[0], "include=roster,match&limit=50");
        Assert.AreEqual(3, Directory.GetFiles(Path.Combine(directory, "run", "pages")).Length);
        Assert.AreEqual(2, Files.Read(Path.Combine(directory, "run")).Lobbies.Count);
    }

    [TestMethod]
    public async Task CutoffEqualityNeedsNextPageToIncludeAllTies()
    {
        int requests = 0;
        var cutoff = new DateTimeOffset(Start.UtcDateTime.Date, TimeSpan.Zero).AddDays(-5);
        var (snapshot, _) = await Fetch(_ => ++requests switch
        {
            1 => Response(Page([Row(1, 1, cutoff)], "next")),
            2 => Response(Page([Row(1, 2, cutoff), Row(1, 3, cutoff.AddSeconds(-1))])),
            _ => Response(Page([Row(2, 4, cutoff.AddSeconds(-1))]))
        });
        Assert.IsTrue(snapshot.Complete);
        Assert.AreEqual(2, snapshot.Lobbies.Count);
    }

    [TestMethod]
    public async Task DepthLimitIsIncompleteButOtherRegionStillFetched()
    {
        int requests = 0;
        var (snapshot, _) = await Fetch(_ => Response(Page([Row(++requests, requests, Start.AddDays(-1))], depth: "2026-12-02T00:00:00Z")));
        Assert.AreEqual(2, requests);
        Assert.IsFalse(snapshot.Complete);
        Assert.IsTrue(snapshot.Regions.All(r => r.StopReason == "DepthLimited"));
    }

    [TestMethod]
    public async Task ExhaustedHistoryIsNotFullCoverage()
    {
        var (snapshot, _) = await Fetch(_ => Response(Page([])));
        Assert.AreEqual("Finished", snapshot.Status);
        Assert.IsFalse(snapshot.Complete);
        Assert.IsTrue(snapshot.Regions.All(r => r.StopReason == "HistoryExhaustedBeforeCutoff"));
    }

    [TestMethod]
    [DataRow(403)]
    [DataRow(429)]
    [DataRow(500)]
    public async Task HttpFailureStopsBothRegionsAndPreservesBody(int status)
    {
        var (snapshot, urls) = await Fetch(_ => Response("diagnostic failure", status));
        Assert.AreEqual(1, urls.Count);
        Assert.AreEqual("Failed", snapshot.Status);
        Assert.AreEqual("NotStarted", snapshot.Regions[1].StopReason);
        StringAssert.Contains(File.ReadAllText(Path.Combine(directory, "run", "pages", "1-00001.json")), "diagnostic failure");
    }

    [TestMethod]
    [DataRow("<html>challenge</html>")]
    [DataRow("{}")]
    [DataRow("{\"items\":[],\"next\":\"again\"}")]
    public async Task InvalidResponseStopsBothRegions(string body)
    {
        var (snapshot, urls) = await Fetch(_ => Response(body));
        Assert.AreEqual(1, urls.Count);
        Assert.AreEqual("Failed", snapshot.Status);
    }

    [TestMethod]
    public async Task RepeatedCursorStopsAndRetainsPreviouslyParsedLobbies()
    {
        int requests = 0;
        var (snapshot, urls) = await Fetch(_ => Response(Page([Row(1, ++requests, Start.AddDays(-requests))], "same")));
        Assert.AreEqual(2, urls.Count);
        Assert.AreEqual(1, snapshot.Lobbies.Count);
        Assert.AreEqual("Failed", snapshot.Status);
    }

    [TestMethod]
    public async Task V2PolicyUsesThreeSecondsAndHonorsServerDeadline()
    {
        var deadlines = new List<DateTimeOffset>();
        int requests = 0;
        var (snapshot, _) = await Fetch(_ =>
        {
            requests++;
            var response = Response(Page([Row(requests, requests, Start.AddDays(-6))]));
            if (requests == 1) response.Headers.Add("Retry-After", "120");
            return response;
        }, (deadline, _) => { deadlines.Add(deadline); return Task.CompletedTask; });
        Assert.IsTrue(snapshot.Complete);
        Assert.IsTrue(deadlines[1] > DateTimeOffset.UtcNow.AddSeconds(115));
        var saved = JsonSerializer.Deserialize<DateTimeOffset>(File.ReadAllText(Path.Combine(directory, "deadline.json")), Files.Json);
        Assert.IsTrue(saved > DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.IsTrue(saved < DateTimeOffset.UtcNow.AddSeconds(4));
    }

    [TestMethod]
    public void StructuredRateLimitPreservesLongestExhaustedDeadline()
    {
        var headers = new Dictionary<string, string> { ["RateLimit"] = "\"short\";r=0;t=120, \"long\";r=1;t=900" };
        Assert.AreEqual(Start.AddSeconds(900), V2RequestPolicy.GetNotBefore(headers, Start, true));
        headers["Retry-After"] = "1000";
        Assert.AreEqual(Start.AddSeconds(1000), V2RequestPolicy.GetNotBefore(headers, Start, true));
        Assert.AreEqual(Start.AddMinutes(1), V2RequestPolicy.GetNotBefore(new() { ["RateLimit"] = "unknown" }, Start, true));
    }

    [TestMethod]
    public void ProductionFetchCanCompareWithFormerTestInstance()
    {
        var lobby = LobbySample();
        var baseline = Run(Start, lobby);
        baseline.ApiBase = "https://test.sc2arcade.com/api/v2/";
        var production = Run(Start.AddDays(1), lobby);

        Assert.AreEqual("https://sc2arcade.com/api/v2/", production.ApiBase);
        Assert.AreEqual(1, Reports.Compare(baseline, production).Unchanged);
    }

    [TestMethod]
    public void ExistingMatchGainsResultAndKeepsFullPlayerIdentity()
    {
        var a = LobbySample() with { Players = [new("1-S2-1-42", 0, "zerg", null), new("1-S2-2-42", 1, "terran", "win")] };
        var b = a with { Players = [new("1-S2-2-42", 1, "terran", "win"), new("1-S2-1-42", 0, "zerg", "loss")] };
        var report = Reports.Compare(Run(Start, a), Run(Start.AddDays(1), b));
        var change = report.Changes.Single();
        Assert.IsTrue(change.ResultUpdated);
        Assert.AreEqual(1, change.BeforeResults);
        Assert.AreEqual(2, change.AfterResults);
        Assert.AreEqual("match", change.BeforeState);
        Assert.AreEqual("match", change.AfterState);
        Assert.AreEqual("1-2d", change.BaselineAge);
        StringAssert.Contains(change.Details.Single(), "result[1-S2-1-42]");
    }

    [TestMethod]
    public void ReportsCorrectionsRemovalsAndPendingTransitions()
    {
        var a = LobbySample() with { Players = [new("1-S2-1-42", 0, "zerg", "win"), new("1-S2-1-43", 1, "zerg", "loss")] };
        var b = a with { Players = [new("1-S2-1-42", 0, "zerg", "loss"), new("1-S2-1-43", 1, "zerg", null)] };
        var pending = a with { Id = 2, State = "pending", Hash = null, Players = [] };
        var report = Reports.Compare(Run(Start, a, pending), Run(Start.AddDays(1), b, a with { Id = 2 }));
        Assert.AreEqual(2, report.Changes.Count);
        Assert.IsTrue(report.Changes[0].Details.Any(d => d.Contains("win -> loss")));
        Assert.IsTrue(report.Changes[0].Details.Any(d => d.Contains("loss -> (missing)")));
        Assert.IsTrue(report.Changes[1].Details.Any(d => d.Contains("pending -> match")));
    }

    [TestMethod]
    public void MovingWindowsSeparateNewLateObservedAgedOutAndMissing()
    {
        var a = LobbySample();
        var aged = a with { Id = 2, CreatedAt = Start.UtcDateTime.Date.AddDays(-5) };
        var absent = a with { Id = 3 };
        var fresh = a with { Id = 4, CreatedAt = Start.AddHours(1) };
        var late = a with { Id = 5 };
        var report = Reports.Compare(Run(Start, a, aged, absent), Run(Start.AddDays(1), a, fresh, late));
        Assert.AreEqual(1, report.Unchanged);
        CollectionAssert.AreEquivalent(new[] { "OutsideWindow", "MissingInOverlap", "NewLobby", "NewlyObserved" }, report.Changes.Select(c => c.Category).ToArray());
    }

    [TestMethod]
    public void MissingRosterIsPreservedAsUnknownAndCanArriveLater()
    {
        using var doc = JsonDocument.Parse("""
            {"regionId":1,"epoch":123,"id":1,"createdAt":"2026-12-02T10:00:00Z","status":"abandoned","match":{"state":"none","reason":"notStarted"}}
            """);
        var lobby = Lobby.Parse(doc.RootElement, Start);
        Assert.IsFalse(lobby.HasRoster);
        Assert.IsEmpty(lobby.Roster);
        var comparison = Reports.Compare(Run(Start, lobby), Run(Start.AddDays(1), lobby with { HasRoster = true }));
        Assert.AreEqual(1, comparison.Changes.Count);
        Assert.IsFalse(comparison.Changes[0].ResultUpdated);
    }

    [TestMethod]
    public void OneWinnerDeterminesBothTeamsWithoutChangingExplicitResults()
    {
        var lobby = LobbySample() with
        {
            Players = [new("1-S2-1-1", 0, "zerg", "win"), new("1-S2-1-2", 0, "terran", null),
                new("1-S2-1-3", 0, "protoss", null), new("1-S2-1-4", 1, "zerg", null),
                new("1-S2-1-5", 1, "terran", null), new("1-S2-1-6", 1, "protoss", null)]
        };
        Assert.AreEqual(0, lobby.WinningTeam);
        Assert.AreEqual(1, lobby.Results);
        CollectionAssert.AreEqual(new[] { "win", "win", "win", "loss", "loss", "loss" }, lobby.Players.Select(lobby.TeamResult).ToArray());
    }

    [TestMethod]
    public void ConflictingWinnersAreUnresolvedEvenWhenOneTeamHasMoreEvidence()
    {
        var lobby = LobbySample() with { Players = [new("a", 0, null, "win"), new("b", 0, null, "win"), new("c", 1, null, "win")] };
        Assert.AreEqual("ConflictingWinners", lobby.WinnerState);
        Assert.IsNull(lobby.WinningTeam);
        Assert.IsTrue(lobby.Players.All(p => lobby.TeamResult(p) == null));
    }

    [TestMethod]
    public void MissingWinnerTeamAndLossOnlyDoNotInventWinner()
    {
        var unknown = LobbySample() with { Players = [new("a", null, null, "win")] };
        Assert.AreEqual("WinnerTeamMissing", unknown.WinnerState);
        Assert.IsNull(unknown.WinningTeam);
        var lossOnly = unknown with { Players = [new("a", 0, null, "loss")] };
        Assert.AreEqual("NoWinEvidence", lossOnly.WinnerState);
        Assert.IsNull(lossOnly.WinningTeam);
    }

    [TestMethod]
    public void AdditionalTeammateResultDoesNotCountAsNewWinningTeam()
    {
        var a = LobbySample() with { Players = [new("a", 1, null, "win"), new("b", 1, null, null)] };
        var b = a with { Players = [new("a", 1, null, "win"), new("b", 1, null, "win")] };
        var change = Reports.Compare(Run(Start, a), Run(Start.AddDays(1), b)).Changes.Single();
        Assert.IsTrue(change.ResultUpdated);
        Assert.IsFalse(change.WinnerUpdated);
        Assert.AreEqual(1, change.BeforeWinningTeam);
        Assert.AreEqual(1, change.AfterWinningTeam);
    }

    [TestMethod]
    public void NewlyDeterminedAndCorrectedWinnersAreReported()
    {
        var a = LobbySample() with { Players = [new("a", 0, null, null), new("b", 1, null, null)] };
        var b = a with { Players = [new("a", 0, null, "win"), new("b", 1, null, null)] };
        var c = a with { Players = [new("a", 0, null, "loss"), new("b", 1, null, "win")] };
        var added = Reports.Compare(Run(Start, a), Run(Start.AddDays(1), b)).Changes.Single();
        Assert.IsTrue(added.WinnerUpdated);
        Assert.IsNull(added.BeforeWinningTeam);
        Assert.AreEqual(0, added.AfterWinningTeam);
        var corrected = Reports.Compare(Run(Start, b), Run(Start.AddDays(1), c)).Changes.Single();
        Assert.IsTrue(corrected.WinnerUpdated);
        Assert.AreEqual(0, corrected.BeforeWinningTeam);
        Assert.AreEqual(1, corrected.AfterWinningTeam);
    }

    [TestMethod]
    public void CosmeticFieldsAndObservationTimesDoNotCountAsUpdates()
    {
        var raw = Row(1, 1, Start.AddDays(-1));
        using var first = JsonDocument.Parse(raw);
        using var second = JsonDocument.Parse(raw.Replace("DisplayName", "NewName").Replace("portrait-a", "portrait-b"));
        var report = Reports.Compare(Run(Start, Lobby.Parse(first.RootElement, Start)),
            Run(Start.AddDays(1), Lobby.Parse(second.RootElement, Start.AddDays(1))));
        Assert.AreEqual(1, report.Unchanged);
        Assert.AreEqual(0, report.Changes.Count);
    }

    private async Task<(Snapshot, List<string>)> Fetch(Func<HttpRequestMessage, HttpResponseMessage> respond,
        Func<DateTimeOffset, CancellationToken, Task>? wait = null)
    {
        Directory.CreateDirectory(directory);
        var urls = new List<string>();
        using var client = new HttpClient(new Handler(request => { urls.Add(request.RequestUri!.AbsoluteUri); return respond(request); }));
        var runner = new Fetcher(client, wait: wait ?? ((_, _) => Task.CompletedTask));
        return (await runner.RunAsync(Path.Combine(directory, "run"), Path.Combine(directory, "deadline.json"), Start, CancellationToken.None), urls);
    }

    private static Snapshot Run(DateTimeOffset start, params Lobby[] lobbies) => new()
    {
        StartedAt = start, Cutoff = new DateTimeOffset(start.UtcDateTime.Date, TimeSpan.Zero).AddDays(-5),
        Status = "Finished", Lobbies = lobbies.ToList(), Regions = [new(1, 208271) { StopReason = "CutoffReached" }, new(2, 140436) { StopReason = "CutoffReached" }]
    };

    private static Lobby LobbySample() => new(1, 123, 1, Start.AddDays(-1), Start, "started", "3V3", Start.AddDays(-1), "match", null, "hash", Start.AddDays(-1).AddHours(1), [], []);
    private static HttpResponseMessage Response(string body, int status = 200) => new((HttpStatusCode)status) { Content = new StringContent(body) };
    private static string Page(string[] rows, string? next = null, string? depth = null) => JsonSerializer.Serialize(new { items = rows.Select(r => JsonSerializer.Deserialize<JsonElement>(r)), next, depthEnd = depth }, Files.Json);
    private static string Row(int region, int id, DateTimeOffset createdAt) => JsonSerializer.Serialize(new
    {
        regionId = region, epoch = 123, id, createdAt, status = "started", variant = new { name = "3V3" },
        roster = new { slots = new[] { new { slot = 1, team = 1, kind = "human", player = new { handle = "1-S2-1-42", name = "DisplayName", portrait = "portrait-a" } } } },
        match = new { state = "pending" }
    });

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
