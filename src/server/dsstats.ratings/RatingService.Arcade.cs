using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace dsstats.ratings;

public partial class RatingService
{
    // All matching entry points share the cache and must observe preceding writes.
    // Unique DB indexes additionally protect against other processes/instances.
    private readonly SemaphoreSlim _matchingLock = new(1, 1);
    private Dictionary<string, List<ReplayMatchDto>> _arcadeCache = [];
    private DateTime _arcadeCacheStart = DateTime.MinValue;
    private DateTime _arcadeCacheEnd = DateTime.MinValue;


    private const int take = 5000;
    private static readonly TimeSpan ArcadeOffset = TimeSpan.FromHours(12);


    public Task FindSc2ArcadeMatches() => RunMatching(FindSc2ArcadeMatchesCore);

    public Task MatchNewDsstatsReplays(DateTime? dsstatsImportedAfter = null) =>
        RunMatching(() => MatchNewDsstatsReplaysCore(dsstatsImportedAfter));

    public Task MatchWithNewArcadeReplays(DateTime? arcadeImportedAfter = null) =>
        RunMatching(() => MatchWithNewArcadeReplaysCore(arcadeImportedAfter));

    private async Task RunMatching(Func<Task> action)
    {
        await _matchingLock.WaitAsync();
        try
        {
            await action();
        }
        finally
        {
            _arcadeCache.Clear();
            _arcadeCacheStart = DateTime.MinValue;
            _arcadeCacheEnd = DateTime.MinValue;
            _matchingLock.Release();
        }
    }

    private async Task FindSc2ArcadeMatchesCore()
    {

        await using var context = await contextFactory.CreateDbContextAsync();

        var firstArcadeTime = await context.ArcadeReplays
            .MinAsync(r => (DateTime?)r.CreatedAt);
        if (firstArcadeTime is null)
            return;
        DateTime startDate = firstArcadeTime.Value.Ticks < ArcadeOffset.Ticks
            ? DateTime.MinValue : firstArcadeTime.Value - ArcadeOffset;
        int lastReplayId = 0;
        Dictionary<int, int> matchesDict = [];

        int totalDsstatsReplays = 0;
        int totalMatched = 0;

        var existingMatches = await context.ReplayArcadeMatches
            .ToDictionaryAsync(k => k.ReplayId, v => v.ArcadeReplayId);
        HashSet<int> savedArcadeReplays = new(existingMatches.Values);
        HashSet<int> matches = new(savedArcadeReplays);

        while (true)
        {
            var dsstatsReplays = await GetDsstatsChunk(startDate, lastReplayId, take, context);
            if (dsstatsReplays.Count == 0)
            {
                break;
            }
            else
            {
                logger.LogInformation("dsstats chunk: {count}, {date}", dsstatsReplays.Count, startDate.ToShortDateString());
            }
            totalDsstatsReplays += dsstatsReplays.Count;

            var dsKeys = dsstatsReplays.ToDictionary(r => r, r => GetOrderedToonKey(r));

            foreach (var dsstatsReplay in dsstatsReplays)
            {
                // Preserve both sides of existing links, including when a full
                // backfill is rerun after importing additional replays.
                if (existingMatches.ContainsKey(dsstatsReplay.ReplayId))
                    continue;
                var dsKey = dsKeys[dsstatsReplay];
                var arcadeReplays = await GetArcadeChunkCached(dsstatsReplay.Gametime, context);
                if (arcadeReplays.Count == 0)
                {
                    continue;
                }
                var reasonableReplays = GetCandidates(arcadeReplays, dsKey, dsstatsReplay.Gametime)
                    .Where(r => !matches.Contains(r.ReplayId));
                if (!reasonableReplays.Any())
                {
                    continue;
                }
                var match = reasonableReplays.MaxBy(o => GetMatchScore(dsstatsReplay, o));
                if (match != null)
                {
                    matches.Add(match.ReplayId);
                    matchesDict[dsstatsReplay.ReplayId] = match.ReplayId;
                }
            }
            var lastReplay = dsstatsReplays.Last();
            startDate = lastReplay.Gametime;
            lastReplayId = lastReplay.ReplayId;
            await SaveMatches(matchesDict, existingMatches, savedArcadeReplays, context);
            totalMatched += matchesDict.Count;
            logger.LogInformation("Arcade matches found {matches}/{total}", totalMatched, totalDsstatsReplays);
            matchesDict.Clear();
        }

        _arcadeCache.Clear();
        _arcadeCacheStart = DateTime.MinValue;
        _arcadeCacheEnd = DateTime.MinValue;

        logger.LogWarning("Arcade matches found {matches}/{total} {per}",
            totalMatched, totalDsstatsReplays, (totalDsstatsReplays == 0) ? "0.00%" : ((double)totalMatched / totalDsstatsReplays).ToString("P2"));
    }

    private async Task MatchNewDsstatsReplaysCore(DateTime? dsstatsImportedAfter)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        // Default to last check time or last 24 hours
        dsstatsImportedAfter ??= DateTime.UtcNow.AddHours(-24);

        logger.LogInformation("Matching DsstatsReplays imported after {date}", dsstatsImportedAfter);

        // Get unmatched dsstats replays imported recently
        var newDsstatsReplays = await context.Replays
            .Where(r => r.Imported > dsstatsImportedAfter)
            .Where(r => !context.ReplayArcadeMatchExclusions.Any(e => e.ReplayId == r.ReplayId))
            .Where(r => !context.ReplayArcadeMatches.Any(m => m.ReplayId == r.ReplayId))
            .OrderBy(r => r.Gametime)
            .Select(s => new ReplayMatchDto()
            {
                ReplayId = s.ReplayId,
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
            })
            .ToListAsync();

        if (newDsstatsReplays.Count == 0)
        {
            logger.LogInformation("No new unmatched DsstatsReplays found");
            return;
        }

        logger.LogInformation("Found {count} new DsstatsReplays to match", newDsstatsReplays.Count);

        await ProcessReplaysForMatching(newDsstatsReplays, context, "new DsstatsReplays");
    }

    private async Task MatchWithNewArcadeReplaysCore(DateTime? arcadeImportedAfter)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        // Default to last check time or last 24 hours
        arcadeImportedAfter ??= DateTime.UtcNow.AddHours(-24);

        logger.LogInformation("Re-matching using ArcadeReplays imported after {date}", arcadeImportedAfter);

        // Find the time range of newly imported arcade replays
        var newArcadeReplayTimeRange = await context.ArcadeReplays
            .Where(ar => ar.Imported > arcadeImportedAfter)
            .GroupBy(ar => 1)
            .Select(g => new
            {
                MinGametime = g.Min(ar => ar.CreatedAt),
                MaxGametime = g.Max(ar => ar.CreatedAt),
                Count = g.Count()
            })
            .FirstOrDefaultAsync();

        if (newArcadeReplayTimeRange == null || newArcadeReplayTimeRange.Count == 0)
        {
            logger.LogInformation("No new ArcadeReplays found");
            return;
        }

        logger.LogInformation("Found {count} new ArcadeReplays in time range {start} to {end}",
            newArcadeReplayTimeRange.Count,
            newArcadeReplayTimeRange.MinGametime.ToShortDateString(),
            newArcadeReplayTimeRange.MaxGametime.ToShortDateString());

        // Get unmatched dsstats replays in the same time range (with buffer)
        var bufferDays = 1; // ArcadeReplays can appear +/- a day from actual game time
        var startDate = newArcadeReplayTimeRange.MinGametime.AddDays(-bufferDays);
        var endDate = newArcadeReplayTimeRange.MaxGametime.AddDays(bufferDays);

        var unmatchedDsstatsInRange = await context.Replays
            .Where(r => r.Gametime >= startDate && r.Gametime <= endDate)
            .Where(r => !context.ReplayArcadeMatchExclusions.Any(e => e.ReplayId == r.ReplayId))
            .Where(r => !context.ReplayArcadeMatches.Any(m => m.ReplayId == r.ReplayId))
            .OrderBy(r => r.Gametime)
            .Select(s => new ReplayMatchDto()
            {
                ReplayId = s.ReplayId,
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
            }).ToListAsync();

        if (unmatchedDsstatsInRange.Count == 0)
        {
            logger.LogInformation("No unmatched DsstatsReplays in the time range of new ArcadeReplays");
            return;
        }

        logger.LogInformation("Re-checking {count} unmatched DsstatsReplays in range",
            unmatchedDsstatsInRange.Count);

        await ProcessReplaysForMatching(unmatchedDsstatsInRange, context, "DsstatsReplays with new ArcadeReplays");
    }

    public async Task ContinueFindSc2ArcadeMatches(DateTime? lastCheckTime = null)
    {
        lastCheckTime ??= DateTime.UtcNow.AddHours(-24);

        logger.LogInformation("Starting incremental arcade match finding since {date}", lastCheckTime);

        // First, match any newly imported DsstatsReplays
        await MatchNewDsstatsReplays(lastCheckTime);

        // Then, re-check old unmatched replays against newly imported ArcadeReplays
        await MatchWithNewArcadeReplays(lastCheckTime);

        logger.LogInformation("Incremental arcade match finding complete");
    }

    private async Task ProcessReplaysForMatching(
        List<ReplayMatchDto> dsstatsReplays,
        DsstatsContext context,
        string operationDescription)
    {
        var existingMatches = await context.ReplayArcadeMatches
            .ToDictionaryAsync(k => k.ReplayId, v => v.ArcadeReplayId);

        Dictionary<int, int> matchesDict = [];
        HashSet<int> savedArcadeReplays = new(existingMatches.Values);
        HashSet<int> usedArcadeReplays = new(savedArcadeReplays);
        int matched = 0;

        try
        {
            foreach (var dsstatsReplay in dsstatsReplays)
            {
                var dsKey = GetOrderedToonKey(dsstatsReplay);
                var arcadeReplays = await GetArcadeChunkCached(dsstatsReplay.Gametime, context);

                if (arcadeReplays.Count == 0)
                {
                    continue;
                }

                var reasonableReplays = GetCandidates(arcadeReplays, dsKey, dsstatsReplay.Gametime)
                    .Where(r => !usedArcadeReplays.Contains(r.ReplayId));

                if (!reasonableReplays.Any())
                {
                    continue;
                }

                var match = reasonableReplays.MaxBy(o => GetMatchScore(dsstatsReplay, o));
                if (match != null)
                {
                    usedArcadeReplays.Add(match.ReplayId);
                    matchesDict[dsstatsReplay.ReplayId] = match.ReplayId;
                    matched++;

                    // Save in batches of 100
                    if (matchesDict.Count >= 100)
                    {
                        await SaveMatches(matchesDict, existingMatches, savedArcadeReplays, context);
                        logger.LogInformation("Saved batch: {matched} matches so far for {desc}",
                            matched, operationDescription);

                        matchesDict.Clear();
                    }
                }
            }
        }
        finally
        {
            _arcadeCache.Clear();
            _arcadeCacheStart = DateTime.MinValue;
            _arcadeCacheEnd = DateTime.MinValue;
        }

        // Final save
        if (matchesDict.Count > 0)
        {
            await SaveMatches(matchesDict, existingMatches, savedArcadeReplays, context);
        }

        logger.LogWarning("Matched {matched}/{total} {desc} ({per})",
            matched,
            dsstatsReplays.Count,
            operationDescription,
            dsstatsReplays.Count == 0 ? "0.00%" : ((double)matched / dsstatsReplays.Count).ToString("P2"));
    }

    private async Task SaveMatches(Dictionary<int, int> matchesDict, Dictionary<int, int> existingMatches,
        HashSet<int> savedArcadeReplays, DsstatsContext context)
    {
        // Keep this set across batches; rebuilding it for every 100 matches
        // would repeatedly scan the entire historical link population.
        List<ReplayArcadeMatch> matches = [];
        foreach (var kvp in matchesDict)
        {
            if (existingMatches.TryGetValue(kvp.Key, out var match))
            {
                if (match != kvp.Value)
                {
                    logger.LogWarning("New match for {id}: old: {oldId} : new: {newId}",
                        kvp.Key, match, kvp.Value);
                }
                continue;
            }
            if (!savedArcadeReplays.Add(kvp.Value))
            {
                logger.LogWarning("Skipping match for {id}: Arcade replay {arcadeId} is already linked",
                    kvp.Key, kvp.Value);
                continue;
            }
            matches.Add(new ReplayArcadeMatch()
            {
                ReplayId = kvp.Key,
                ArcadeReplayId = kvp.Value,
                MatchTime = DateTime.UtcNow,
            });
            existingMatches.Add(kvp.Key, kvp.Value);
        }
        await context.AddRangeAsync(matches);
        await context.SaveChangesAsync();
        foreach (var match in matches)
            context.Entry(match).State = EntityState.Detached;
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

    private async Task<Dictionary<string, List<ReplayMatchDto>>> GetArcadeChunkCached(
        DateTime gametime, DsstatsContext context)
    {
        var windowStart = gametime.Ticks < ArcadeOffset.Ticks
            ? DateTime.MinValue : gametime - ArcadeOffset;
        var windowEnd = gametime > DateTime.MaxValue - ArcadeOffset
            ? DateTime.MaxValue : gametime + ArcadeOffset;
        if (windowStart >= _arcadeCacheStart && windowEnd <= _arcadeCacheEnd)
            return _arcadeCache;

        // Load a complete time range, including the look-behind on every refresh.
        // A fixed row limit could truncate a busy period, and refreshing from
        // gametime skipped earlier lobbies after a gap in the upload history.
        _arcadeCacheStart = windowStart;
        _arcadeCacheEnd = windowEnd > DateTime.MaxValue.AddDays(-1) ? DateTime.MaxValue : windowEnd.AddDays(1);
        var replays = await GetArcadeChunk(_arcadeCacheStart, _arcadeCacheEnd, context);
        _arcadeCache = replays.GroupBy(GetOrderedToonKey)
            .ToDictionary(g => g.Key, g => g.ToList());
        logger.LogInformation("arcade cache: {start} - {end}", _arcadeCacheStart, _arcadeCacheEnd);
        return _arcadeCache;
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

    private async Task<List<ReplayMatchDto>> GetDsstatsChunk(DateTime fromDate, int lastReplayId, int take, DsstatsContext context)
    {
        return await context.Replays
            .AsNoTracking()
            .OrderBy(o => o.Gametime).ThenBy(o => o.ReplayId)
            .Where(r => !context.ReplayArcadeMatchExclusions.Any(e => e.ReplayId == r.ReplayId))
            .Where(r => !context.ReplayArcadeMatches.Any(m => m.ReplayId == r.ReplayId))
            // Matching is independent of rating eligibility. Short recordings and
            // unknown outcomes can still identify a game already present in Arcade.
            .Where(r => r.Gametime > fromDate || (r.Gametime == fromDate && r.ReplayId > lastReplayId))
            .Take(take)
            .Select(s => new ReplayMatchDto()
            {
                ReplayId = s.ReplayId,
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
            }).ToListAsync();
    }

    private static async Task<List<ReplayMatchDto>> GetArcadeChunk(DateTime fromDate, DateTime toDate, DsstatsContext context)
    {
        return await context.ArcadeReplays
            .AsNoTracking()
            .OrderBy(o => o.CreatedAt).ThenBy(o => o.ArcadeReplayId)
            .Where(x => x.CreatedAt >= fromDate && x.CreatedAt <= toDate)
            .Select(s => new ReplayMatchDto()
            {
                ReplayId = s.ArcadeReplayId,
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
            })
            .ToListAsync();
    }

    public static string GetOrderedToonKey(ReplayMatchDto replay)
    {
        return string.Join(",", replay.Players
            .OrderBy(p => p.ToonId.Region).ThenBy(p => p.ToonId.Realm).ThenBy(p => p.ToonId.Id)
            .Select(p => $"{p.ToonId.Region}:{p.ToonId.Realm}:{p.ToonId.Id}"));
    }
}

