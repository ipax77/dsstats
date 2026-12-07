using sc2arcade.crawler.V2;
using System.Text.Json;
using sc2arcade.crawler;

namespace sc2arcade.v2test;

public sealed class Fetcher(HttpClient client, Action<string>? log = null,
    Func<DateTimeOffset, CancellationToken, Task>? wait = null)
{
    public async Task<Snapshot> RunAsync(string directory, string deadlineFile, DateTimeOffset start, CancellationToken token)
    {
        Directory.CreateDirectory(Path.Combine(directory, "pages"));
        var snapshot = new Snapshot { StartedAt = start, Cutoff = new DateTimeOffset(start.UtcDateTime.Date, TimeSpan.Zero).AddDays(-5) };
        var lobbies = new Dictionary<string, Lobby>();
        var notBefore = File.Exists(deadlineFile)
            ? JsonSerializer.Deserialize<DateTimeOffset>(File.ReadAllText(deadlineFile), Files.Json) : DateTimeOffset.MinValue;
        Files.Save(Path.Combine(directory, "snapshot.json"), snapshot);
        RegionCoverage? active = null;
        try
        {
            foreach (var region in snapshot.Regions)
            {
                active = region;
                region.StopReason = "Fetching";
                string? cursor = null;
                var cursors = new HashSet<string>(StringComparer.Ordinal);
                DateTimeOffset? previousCreatedAt = null;
                while (true)
                {
                    await (wait ?? WaitUntil)(notBefore, token);
                    string url = $"{snapshot.ApiBase}maps/{region.RegionId}/{region.MapId}/lobbies?state=concluded&order=desc&include=roster,match&limit=50";
                    if (cursor != null) url += "&after=" + Uri.EscapeDataString(cursor);
                    var requestedAt = DateTimeOffset.UtcNow;
                    var path = Path.Combine(directory, "pages", $"{region.RegionId}-{region.Pages + 1:D5}.json");
                    // Persist the attempt and a fallback deadline before network I/O.
                    notBefore = requestedAt.AddMinutes(1);
                    Files.Save(deadlineFile, notBefore);
                    Files.Save(path, new { url, requestedAt, outcome = "Started" });
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(60));
                    using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                    var receivedAt = DateTimeOffset.UtcNow;
                    var headers = Sc2ArcadeRequestPolicy.SelectHeaders(response);
                    notBefore = V2RequestPolicy.GetNotBefore(headers, receivedAt, response.IsSuccessStatusCode);
                    Files.Save(deadlineFile, notBefore);
                    Files.Save(path, new { url, requestedAt, receivedAt, status = (int)response.StatusCode, headers, notBefore, outcome = "Headers" });
                    string body = await response.Content.ReadAsStringAsync(timeout.Token);
                    Files.Save(path, new { url, requestedAt, receivedAt, status = (int)response.StatusCode, headers, notBefore, body, outcome = "Response" });
                    if (!response.IsSuccessStatusCode)
                        throw new HttpRequestException($"HTTP {(int)response.StatusCode}; see {path}");

                    using var doc = JsonDocument.Parse(body);
                    var root = doc.RootElement;
                    var items = root.GetProperty("items");
                    if (items.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Expected items array.");
                    string? next = root.TryGetProperty("next", out var nextElement) ? nextElement.GetString() : null;
                    if (next != null && (string.IsNullOrWhiteSpace(next) || !cursors.Add(next)))
                        throw new InvalidDataException("Empty or repeated pagination cursor.");
                    if (root.TryGetProperty("depthEnd", out var depth) && depth.ValueKind != JsonValueKind.Null) region.DepthEnd = depth.Clone();
                    var page = items.EnumerateArray().Select(row => Lobby.Parse(row, receivedAt)).ToList();
                    foreach (var lobby in page)
                    {
                        if (lobby.RegionId != region.RegionId) throw new InvalidDataException("Unexpected region.");
                        if (previousCreatedAt != null && lobby.CreatedAt > previousCreatedAt)
                            throw new InvalidDataException("Lobby dates are not descending.");
                        previousCreatedAt = lobby.CreatedAt;
                        region.Oldest = region.Oldest == null || lobby.CreatedAt < region.Oldest ? lobby.CreatedAt : region.Oldest;
                        region.Newest = region.Newest == null || lobby.CreatedAt > region.Newest ? lobby.CreatedAt : region.Newest;
                        if (lobby.CreatedAt < snapshot.Cutoff || lobby.CreatedAt > snapshot.StartedAt) continue;
                        if (!lobbies.TryAdd(lobby.Key, lobby)) region.Duplicates++;
                    }
                    region.Pages++;
                    region.Rows += page.Count;
                    log?.Invoke($"Region {region.RegionId}: page {region.Pages}, {region.Rows} rows, oldest {region.Oldest:u}; next request no earlier than {notBefore:u}");
                    if (page.Any(l => l.CreatedAt < snapshot.Cutoff)) region.StopReason = "CutoffReached";
                    else if (next == null) region.StopReason = region.DepthEnd != null ? "DepthLimited" : "HistoryExhaustedBeforeCutoff";
                    else if (page.Count == 0) throw new InvalidDataException("Empty lobby page with a continuation cursor.");
                    if (region.StopReason != "Fetching") break;
                    cursor = next;
                }
            }
            snapshot.Status = "Finished";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OperationCanceledException)
        {
            snapshot.Status = token.IsCancellationRequested ? "Cancelled" : "Failed";
            snapshot.Error = ex.Message;
            if (active != null) active.StopReason = snapshot.Status;
            log?.Invoke($"Stopped all regions: {snapshot.Error}");
        }
        finally
        {
            snapshot.FinishedAt = DateTimeOffset.UtcNow;
            snapshot.Lobbies = lobbies.Values.OrderBy(l => l.RegionId).ThenByDescending(l => l.CreatedAt).ToList();
            Files.Save(Path.Combine(directory, "snapshot.json"), snapshot);
            Reports.WriteSummary(directory, snapshot);
        }
        return snapshot;
    }

    private static async Task WaitUntil(DateTimeOffset deadline, CancellationToken token)
    {
        while (deadline > DateTimeOffset.UtcNow)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining > TimeSpan.FromSeconds(60) ? TimeSpan.FromSeconds(60) : remaining, token);
        }
    }
}
