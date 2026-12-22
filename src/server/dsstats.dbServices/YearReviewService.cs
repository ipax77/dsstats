using dsstats.db;
using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Text.Json;

namespace dsstats.dbServices;

public sealed class YearReviewOptions
{
    public string Directory { get; set; } = string.Empty;
    public bool Weekly { get; set; }
}

public interface IYearReviewRefresh
{
    Task RefreshAsync(DateTime utcNow, CancellationToken token);
}

public sealed class YearReviewService(
    IDbContextFactory<DsstatsContext> factory,
    IOptions<YearReviewOptions> options,
    ILogger<YearReviewService> logger) : IYearReviewService, IYearReviewRefresh
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime End = Start.AddYears(1);
    private static readonly DateTime Freeze = End.AddMonths(1);
    private readonly string snapshotPath = Path.Combine(options.Value.Directory, "2026.json");

    public async Task<YearReview?> GetGlobalAsync(RatingType type, CancellationToken token = default)
    {
        var review = (await ReadSnapshotAsync(token))?.FirstOrDefault(r => r.RatingType == type);
        // Previously published snapshots can still contain the loss streak.
        review?.Highlights.Remove(YearHighlight.LongestLossStreak);
        // Older snapshots may lack teams or the identifiers needed for player links.
        if (review is not null && review.Highlights.Values.Any(NeedsTeams))
        {
            await using var db = await factory.CreateDbContextAsync(token);
            await LoadTeamsAsync(db, [review.Highlights], null, token);
        }
        return review;
    }

    public async Task<YearReview?> GetPlayerAsync(ToonIdDto player, RatingType type, CancellationToken token = default)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var profile = await db.Players
            .Where(p => p.ToonId.Id == player.Id && p.ToonId.Region == player.Region && p.ToonId.Realm == player.Realm)
            .Select(p => new { p.PlayerId, p.Name }).FirstOrDefaultAsync(token);
        if (profile is null)
            return null;

        var result = (await CalculateAsync(db, profile.PlayerId, type, token))[type];
        var connections = await LoadConnectionsAsync(db, result, token);
        return new(type, result.Highlights, profile.Name, Statistics: result.Statistics, Connections: connections);
    }

    private static async Task<YearReviewConnections?> LoadConnectionsAsync(
        DsstatsContext db, YearReviewCalculator result, CancellationToken token)
    {
        var partner = result.Partner;
        var nemesis = result.Nemesis;
        var victim = result.FavoriteVictim;
        var ids = new[] { partner, nemesis, victim }.OfType<ReviewRelationship>()
            .Select(p => p.PlayerId).Distinct().ToArray();
        if (ids.Length == 0)
            return null;

        // Resolve current names and profile links only for the selected players.
        var profiles = await db.Players.Where(p => ids.Contains(p.PlayerId))
            .Select(p => new
            {
                p.PlayerId, p.Name,
                ToonId = new ToonIdDto { Region = p.ToonId.Region, Realm = p.ToonId.Realm, Id = p.ToonId.Id }
            }).ToDictionaryAsync(p => p.PlayerId, token);

        YearReviewContact? Contact(ReviewRelationship? stats) =>
            stats is not null && profiles.TryGetValue(stats.PlayerId, out var profile)
                ? new(profile.Name, profile.ToonId, stats.MostPlayed, stats.Wins, stats.Losses)
                : null;

        return new(Contact(partner), Contact(nemesis), Contact(victim));
    }

    public async Task RefreshAsync(DateTime utcNow, CancellationToken token)
    {
        var previous = (await ReadSnapshotAsync(token))?.FirstOrDefault();
        bool final = utcNow >= Freeze;
        if (previous?.IsFinal == true || (!final && options.Value.Weekly &&
            previous?.RefreshedUtc?.Date.AddDays(7) > utcNow.Date))
            return;

        var timer = Stopwatch.StartNew();
        await using var db = await factory.CreateDbContextAsync(token);
        var results = await CalculateAsync(db, null, null, token);
        var snapshot = results.Select(pair => new YearReview(pair.Key, pair.Value.Highlights,
            RefreshedUtc: utcNow, IsFinal: final, Statistics: pair.Value.Statistics)).ToArray();

        // Publish all tabs together. A failed or cancelled write leaves the old snapshot intact.
        Directory.CreateDirectory(options.Value.Directory);
        string temporary = $"{snapshotPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = File.Create(temporary))
                await JsonSerializer.SerializeAsync(stream, snapshot, cancellationToken: token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, snapshotPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        logger.LogInformation("Published 2026 replay highlights in {ElapsedMs} ms. Final: {Final}",
            timer.ElapsedMilliseconds, final);
    }

    private async Task<YearReview[]?> ReadSnapshotAsync(CancellationToken token)
    {
        try
        {
            await using var stream = new FileStream(snapshotPath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete);
            return await JsonSerializer.DeserializeAsync<YearReview[]>(stream, cancellationToken: token);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static async Task<Dictionary<RatingType, YearReviewCalculator>> CalculateAsync(
        DsstatsContext db, int? playerId, RatingType? type, CancellationToken token)
    {
        const int batchSize = 1000;
        var results = Enum.GetValues<RatingType>().ToDictionary(t => t, _ => new YearReviewCalculator(playerId));
        // Replays contains submitted games. Arcade-only results live in separate tables.
        var games = db.Replays.Where(r => r.Gametime >= Start && r.Gametime < End &&
            r.PlayerCount == 6 && (r.WinnerTeam == 1 || r.WinnerTeam == 2));
        if (playerId.HasValue)
            games = games.Where(r => r.Players.Any(p => p.PlayerId == playerId.Value));
        else
            games = games.Where(r => r.Imported < Freeze);

        var ratings = db.ReplayRatings.Where(r => !r.IsPreRating && r.LeaverType == LeaverType.None);
        if (type.HasValue)
            ratings = ratings.Where(r => r.RatingType == type.Value);

        DateTime time = Start;
        int lastId = 0;
        while (true)
        {
            // Page on the (Gametime, ReplayId) index and fetch each timeline just once.
            var matches = await games.Where(r => r.Gametime > time || r.Gametime == time && r.ReplayId > lastId)
                .OrderBy(r => r.Gametime).ThenBy(r => r.ReplayId).Take(batchSize)
                .Select(r => new ReviewMatch(r.ReplayId, r.ReplayHash, r.Gametime, r.Duration,
                    r.WinnerTeam, r.MiddleChanges)).ToListAsync(token);
            if (matches.Count == 0)
                break;

            var ids = matches.Select(m => m.ReplayId).ToArray();
            // The left join preserves the roster when individual ratings are incomplete.
            var players = await (
                from rr in ratings
                where ids.Contains(rr.ReplayId)
                join p in db.ReplayPlayers on rr.ReplayId equals p.ReplayId
                join pr in db.ReplayPlayerRatings
                    on new { rr.ReplayRatingId, p.ReplayPlayerId, rr.RatingType }
                    equals new { pr.ReplayRatingId, pr.ReplayPlayerId, pr.RatingType } into individual
                from pr in individual.DefaultIfEmpty()
                select new ReviewPlayer(rr.ReplayId, rr.RatingType, p.PlayerId, p.TeamId,
                    p.Duration, (double?)pr.RatingBefore, playerId.HasValue ? (double?)pr.RatingDelta : null,
                    playerId.HasValue ? p.Race : Commander.None)).ToListAsync(token);
            // Streaks follow game time, even when replays were uploaded out of order.
            var byReplay = players.ToLookup(p => p.ReplayId);
            foreach (var match in matches)
            {
                foreach (var group in byReplay[match.ReplayId].GroupBy(p => p.Type))
                    if (results.TryGetValue(group.Key, out var calculator))
                        calculator.Consider(match, group.ToArray());
            }
            if (matches.Count < batchSize)
                break;
            time = matches[^1].Time;
            lastId = matches[^1].ReplayId;
        }
        await LoadTeamsAsync(db, results.Values.Select(c => c.Highlights), playerId, token);
        return results;
    }

    private static bool NeedsTeams(ReplayHighlight highlight) =>
        highlight.Teams is null || highlight.Teams.Any(team => team.Players.Any(p => p.ToonId is null));

    private static async Task LoadTeamsAsync(DsstatsContext db,
        IEnumerable<Dictionary<YearHighlight, ReplayHighlight>> highlights, int? playerId, CancellationToken token)
    {
        // Fetch just the distinct record holders, once across all categories and rating types.
        var cards = highlights.SelectMany(records => records.Where(pair => NeedsTeams(pair.Value))
            .Select(pair => (Records: records, pair.Key, Highlight: pair.Value))).ToArray();
        if (cards.Length == 0)
            return;

        var hashes = cards.Select(card => card.Highlight.ReplayHash).Distinct().ToArray();
        var players = await db.ReplayPlayers
            .Where(p => hashes.Contains(p.Replay!.ReplayHash))
            .OrderBy(p => p.TeamId).ThenBy(p => p.GamePos)
            .Select(p => new
            {
                p.Replay!.ReplayHash, p.Replay.WinnerTeam, p.TeamId, p.PlayerId,
                p.Name, p.Race,
                ToonId = new ToonIdDto
                {
                    Region = p.Player!.ToonId.Region, Realm = p.Player.ToonId.Realm, Id = p.Player.ToonId.Id
                }
            }).ToListAsync(token);
        var rosters = players.GroupBy(p => p.ReplayHash).ToDictionary(g => g.Key, g =>
            g.GroupBy(p => p.TeamId).Select(team => new HighlightTeam(team.Key, team.Key == g.First().WinnerTeam,
                team.Select(p => new HighlightPlayer(p.Name, p.Race, p.PlayerId == playerId, p.PlayerId, p.ToonId))
                    .ToArray())).ToArray());
        foreach (var (records, category, highlight) in cards)
        {
            if (rosters.TryGetValue(highlight.ReplayHash, out var teams))
                records[category] = highlight with { Teams = teams };
        }
    }
}
