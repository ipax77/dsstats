using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace dsstats.ratings;

public partial class RatingService
{
    // Each entry point uses the same exclusions, candidate window and one-to-one selector.
    private readonly SemaphoreSlim _matchingLock = new(1, 1);
    private static readonly TimeSpan ArcadeOffset = TimeSpan.FromHours(12);

    public Task FindSc2ArcadeMatches() => RunMatching(async (db, token) =>
    {
        var first = await db.ArcadeReplays.MinAsync(r => (DateTime?)r.CreatedAt, token);
        if (first == null) return;
        var start = WindowStart(first.Value);
        await MatchAsync(db, db.Replays.Where(r => r.Gametime >= start), token);
    });

    public Task MatchNewDsstatsReplays(DateTime? dsstatsImportedAfter = null) => RunMatching((db, token) =>
    {
        var since = dsstatsImportedAfter ?? DateTime.UtcNow.AddDays(-1);
        return MatchAsync(db, db.Replays.Where(r => r.Imported > since), token);
    });

    public Task MatchWithNewArcadeReplays(DateTime? arcadeImportedAfter = null) => RunMatching(async (db, token) =>
    {
        var since = arcadeImportedAfter ?? DateTime.UtcNow.AddDays(-1);
        var bounds = await db.ArcadeReplays.Where(a => a.Imported > since)
            .GroupBy(a => 1)
            .Select(g => new { Start = g.Min(a => a.CreatedAt), End = g.Max(a => a.CreatedAt) })
            .FirstOrDefaultAsync(token);
        if (bounds == null) return;
        var start = bounds.Start.AddDays(-1);
        var end = bounds.End.AddDays(1);
        await MatchAsync(db, db.Replays.Where(r => r.Gametime >= start && r.Gametime <= end), token);
    });

    public async Task ContinueFindSc2ArcadeMatches(DateTime? lastCheckTime = null)
    {
        lastCheckTime ??= DateTime.UtcNow.AddDays(-1);
        await MatchNewDsstatsReplays(lastCheckTime);
        await MatchWithNewArcadeReplays(lastCheckTime);
    }

    public Task MatchSeedUpdates(IReadOnlyCollection<int> replayIds, IReadOnlyCollection<int> arcadeIds,
        CancellationToken token = default) => RunMatching(async (db, ct) =>
    {
        var affected = db.ReplayArcadeMatches.Where(m =>
            replayIds.Contains(m.ReplayId) || arcadeIds.Contains(m.ArcadeReplayId));
        var conflicts = await (from link in affected
                               join r in db.Replays on link.ReplayId equals r.ReplayId
                               join s in db.ArcadeReplaySummaries on link.ArcadeReplayId equals s.ArcadeReplayId
                               where r.RandomSeed != null && s.RandomSeed != null && r.RandomSeed != s.RandomSeed
                               select link).AsNoTracking().ToListAsync(ct);
        foreach (var link in conflicts)
            logger.LogWarning("Seed mismatch on existing link {ReplayId} to Arcade {ArcadeId}, leaving unchanged",
                link.ReplayId, link.ArcadeReplayId);

        if (!importOptions.Value.UseArcadeSeeds) return;
        if (replayIds.Count > 0)
            await MatchAsync(db, db.Replays.Where(r => replayIds.Contains(r.ReplayId)), ct);
        if (arcadeIds.Count == 0) return;

        // Merge overlapping windows, without rescanning the history between distant updates.
        var times = await db.ArcadeReplays.Where(a => arcadeIds.Contains(a.ArcadeReplayId))
            .OrderBy(a => a.CreatedAt).Select(a => a.CreatedAt).ToListAsync(ct);
        for (int i = 0; i < times.Count; i++)
        {
            var start = WindowStart(times[i]);
            var end = WindowEnd(times[i]);
            while (i + 1 < times.Count && WindowStart(times[i + 1]) <= end)
                end = WindowEnd(times[++i]);
            await MatchAsync(db, db.Replays.Where(r => r.Gametime >= start && r.Gametime <= end), ct, arcadeIds);
        }
    }, token);

    private async Task RunMatching(Func<DsstatsContext, CancellationToken, Task> action, CancellationToken token = default)
    {
        await _matchingLock.WaitAsync(token);
        try
        {
            await using var db = await contextFactory.CreateDbContextAsync(token);
            await action(db, token);
        }
        finally
        {
            _matchingLock.Release();
        }
    }

    private static DateTime WindowStart(DateTime time) =>
        time.Ticks < ArcadeOffset.Ticks ? DateTime.MinValue : time - ArcadeOffset;
    private static DateTime WindowEnd(DateTime time) =>
        time > DateTime.MaxValue - ArcadeOffset ? DateTime.MaxValue : time + ArcadeOffset;

    private async Task MatchAsync(DsstatsContext db, IQueryable<Replay> uploads, CancellationToken token,
        IReadOnlyCollection<int>? updatedArcadeIds = null)
    {
        var unmatched = uploads.AsNoTracking()
            .Where(r => !db.ReplayArcadeMatchExclusions.Any(e => e.ReplayId == r.ReplayId))
            .Where(r => !db.ReplayArcadeMatches.Any(m => m.ReplayId == r.ReplayId));
        var eligible = unmatched;
        var available = db.ArcadeReplays.AsNoTracking()
            .Where(a => !db.ReplayArcadeMatches.Any(m => m.ArcadeReplayId == a.ArcadeReplayId));
        int total = 0, matched = 0, ambiguous = 0;
        var pending = new Dictionary<string, List<Candidates>>();
        var cache = new Dictionary<string, List<ReplayMatchDto>>();
        DateTime cacheEnd = DateTime.MinValue;
        const int pageSize = 5000;
        while (true)
        {
            var page = await ProjectUploads(eligible.OrderBy(r => r.Gametime).ThenBy(r => r.ReplayId)
                .Take(pageSize)).ToListAsync(token);
            total += page.Count;
            foreach (var replay in page)
            {
                if (WindowEnd(replay.Gametime) > cacheEnd)
                {
                    var start = WindowStart(replay.Gametime);
                    cacheEnd = WindowEnd(replay.Gametime);
                    cacheEnd = cacheEnd > DateTime.MaxValue.AddDays(-1) ? DateTime.MaxValue : cacheEnd.AddDays(1);
                    var rows = await ProjectArcade(available.Where(a => a.CreatedAt >= start && a.CreatedAt <= cacheEnd))
                        .ToListAsync(token);
                    cache = rows.GroupBy(GetOrderedToonKey).ToDictionary(g => g.Key, g => g.ToList());
                }
                var key = GetOrderedToonKey(replay);
                var choices = GetCandidates(cache, key, replay.Gametime).ToList();
                if (choices.Count == 0 || (updatedArcadeIds != null && !choices.Any(a => updatedArcadeIds.Contains(a.ReplayId))))
                    continue;
                if (!pending.TryGetValue(key, out var group)) pending.Add(key, group = []);
                group.Add(new(replay, choices));
            }

            // Two upload windows can overlap across page boundaries. Finish a roster
            // only once later uploads cannot possibly share one of its candidates.
            bool last = page.Count < pageSize;
            List<ReplayArcadeMatch> links = [];
            foreach (var (key, group) in pending.ToArray())
            {
                if (!last && page[^1].Gametime - group[^1].Upload.Gametime <= ArcadeOffset * 2) continue;
                pending.Remove(key);
                var selection = SelectMatches(group, importOptions.Value.UseArcadeSeeds);
                ambiguous += selection.Ambiguous.Count;
                if (selection.Ambiguous.Count > 0)
                    logger.LogWarning("Unresolved Arcade seed collisions for replay IDs {ReplayIds}",
                        string.Join(",", selection.Ambiguous));
                foreach (var (id, arcade) in selection.Matches)
                    links.Add(new() { ReplayId = id, ArcadeReplayId = arcade.ReplayId, MatchTime = DateTime.UtcNow });
            }
            foreach (var batch in links.Chunk(100))
            {
                db.ReplayArcadeMatches.AddRange(batch);
                await db.SaveChangesAsync(token);
                db.ChangeTracker.Clear();
            }
            matched += links.Count;
            if (last) break;
            var cursor = page[^1];
            eligible = unmatched
                .Where(r => r.Gametime > cursor.Gametime || (r.Gametime == cursor.Gametime && r.ReplayId > cursor.ReplayId));
        }
        logger.LogInformation("Arcade matching: {Matched}/{Total} linked, {Ambiguous} ambiguous seed matches",
            matched, total, ambiguous);
    }

    private static IEnumerable<ReplayMatchDto> GetCandidates(
        Dictionary<string, List<ReplayMatchDto>> cache, string roster, DateTime gametime)
    {
        // A cache is a prefetch range, not a game's candidate window. Never link
        // repeated rosters days apart just because they share a cached chunk.
        if (roster.Length == 0 || !cache.TryGetValue(roster, out var replays))
            return [];
        return replays.Where(r => (r.Gametime - gametime).Duration() <= ArcadeOffset);
    }

    public static double GetMatchScore(ReplayMatchDto a, ReplayMatchDto b)
    {
        double score = 0;
        double maxScore = 0;

        // 2. Gametime (tolerance window)
        maxScore += 20;
        var diff = (a.Gametime - b.Gametime).Duration();
        if (diff < TimeSpan.FromMinutes(5))
            score += 20;
        else if (diff < TimeSpan.FromMinutes(10))
            score += 15;
        else if (diff < TimeSpan.FromMinutes(15))
            score += 10;
        else if (diff < TimeSpan.FromMinutes(30))
            score += 5;

        // 4. Player roster overlap
        maxScore += 60;
        var aPlayers = a.Players.Select(p => (p.ToonId.Region, p.ToonId.Realm, p.ToonId.Id)).ToHashSet();
        var bPlayers = b.Players.Select(p => (p.ToonId.Region, p.ToonId.Realm, p.ToonId.Id)).ToHashSet();

        int common = aPlayers.Intersect(bPlayers).Count();
        int total = Math.Max(aPlayers.Count, bPlayers.Count);
        if (total > 0)
        {
            double ratio = (double)common / total;
            score += ratio * 60;
        }

        // 5. GameMode
        maxScore += 10;
        if (a.GameMode == b.GameMode)
            score += 10;

        return score / maxScore; // normalized between 0 and 1
    }

    private static IQueryable<ReplayMatchDto> ProjectUploads(IQueryable<Replay> query) =>
        query
            .Select(s => new ReplayMatchDto()
            {
                ReplayId = s.ReplayId,
                RandomSeed = s.RandomSeed,
                RegionId = s.RegionId,
                TE = s.TE,
                Gametime = s.Gametime,
                Duration = s.Duration,
                GameMode = s.GameMode,
                PlayerCount = s.PlayerCount,
                WinnerTeam = s.WinnerTeam,
                Players = s.Players.Select(x => new PlayerMatchDto()
                {
                    ReplayPlayerId = x.ReplayPlayerId,
                    Team = x.TeamId,
                    ToonId = new()
                    {
                        Region = x.Player!.ToonId.Region,
                        Realm = x.Player.ToonId.Realm,
                        Id = x.Player.ToonId.Id,
                    }
                }).ToList(),
            });

    private static IQueryable<ReplayMatchDto> ProjectArcade(IQueryable<ArcadeReplay> query) =>
        query.OrderBy(a => a.CreatedAt).ThenBy(a => a.ArcadeReplayId)
            .Select(s => new ReplayMatchDto()
            {
                ReplayId = s.ArcadeReplayId,
                RegionId = s.RegionId,
                RandomSeed = s.Summary == null ? null : s.Summary.RandomSeed,
                DurationSeconds = s.Summary == null ? null : s.Summary.DurationSeconds,
                EndedAt = s.Summary == null ? null : s.Summary.EndedAt,
                Gametime = s.CreatedAt,
                Duration = s.Duration,
                GameMode = s.GameMode,
                PlayerCount = s.PlayerCount,
                WinnerTeam = s.WinnerTeam,
                Players = s.Players.Select(x => new PlayerMatchDto()
                {
                    ReplayPlayerId = x.ArcadeReplayPlayerId,
                    Team = x.Team,
                    ToonId = new()
                    {
                        Region = x.Player!.ToonId.Region,
                        Realm = x.Player.ToonId.Realm,
                        Id = x.Player.ToonId.Id,
                    }
                }).ToList()
            });

    public static string GetOrderedToonKey(ReplayMatchDto replay)
    {
        return string.Join(",", replay.Players
            .OrderBy(p => p.ToonId.Region).ThenBy(p => p.ToonId.Realm).ThenBy(p => p.ToonId.Id)
            .Select(p => $"{p.ToonId.Region}:{p.ToonId.Realm}:{p.ToonId.Id}"));
    }
}

