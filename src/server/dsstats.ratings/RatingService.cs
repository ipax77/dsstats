
using dsstats.db;
using dsstats.db.Extensions;
using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Diagnostics;

namespace dsstats.ratings;

public partial class RatingService(
    IDbContextFactory<DsstatsContext> contextFactory,
    IDbContextFactory<StagingDsstatsContext> stagingContextFactory,
    IOptions<ImportOptions> importOptions,
    ILogger<RatingService> logger) : IRatingService
{
    private readonly SemaphoreSlim ratingLock = new(1, 1);
    private static readonly DateTime RatingStart = new(2021, 2, 1);
    public async Task CreateRatings()
    {
        await ratingLock.WaitAsync();
        Stopwatch sw = Stopwatch.StartNew();
        try
        {
            await ClearRatings();
            await BatchImportCombinedReplays();

            var ratedByUpload = await GetArcadeMatches();
            await StagePlayerReplayCounts();
            int processed = 0;

            DateTime fromTime = RatingStart;
            int take = 50_000;

            var playerRatingsStore = new PlayerRatingsStore();
            List<ReplayRating> replayRatingsToInsert = [];
            List<ReplayRating> arcadeReplayRatingsToInsert = [];
            HashSet<int> skipDsstatsReplayIds = [];
            HashSet<int> skipArcadeReplayIds = [];
            TimeSpan elapsed = TimeSpan.Zero;
            int replayRatingId = 0;
            int replayPlayerRatingId = 0;
            int arcadeReplayRatingId = 0;

            while (true)
            {
                var replays = await GetCombinedReplayCalcDtos(fromTime, skipDsstatsReplayIds, skipArcadeReplayIds, take);
                if (replays.Count == 0)
                {
                    break;
                }
                processed += replays.Count;
                foreach (var replay in replays)
                {
                    bool applyChanges = !(replay.IsArcade && ratedByUpload.Contains(replay.ReplayId));

                    var ratingTypes = GetRatingTypes(replay);
                    foreach (var ratingType in ratingTypes)
                    {
                        if (!applyChanges && ratingType != RatingType.All)
                        {
                            continue;
                        }
                        ReplayRating? replayRating = ProcessReplay(replay, ratingType, playerRatingsStore, applyChanges);
                        if (replayRating != null)
                        {
                            if (replay.IsArcade && ratingType == RatingType.All)
                            {
                                arcadeReplayRatingsToInsert.Add(replayRating);
                            }
                            else if (!replay.IsArcade)
                            {
                                replayRatingsToInsert.Add(replayRating);
                            }
                        }
                    }


                    fromTime = replay.Gametime;
                }
                (replayRatingId, replayPlayerRatingId) =
                    await SaveCsvStepResult(replayRatingsToInsert, replayRatingId, replayPlayerRatingId);
                arcadeReplayRatingId = await SaveCsvArcadeReplayRatings(arcadeReplayRatingsToInsert, arcadeReplayRatingId);

                var skipReplays = replays
                    .Where(x => x.Gametime == fromTime)
                    .Select(s => new { s.ReplayId, s.IsArcade })
                    .ToList();
                skipArcadeReplayIds = skipReplays.Where(x => x.IsArcade).Select(s => s.ReplayId).ToHashSet();
                skipDsstatsReplayIds = skipReplays.Where(x => !x.IsArcade).Select(s => s.ReplayId).ToHashSet();

                replayRatingsToInsert.Clear();
                arcadeReplayRatingsToInsert.Clear();
                logger.LogInformation("{date} - {count}, {time}sec", fromTime.ToShortDateString(),
                    processed, elapsed == TimeSpan.Zero ? Math.Round(sw.Elapsed.TotalSeconds, 2)
                    : Math.Round(sw.Elapsed.TotalSeconds - elapsed.TotalSeconds, 2));
                elapsed = sw.Elapsed;
            }

            var connectionString = importOptions.Value.ConnectionString;
            await SaveCsvPlayerRatings(playerRatingsStore.GetAll(), connectionString);
            await Csv2MySQL(Path.Combine(csvDir, "replayRatings.csv"), "ReplayRatings_tmp", connectionString);
            await Csv2MySQL(Path.Combine(csvDir, "replayPlayerRatings.csv"), "ReplayPlayerRatings_tmp", connectionString);
            await Csv2MySQL(Path.Combine(csvDir, "arcadeReplayRatings.csv"), "ArcadeReplayRatings_tmp", connectionString);

            await SwapStagingTables();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed creating ratings.");
            throw;
        }
        finally
        {
            ratingLock.Release();
        }
        sw.Stop();
        logger.LogWarning("Ratings produced in {time} min", Math.Round(sw.Elapsed.TotalMinutes, 2));
    }

    internal async Task ClearRatings()
    {
        await using var context = await stagingContextFactory.CreateDbContextAsync();


        await context.Database.ExecuteSqlRawAsync(@"
            DROP TABLE IF EXISTS PlayerRatings_tmp;
            CREATE TABLE PlayerRatings_tmp LIKE PlayerRatings;

            DROP TABLE IF EXISTS ReplayRatings_tmp;
            CREATE TABLE ReplayRatings_tmp LIKE ReplayRatings;

            DROP TABLE IF EXISTS ReplayPlayerRatings_tmp;
            CREATE TABLE ReplayPlayerRatings_tmp LIKE ReplayPlayerRatings;

            DROP TABLE IF EXISTS ArcadeReplayRatings_tmp;
            CREATE TABLE ArcadeReplayRatings_tmp LIKE ArcadeReplayRatings;

            DROP TABLE IF EXISTS PlayerReplayCounts_tmp;
            CREATE TABLE PlayerReplayCounts_tmp LIKE PlayerReplayCounts;
        ");
    }

    internal async Task SwapStagingTables()
    {
        await using var context = await stagingContextFactory.CreateDbContextAsync();
        // Retrying cleanup is safe; a previous successful publication may have left
        // old tables behind. Live tables are never dropped here.
        await DropOldRatingTables(context);
        await context.PlayerReplayCounts.ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.PublishedAtUtc, DateTime.UtcNow));
        var sql = @"
            RENAME TABLE 
                ReplayPlayerRatings TO ReplayPlayerRatings_old,
                ReplayRatings TO ReplayRatings_old,
                PlayerRatings TO PlayerRatings_old,
                ArcadeReplayRatings TO ArcadeReplayRatings_old,
                PlayerReplayCounts TO PlayerReplayCounts_old,
                ReplayPlayerRatings_tmp TO ReplayPlayerRatings,
                ReplayRatings_tmp TO ReplayRatings,
                PlayerRatings_tmp TO PlayerRatings,
                ArcadeReplayRatings_tmp TO ArcadeReplayRatings,
                PlayerReplayCounts_tmp TO PlayerReplayCounts;
        ";
        await context.Database.ExecuteSqlRawAsync(sql);
        try
        {
            await DropOldRatingTables(context);
        }
        catch (Exception ex)
        {
            // The atomic rename already succeeded. Cleanup failure must not report
            // the published ratings/counts as failed or cause the swap to be repeated.
            logger.LogWarning(ex, "Ratings and player counts were published, but old table cleanup failed.");
        }
    }

    private static Task<int> DropOldRatingTables(DsstatsContext context) =>
        context.Database.ExecuteSqlRawAsync("""
            DROP TABLE IF EXISTS ReplayPlayerRatings_old;
            DROP TABLE IF EXISTS ReplayRatings_old;
            DROP TABLE IF EXISTS PlayerRatings_old;
            DROP TABLE IF EXISTS ArcadeReplayRatings_old;
            DROP TABLE IF EXISTS PlayerReplayCounts_old;
            """);

    private async Task SavePlayerRatings(Dictionary<int, Dictionary<RatingType, PlayerRatingCalcDto>> playerRatingsDict)
    {
        await using var context = await stagingContextFactory.CreateDbContextAsync();
        List<PlayerRating> playerRatings = [];
        foreach (var kvp in playerRatingsDict)
        {
            int playerId = kvp.Key;
            foreach (var ent in kvp.Value)
            {
                var ratingType = ent.Key;
                playerRatings.Add(new()
                {
                    PlayerId = playerId,
                    RatingType = ratingType,
                    Games = ent.Value.Games,
                    Wins = ent.Value.Wins,
                    Mvps = ent.Value.Mvps,
                    Rating = ent.Value.Rating,
                    Confidence = ent.Value.Confidence,
                    Consistency = ent.Value.Consistency,
                });
            }
        }
        var groups = playerRatings.GroupBy(g => g.RatingType);
        foreach (var group in groups)
        {
            int pos = 1;
            foreach (var rating in group.OrderByDescending(o => o.Rating))
            {
                rating.Position = pos++;
            }
        }

        await context.AddRangeAsync(playerRatings);
        await context.SaveChangesAsync();
    }

    private async Task SaveStepResult(List<ReplayRating> replayRatings)
    {
        if (replayRatings.Count == 0)
        {
            return;
        }
        await using var context = await stagingContextFactory.CreateDbContextAsync();

        var connectionOpened = false;
        var uniqueChecksDisabled = false;

        try
        {
            await context.Database.OpenConnectionAsync();
            connectionOpened = true;
            await context.Database.ExecuteSqlRawAsync("SET unique_checks=0;");
            uniqueChecksDisabled = true;

            await context.AddRangeAsync(replayRatings);
            await context.SaveChangesAsync();
        }
        finally
        {
            try
            {
                if (uniqueChecksDisabled)
                {
                    await context.Database.ExecuteSqlRawAsync("SET unique_checks=1;");
                }
            }
            finally
            {
                if (connectionOpened)
                {
                    await context.Database.CloseConnectionAsync();
                }
            }
        }
    }

    public static HashSet<RatingType> GetRatingTypes(ReplayCalcDto replay)
    {
        return [RatingType.All, ReplayRules.GetDefaultRatingType(replay.GameMode, replay.PlayerCount, replay.TE)];
    }

    private async Task<List<ReplayCalcDto>> GetContinueReplayCalcDtos(DateTime fromTime, int take)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        bool noFromTime = fromTime == DateTime.MinValue;

        return await context.Replays
            .Include(i => i.Players)
            .Include(i => i.Ratings)
            .Where(x => noFromTime || (x.Gametime >= fromTime))
            .Where(x => x.Ratings.Count == 0)
            .ToReplayCalcDtos()
            .Take(take)
            .ToListAsync();
    }

    private async Task<List<ReplayCalcDto>> GetCombinedReplayCalcDtos(DateTime fromTime, HashSet<int> skipDsstatsReplayIds, HashSet<int> skipArcadeReplayIds, int take)
    {
        await using var context = await contextFactory.CreateDbContextAsync();

        var query = from r in context.CombinedReplays
                    where r.Gametime >= fromTime
                    orderby r.Gametime
                    select new
                    {
                        Replay = r,
                        ReplayPlayers = context.ReplayPlayers
                            .Where(p => p.ReplayId == r.ReplayId)
                            .Select(p => new PlayerCalcDto
                            {
                                ReplayPlayerId = p.ReplayPlayerId,
                                IsLeaver = p.Duration < r.Duration - ReplayRules.LeaverGracePeriodSeconds,
                                IsMvp = p.IsMvp,
                                Team = p.TeamId,
                                Race = p.Race,
                                PlayerId = p.PlayerId
                            }).ToList(),
                        ArcadePlayers = context.ArcadeReplayPlayers
                            .Where(p => p.ArcadeReplayId == r.ArcadeReplayId)
                            .OrderBy(p => p.SlotNumber)
                            .Select(p => new PlayerCalcDto
                            {
                                ReplayPlayerId = p.ArcadeReplayPlayerId,
                                IsLeaver = false,
                                IsMvp = false,
                                Team = p.Team,
                                Race = Commander.None,
                                PlayerId = p.PlayerId
                            }).ToList()
                    };

        var raw = await query.Take(take).ToListAsync();

        raw = raw.Where(x => (x.Replay.ReplayId != null && !skipDsstatsReplayIds.Contains(x.Replay.ReplayId.Value))
            || (x.Replay.ArcadeReplayId != null && !skipArcadeReplayIds.Contains(x.Replay.ArcadeReplayId.Value)))
            .ToList();

        // merge players into ReplayCalcDto
        var result = raw.Select(x => new ReplayCalcDto
        {
            ReplayId = x.Replay.ReplayId ?? x.Replay.ArcadeReplayId!.Value,
            Gametime = x.Replay.Gametime,
            GameMode = x.Replay.GameMode,
            PlayerCount = x.Replay.PlayerCount,
            WinnerTeam = x.Replay.WinnerTeam,
            TE = x.Replay.TE,
            IsArcade = x.Replay.ReplayId == null,
            Players = (x.Replay.ReplayId != null ? x.ReplayPlayers : x.ArcadePlayers).ToList()
        }).ToList();

        return result;
    }

    private static async Task<List<ReplayCalcDto>> GetReplayCalcDtos(List<int> replayIds, DsstatsContext context)
    {
        return await context.Replays
            .Include(i => i.Players)
            .Where(x => replayIds.Contains(x.ReplayId))
            .ToReplayCalcDtos()
            .ToListAsync();
    }

    internal async Task<HashSet<int>> GetArcadeMatches()
    {
        // Daily work follows import time, including newly uploaded historical
        // games. Full historical matching remains an explicit recovery operation.
        await MatchNewDsstatsReplays();

        // Keep every identity link for coverage. Suppress the Arcade result only when
        // this rebuild includes the upload and GetCalcData can form both teams.
        await using var context = await contextFactory.CreateDbContextAsync();
        context.Database.SetCommandTimeout(TimeSpan.FromMinutes(20));
        var ratedByUpload = from link in context.ReplayArcadeMatches
                            join upload in context.CombinedReplays on link.ReplayId equals upload.ReplayId
                            where upload.Gametime >= RatingStart
                               && context.ReplayPlayers.Any(p => p.ReplayId == link.ReplayId && p.TeamId == upload.WinnerTeam)
                               && context.ReplayPlayers.Any(p => p.ReplayId == link.ReplayId && p.TeamId != upload.WinnerTeam)
                            select link.ArcadeReplayId;
        return await ratedByUpload.ToHashSetAsync();
    }

    private async Task BatchImportCombinedReplays()
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        await context.Database.ExecuteWithCommandTimeoutAsync(TimeSpan.FromMinutes(20), async () =>
        {
            await context.Database.ExecuteSqlRawAsync("CALL BatchImportCombinedReplays();");
        });
    }
}



