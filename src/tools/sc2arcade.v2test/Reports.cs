using sc2arcade.crawler.V2;
using System.Globalization;
using System.Text.Json;

namespace sc2arcade.v2test;

public sealed record Change(string Key, int RegionId, string Category, DateTimeOffset CreatedAt,
    string? BeforeState, string? AfterState, int BeforeResults, int AfterResults,
    bool ResultUpdated, string? BaselineAge, List<string> Details,
    string? BeforeWinnerState, string? AfterWinnerState, int? BeforeWinningTeam, int? AfterWinningTeam, bool WinnerUpdated);

public sealed record Comparison(DateTimeOffset Before, DateTimeOffset After, bool FullCoverage,
    int Shared, int Unchanged, List<Change> Changes);

public static class Reports
{
    // The original v2 test instance became production. Keep the recorded URL in each snapshot.
    private static string ComparisonApiBase(Snapshot snapshot) =>
        snapshot.ApiBase == "https://test.sc2arcade.com/api/v2/" ? Snapshot.ProductionApiBase : snapshot.ApiBase;

    public static Comparison Compare(Snapshot before, Snapshot after)
    {
        if (before.FormatVersion != 1 || after.FormatVersion != 1 || ComparisonApiBase(before) != ComparisonApiBase(after)
            || !before.Regions.Select(r => (r.RegionId, r.MapId)).SequenceEqual(after.Regions.Select(r => (r.RegionId, r.MapId))))
            throw new InvalidDataException("Snapshots have incompatible formats or scopes.");
        if (after.StartedAt <= before.StartedAt) throw new ArgumentException("The second snapshot must be newer.");
        var old = before.Lobbies.ToDictionary(l => l.Key);
        var current = after.Lobbies.ToDictionary(l => l.Key);
        var changes = new List<Change>();
        int shared = 0, unchanged = 0;
        foreach (var key in old.Keys.Union(current.Keys).Order(StringComparer.Ordinal))
        {
            old.TryGetValue(key, out var a);
            current.TryGetValue(key, out var b);
            string category;
            bool resultUpdated = false;
            List<string> details = [];
            string? age = a == null ? null : AgeBucket(a.ObservedAt - a.CreatedAt);
            if (a == null) category = b!.CreatedAt > before.StartedAt ? "NewLobby" : "NewlyObserved";
            else if (b == null) category = a.CreatedAt < after.Cutoff || a.CreatedAt > after.StartedAt ? "OutsideWindow" : "MissingInOverlap";
            else
            {
                shared++;
                Add("state", a.State, b.State);
                Add("reason", a.Reason, b.Reason);
                Add("hash", a.Hash, b.Hash);
                Add("endedAt", a.EndedAt, b.EndedAt);
                var previousPlayers = a.Players.ToDictionary(p => p.Handle);
                var nextPlayers = b.Players.ToDictionary(p => p.Handle);
                foreach (var handle in previousPlayers.Keys.Union(nextPlayers.Keys).Order(StringComparer.Ordinal))
                {
                    previousPlayers.TryGetValue(handle, out var p);
                    nextPlayers.TryGetValue(handle, out var q);
                    if (p == null) details.Add($"player added: {handle}");
                    else if (q == null) details.Add($"player removed: {handle}");
                    Add($"result[{handle}]", p?.Result, q?.Result);
                    Add($"team[{handle}]", p?.Team, q?.Team);
                    Add($"race[{handle}]", p?.Race, q?.Race);
                }
                resultUpdated = details.Count > 0;
                Add("status", a.Status, b.Status);
                Add("variant", a.Variant, b.Variant);
                Add("closedAt", a.ClosedAt, b.ClosedAt);
                Add("hasRoster", a.HasRoster, b.HasRoster);
                if (!RosterIdentity(a).SequenceEqual(RosterIdentity(b))) details.Add("roster changed (slots, handles, kinds or teams)");
                if (details.Count == 0) { unchanged++; continue; }
                category = "Updated";
            }
            var lobby = b ?? a!;
            changes.Add(new(key, lobby.RegionId, category, lobby.CreatedAt, a?.State, b?.State,
                a?.Results ?? 0, b?.Results ?? 0, resultUpdated, age, details,
                a?.WinnerState, b?.WinnerState, a?.WinningTeam, b?.WinningTeam,
                a != null && b != null && (a.WinnerState != b.WinnerState || a.WinningTeam != b.WinningTeam)));

            void Add<T>(string field, T previous, T next)
            {
                if (!EqualityComparer<T>.Default.Equals(previous, next))
                    details.Add($"{field}: {previous?.ToString() ?? "(missing)"} -> {next?.ToString() ?? "(missing)"}");
            }
        }
        return new(before.StartedAt, after.StartedAt, before.Complete && after.Complete, shared, unchanged, changes);
    }

    public static string AgeBucket(TimeSpan age) => age.TotalDays < 1 ? "<1d" : $"{(int)age.TotalDays}-{(int)age.TotalDays + 1}d";

    private static IEnumerable<RosterSlot> RosterIdentity(Lobby lobby) =>
        lobby.Roster.OrderBy(s => s.Slot).Select(s => s with { Name = null });

    public static void WriteSummary(string directory, Snapshot snapshot)
    {
        var counts = snapshot.Lobbies.GroupBy(l => new { l.RegionId, Day = l.CreatedAt.UtcDateTime.ToString("yyyy-MM-dd"), l.Variant, l.State })
            .Select(g => new
            {
                g.Key.RegionId, g.Key.Day, g.Key.Variant, g.Key.State,
                Lobbies = g.Count(), WithDeterminedWinner = g.Count(l => l.WinningTeam != null),
                WithConflictingWinners = g.Count(l => l.WinnerState == "ConflictingWinners"),
                WithExplicitWin = g.Count(l => l.HasWinner),
                PlayerResults = g.Sum(l => l.Results), Players = g.Sum(l => l.Players.Count),
                WithIncompletePlayerResults = g.Count(l => l.State == "match" && l.Results < l.Players.Count)
            }).OrderBy(g => g.RegionId).ThenBy(g => g.Day).ThenBy(g => g.Variant).ThenBy(g => g.State).ToList();
        Files.Save(Path.Combine(directory, "summary.json"), new
        {
            snapshot.StartedAt, snapshot.Cutoff, snapshot.FinishedAt, snapshot.Status, snapshot.Complete, snapshot.Error,
            snapshot.Regions, Total = snapshot.Lobbies.Count,
            WithDeterminedWinner = snapshot.Lobbies.Count(l => l.WinningTeam != null),
            WithConflictingWinners = snapshot.Lobbies.Count(l => l.WinnerState == "ConflictingWinners"), Counts = counts
        });
        Csv(Path.Combine(directory, "summary.csv"), ["region", "date", "variant", "state", "lobbies", "determinedWinner", "conflictingWinners", "explicitWin", "playerResults", "players", "incompleteExplicitResults"],
            counts.Select(g => new object?[] { g.RegionId, g.Day, g.Variant, g.State, g.Lobbies, g.WithDeterminedWinner, g.WithConflictingWinners, g.WithExplicitWin, g.PlayerResults, g.Players, g.WithIncompletePlayerResults }));
        Csv(Path.Combine(directory, "lobbies.csv"), ["key", "createdAt", "observedAt", "variant", "status", "state", "reason", "hash", "players", "explicitResults", "winnerState", "winningTeam"],
            snapshot.Lobbies.Select(l => new object?[] { l.Key, l.CreatedAt, l.ObservedAt, l.Variant, l.Status, l.State, l.Reason, l.Hash, l.Players.Count, l.Results, l.WinnerState, l.WinningTeam }));
        Csv(Path.Combine(directory, "players.csv"), ["lobby", "handle", "team", "explicitResult", "teamResult"],
            snapshot.Lobbies.SelectMany(l => l.Players.Select(p => new object?[] { l.Key, p.Handle, p.Team, p.Result, l.TeamResult(p) })));
    }

    public static void WriteComparison(string directory, Comparison comparison)
    {
        Files.Save(Path.Combine(directory, "comparison.json"), comparison);
        var categories = comparison.Changes.GroupBy(c => c.Category).ToDictionary(g => g.Key, g => g.Count());
        var ages = comparison.Changes.Where(c => c.ResultUpdated).GroupBy(c => new { c.RegionId, c.BaselineAge })
            .Select(g => new { g.Key.RegionId, g.Key.BaselineAge, UpdatedLobbies = g.Count(), WinnerUpdates = g.Count(c => c.WinnerUpdated), NewlyDeterminedWinners = g.Count(c => c.BeforeWinningTeam == null && c.AfterWinningTeam != null) }).ToList();
        Files.Save(Path.Combine(directory, "comparison-summary.json"), new { comparison.Before, comparison.After, comparison.FullCoverage, comparison.Shared, comparison.Unchanged, Categories = categories, ResultUpdatesByBaselineAge = ages });
        Csv(Path.Combine(directory, "comparison.csv"), ["key", "region", "category", "createdAt", "beforeState", "afterState", "beforeResults", "afterResults", "resultUpdated", "baselineAge", "details", "beforeWinnerState", "afterWinnerState", "beforeWinningTeam", "afterWinningTeam", "winnerUpdated"],
            comparison.Changes.Select(c => new object?[] { c.Key, c.RegionId, c.Category, c.CreatedAt, c.BeforeState, c.AfterState, c.BeforeResults, c.AfterResults, c.ResultUpdated, c.BaselineAge, string.Join("; ", c.Details), c.BeforeWinnerState, c.AfterWinnerState, c.BeforeWinningTeam, c.AfterWinningTeam, c.WinnerUpdated }));
        Console.WriteLine($"Comparison: {comparison.Shared} shared, {comparison.Unchanged} unchanged, {comparison.Changes.Count(c => c.WinnerUpdated)} winner updates, {comparison.Changes.Count(c => c.ResultUpdated)} match/result updates; full coverage={comparison.FullCoverage}.");
        foreach (var (category, count) in categories) Console.WriteLine($"  {category}: {count}");
    }

    private static void Csv(string path, string[] headers, IEnumerable<object?[]> rows)
    {
        using var writer = new StreamWriter(path, append: false, new System.Text.UTF8Encoding(true));
        writer.WriteLine(string.Join(',', headers));
        foreach (var row in rows) writer.WriteLine(string.Join(',', row.Select(v =>
        {
            string text = v is DateTimeOffset time ? time.ToString("O") : Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        })));
    }
}
