using sc2arcade.crawler.V2;
using dsstats.shared.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace sc2arcade.crawler;

public partial class CrawlerService : ICrawlerService
{
    private readonly IServiceProvider serviceProvider;
    private readonly IHttpClientFactory httpClientFactory;
    private readonly ILogger<CrawlerService> logger;
    private readonly Sc2ArcadeRequestGate gate;

    public CrawlerService(IServiceProvider serviceProvider, IHttpClientFactory httpClientFactory,
        ILogger<CrawlerService> logger, Sc2ArcadeRequestGate? requestGate = null)
    {
        this.serviceProvider = serviceProvider;
        this.httpClientFactory = httpClientFactory;
        this.logger = logger;
        gate = requestGate ?? new();
    }

    /// <summary>Crawl the UTC five-day window, stopping all regions on the first failure.</summary>
    public async Task GetLobbyHistory(DateTime tillTime, CancellationToken token)
    {
        await gate.RunLock.WaitAsync(token);
        var startTime = DateTime.UtcNow.AddSeconds(-1);
        List<CrawlInfo> regions = [new(1, 208271), new(2, 140436)];
        bool failed = false;
        try
        {
            using var client = httpClientFactory.CreateClient("sc2arcardeClient");
            foreach (var region in regions)
            {
                if (failed) { region.StopReason = "SkippedAfterFailure"; continue; }
                var seen = new HashSet<string>();
                DateTimeOffset? previousCreatedAt = null;
                while (!region.Done)
                {
                    token.ThrowIfCancellationRequested();
                    await gate.WaitAsync(token);
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(60));
                        using var response = await client.GetAsync(BuildRequestUri(region), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                        gate.Observe(response);
                        if (!response.IsSuccessStatusCode)
                        {
                            region.StopReason = "HttpError";
                            logger.LogWarning("SC2Arcade HTTP {Status}: region={Region}, map={Map}, next={Next}; stopping ALL regions without retry; notBefore={NotBefore}, headers={Headers}",
                                (int)response.StatusCode, region.RegionId, region.MapId, region.Next, gate.NotBefore,
                                JsonSerializer.Serialize(Sc2ArcadeRequestPolicy.SelectHeaders(response)));
                            failed = true;
                        }
                        else
                        {
                            string body = await response.Content.ReadAsStringAsync(timeout.Token);
                            if (body.TrimStart().StartsWith('<')) throw new InvalidDataException("HTML challenge response.");
                            using var doc = JsonDocument.Parse(body);
                            var root = doc.RootElement;
                            var rows = root.GetProperty("items");
                            string? next = root.TryGetProperty("next", out var cursor) ? cursor.GetString() : null;
                            if (next != null && (string.IsNullOrWhiteSpace(next) || !seen.Add(next)))
                                throw new InvalidDataException("Empty or repeated pagination cursor.");
                            if (next != null && rows.GetArrayLength() == 0)
                                throw new InvalidDataException("Empty page with a continuation cursor.");

                            var lobbies = new List<Lobby>();
                            foreach (var row in rows.EnumerateArray())
                            {
                                var lobby = Lobby.Parse(row, gate.Clock.GetUtcNow(), field =>
                                    logger.LogWarning("Invalid SC2Arcade {Field} in lobby {Region}/{Epoch}/{Id}",
                                        field, region.RegionId, row.GetProperty("epoch"), row.GetProperty("id")));
                                if (lobby.RegionId != region.RegionId || row.GetProperty("map").GetProperty("id").GetInt32() != region.MapId)
                                    throw new InvalidDataException("Unexpected lobby region or map.");
                                if (lobby.CreatedAt > previousCreatedAt)
                                    throw new InvalidDataException("Lobby dates are not descending.");
                                previousCreatedAt = lobby.CreatedAt;
                                if (lobby.CreatedAt.UtcDateTime >= tillTime) lobbies.Add(lobby);
                            }
                            await ImportArcadeReplays(region, lobbies, token);
                            region.Next = next;
                            region.Pages++;
                            region.Lobbies += rows.GetArrayLength();
                            if (previousCreatedAt?.UtcDateTime < tillTime) region.StopReason = "DateCutoffReached";
                            else if (next == null) region.StopReason = root.TryGetProperty("depthEnd", out var depth)
                                && depth.ValueKind != JsonValueKind.Null ? "DepthLimited" : "EndOfHistory";
                            region.Done = region.StopReason != null;
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        region.StopReason = ex is JsonException or InvalidDataException ? "InvalidResponse" : "RequestOrImportError";
                        logger.LogError(ex, "SC2Arcade stopped ALL regions: region={Region}, map={Map}, next={Next}", region.RegionId, region.MapId, region.Next);
                        failed = true;
                    }
                    if (failed) { region.RequestFailures++; region.Done = true; }
                }
            }
            using var scope = serviceProvider.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IRatingService>().MatchWithNewArcadeReplays(startTime);
        }
        finally
        {
            foreach (var region in regions)
                logger.LogWarning("SC2Arcade crawl finished: region={Region}, map={Map}, stopReason={Reason}, pages={Pages}, lobbies={Lobbies}, submittedForImport={Imports}, seeded={Seeded}, winnerTeamErrors={Errors}, requestFailures={Failures}, next={Next}",
                    region.RegionId, region.MapId, region.StopReason ?? "Cancelled", region.Pages, region.Lobbies, region.Imports, region.Seeded, region.Errors, region.RequestFailures, region.Next);
            gate.RunLock.Release();
        }
    }

    private static string BuildRequestUri(CrawlInfo region)
    {
        string uri = $"maps/{region.RegionId}/{region.MapId}/lobbies?state=concluded&order=desc&include=roster,match&limit=50";
        return region.Next is null ? uri : uri + "&after=" + Uri.EscapeDataString(region.Next);
    }
}
internal record CrawlInfo(int RegionId, int MapId)
{
    public int Imports { get; set; }
    public int Seeded { get; set; }
    public int Errors { get; set; }
    public string? Next { get; set; }
    public bool Done { get; set; }
    public string? StopReason { get; set; }
    public int Pages { get; set; }
    public int Lobbies { get; set; }
    public int RequestFailures { get; set; }
}

public record PlayerSuccess
{
    public string Name { get; set; } = string.Empty;
    public int Games { get; set; }
    public int Wins { get; set; }
    public double Winrate => Games == 0 ? 0 : Math.Round(Wins * 100.0 / (double)Games, 2);
}

public record LobbyHistoryResponse
{
    public ResponsePage Page { get; set; } = new();
    public List<LobbyResult> Results { get; set; } = new();
}

public record ResponsePage
{
    public string? Prev { get; set; }
    public string? Next { get; set; }
}

public record LobbyResult
{
    public int Id { get; set; }

    public int RegionId { get; set; }

    public long BnetBucketId { get; set; }

    public long BnetRecordId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? ClosedAt { get; set; }

    public string Status { get; set; } = string.Empty;

    public int MapBnetId { get; set; }

    public int? ExtModBnetId { get; set; }

    public int? MultiModBnetId { get; set; }

    public int? MapVariantIndex { get; set; }

    public string MapVariantMode { get; set; } = string.Empty;

    public string LobbyTitle { get; set; } = string.Empty;

    public string HostName { get; set; } = string.Empty;

    public int? SlotsHumansTotal { get; set; }

    public int? SlotsHumansTaken { get; set; }

    public Match? Match { get; set; }

    // public Map? Map { get; set; } = new();

    public object? ExtMod { get; set; }

    public object? MultiMod { get; set; }

    public List<Slot> Slots { get; set; } = new();
}

public record Slot
{
    public int? SlotNumber { get; set; }

    public int? Team { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
    public PlayerProfile? Profile { get; set; }
}

public record Match
{
    public int Result { get; set; }
    public DateTime? CompletedAt { get; set; }
    public List<ArcadePlayerResult> ProfileMatches { get; set; } = new();
}

public record ArcadePlayerResult
{
    public string Decision { get; set; } = string.Empty;
    public PlayerProfile Profile { get; set; } = new();
}

public record PlayerProfile
{
    public int RegionId { get; set; }
    public int RealmId { get; set; }
    public int ProfileId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Discriminator { get; set; }
    public string? Avatar { get; set; }
}
