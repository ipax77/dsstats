
using dsstats.db;
using dsstats.shared;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;

namespace dsstats.ratings;

public partial class RatingService
{
    public async Task ProcessPendingRatings(int[]? replayIds, CancellationToken token)
    {
        await ratingLock.WaitAsync(token);
        try
        {
            await using var db = await contextFactory.CreateDbContextAsync(token);
            var query = db.ReplayRatingQueue.AsNoTracking();
            if (replayIds != null) query = query.Where(w => replayIds.Contains(w.ReplayId));
            var jobs = await query.OrderBy(w => w.QueuedAt).Take(100).ToListAsync(token);
            if (jobs.Count == 0) return;

            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await ReplayIdentityLock.AcquireAsync(db, token);
            var ids = jobs.Select(w => w.ReplayId).ToArray();
            var current = await db.ReplayRatingQueue.Where(w => ids.Contains(w.ReplayId)).ToListAsync(token);
            var revisions = jobs.ToDictionary(w => w.ReplayId, w => w.Revision);
            var claimed = current.Where(w => revisions[w.ReplayId] == w.Revision).ToList();
            var eligible = claimed.Select(w => w.ReplayId).ToList();
            var rated = await db.ReplayRatings.Where(r => eligible.Contains(r.ReplayId))
                .Select(r => r.ReplayId).Distinct().ToListAsync(token);
            var replays = await GetReplayCalcDtos(eligible.Except(rated).ToList(), db);
            var store = await PlayerRatingsStore.LoadFromDatabaseAsync(replays, db);
            foreach (var replay in replays)
                foreach (var type in GetRatingTypes(replay))
                    if (ProcessReplay(replay, type, store) is { } rating)
                    {
                        rating.IsPreRating = true;
                        db.ReplayRatings.Add(rating);
                    }
            db.ReplayRatingQueue.RemoveRange(claimed);
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            logger.LogInformation("Preliminary ratings completed at {Utc} for {Ids}", DateTime.UtcNow, string.Join(",", eligible));
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            logger.LogError(ex, "Preliminary ratings remain queued for retry");
        }
        finally { ratingLock.Release(); }
    }

    public async Task PreRatings(List<int> replayIds)
    {
        await ratingLock.WaitAsync();
        try
        {
            await using var context = await contextFactory.CreateDbContextAsync();

            var replays = await GetReplayCalcDtos(replayIds, context);
            var playerRatingsStore = await PlayerRatingsStore.LoadFromDatabaseAsync(replays, context);
            List<ReplayRating> replayRatingsToInsert = [];

            foreach (var replay in replays)
            {
                var ratingTypes = GetRatingTypes(replay);
                foreach (var ratingType in ratingTypes)
                {
                    var replayRating = ProcessReplay(replay, ratingType, playerRatingsStore);
                    if (replayRating != null)
                    {
                        replayRating.IsPreRating = true;
                        replayRatingsToInsert.Add(replayRating);
                    }
                }
            }
            await context.AddRangeAsync(replayRatingsToInsert);
            await context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            logger.LogError("failed creating pre ratings: {error}", ex.Message);
        }
        finally
        {
            ratingLock.Release();
        }
    }

    public async Task PreRatings(List<ReplayCalcDto> replays)
    {
        await ratingLock.WaitAsync();
        try
        {
            await using var context = await contextFactory.CreateDbContextAsync();

            var playerRatingsStore = await PlayerRatingsStore.LoadFromDatabaseAsync(replays, context);
            List<ReplayRating> replayRatingsToInsert = [];

            foreach (var replay in replays)
            {
                var ratingTypes = GetRatingTypes(replay);
                foreach (var ratingType in ratingTypes)
                {
                    var replayRating = ProcessReplay(replay, ratingType, playerRatingsStore);
                    if (replayRating != null)
                    {
                        replayRating.IsPreRating = true;
                        replayRatingsToInsert.Add(replayRating);
                    }
                }
            }
            await context.AddRangeAsync(replayRatingsToInsert);
            await context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            logger.LogError("failed creating pre ratings: {error}", ex.Message);
        }
        finally
        {
            ratingLock.Release();
        }
    }
}
