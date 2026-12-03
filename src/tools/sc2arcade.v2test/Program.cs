using sc2arcade.v2test;

if (args.Length == 0 || args[0] is "help" or "--help")
{
    Console.WriteLine("""
        SC2Arcade v2 local test (no database)
          fetch [--output artifacts/sc2arcade-v2test]
          compare --before <run-directory> --after <run-directory>
          report --run <run-directory>  (regenerate summaries offline)
        Fetch always starts a new moving five-day run and compares with the latest completed run.
        Partial runs are retained, but are not automatically used as comparison baselines.
        """);
    return 0;
}

try
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (int i = 1; i < args.Length; i += 2)
        if (i + 1 >= args.Length || !options.TryAdd(args[i], args[i + 1])) throw new ArgumentException("Expected unique --option value pairs.");
    if (args[0] == "report")
    {
        if (options.Count != 1 || !options.TryGetValue("--run", out var run)) throw new ArgumentException("report requires --run.");
        var saved = Files.Read(run);
        if (saved.Status == "Running") throw new InvalidOperationException("Wait until collection has stopped before regenerating reports.");
        Reports.WriteSummary(run, saved);
        Console.WriteLine($"{saved.Lobbies.Count} lobbies; winning team determined for {saved.Lobbies.Count(l => l.WinningTeam != null)}; full coverage={saved.Complete}.");
        return 0;
    }
    if (args[0] == "compare")
    {
        if (options.Count != 2 || !options.TryGetValue("--before", out var before) || !options.TryGetValue("--after", out var after))
            throw new ArgumentException("compare requires --before and --after run directories.");
        var comparison = Reports.Compare(Files.Read(before), Files.Read(after));
        Reports.WriteComparison(after, comparison);
        return 0;
    }
    if (args[0] != "fetch" || options.Keys.Any(k => k != "--output")) throw new ArgumentException("Unknown command or option.");
    string output = Path.GetFullPath(options.GetValueOrDefault("--output", "artifacts/sc2arcade-v2test"));
    Directory.CreateDirectory(output);
    using var runLock = new FileStream(Path.Combine(output, ".fetch.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    File.WriteAllText(Path.Combine(output, ".gitignore"), "*\n");
    var start = DateTimeOffset.UtcNow;
    string directory = Path.Combine(output, start.ToString("yyyyMMddTHHmmssfffZ") + "-" + Guid.NewGuid().ToString("N")[..8]);
    Snapshot? previous = null;
    foreach (var candidate in Directory.EnumerateDirectories(output).OrderDescending(StringComparer.Ordinal))
    {
        if (!File.Exists(Path.Combine(candidate, "snapshot.json"))) continue;
        var existing = Files.Read(candidate);
        if (existing.Complete && existing.StartedAt < start) { previous = existing; break; }
    }
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
    using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
    using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
    client.DefaultRequestHeaders.Add("Accept", "application/json");
    client.DefaultRequestHeaders.Add("User-Agent", "dsstats-v2test/1.0");
    Console.WriteLine($"Saving run: {directory}");
    var snapshot = await new Fetcher(client, Console.WriteLine).RunAsync(directory, Path.Combine(output, "not-before.json"), start, cancellation.Token);
    Console.WriteLine($"{snapshot.Status}: {snapshot.Lobbies.Count} lobbies; full five-day coverage={snapshot.Complete}; winning team determined={snapshot.Lobbies.Count(l => l.WinningTeam != null)}.");
    foreach (var region in snapshot.Regions) Console.WriteLine($"Region {region.RegionId}: {region.StopReason}, pages={region.Pages}, oldest={region.Oldest:u}");
    if (snapshot.Complete && previous != null) Reports.WriteComparison(directory, Reports.Compare(previous, snapshot));
    else Console.WriteLine(snapshot.Complete ? "Baseline saved. Rerun the same fetch command tomorrow." : "Partial run saved. Inspect summary.json and pages; automatic comparison skipped.");
    return snapshot.Status == "Cancelled" ? 130 : snapshot.Complete ? 0 : 2;
}
catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException or InvalidOperationException)
{
    Console.Error.WriteLine($"Stopped: {ex.Message}");
    return 1;
}
