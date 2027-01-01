using dsstats.shared;
using dsstats.shared.Interfaces;
using System.Runtime.CompilerServices;

namespace dsstats.apiServices;

public sealed class SessionProgressService(ISessionProgressStore store, DecoderReplayRatings decoderRatings)
    : ISessionProgressService
{
    public async IAsyncEnumerable<(SessionReplayResult Result, SessionRatingUpdate Ratings)> GetProgressAsync(
        SessionWindowSettings settings, IReadOnlyList<SessionProfile> profiles,
        [EnumeratorCancellation] CancellationToken token)
    {
        if (profiles.Count == 0)
            yield break;

        List<SessionReplay> replays = [];
        Dictionary<ToonIdDto, SessionProfileRating> latest = [];
        var window = await store.GetSessionReplaysAsync(settings, token);
        token.ThrowIfCancellationRequested();
        foreach (var replay in window)
        {
            token.ThrowIfCancellationRequested();
            if (settings.GameMode != GameMode.None && replay.GameMode != settings.GameMode)
                continue;

            var matching = profiles.Where(profile => replay.Players.Any(p => p.ToonId == profile.ToonId)).ToList();
            if (matching.Count == 0)
                continue;

            var ratings = await decoderRatings.LoadSessionAsync(replay, token);
            token.ThrowIfCancellationRequested();
            var type = settings.RatingMode == SessionRatingMode.All ? RatingType.All
                : ReplayRules.GetDefaultRatingType(replay.GameMode, replay.Players.Count, replay.TournamentEdition);
            var rating = ratings.FirstOrDefault(r => r.RatingType == type)
                ?? ratings.FirstOrDefault(r => r.RatingType == RatingType.All);
            var tracked = matching[0].ToonId;
            var gain = rating?.ReplayPlayerRatings.FirstOrDefault(p => p.ToonId == tracked)?.RatingDelta;
            var player = replay.Players.First(p => p.ToonId == tracked);
            var row = new SessionReplay(replay.ReplayHash, replay.Gametime, replay.GameMode, replay.Duration,
                player.TeamId == replay.WinnerTeam, gain.HasValue ? rating?.RatingType : null, gain);
            replays.Add(row);

            if (rating is not null)
            {
                foreach (var profile in matching)
                {
                    if (latest.ContainsKey(profile.ToonId))
                        continue;
                    var entry = rating.ReplayPlayerRatings.FirstOrDefault(p => p.ToonId == profile.ToonId);
                    if (entry is not null)
                        latest.Add(profile.ToonId, new(profile, row, rating.RatingType,
                            entry.RatingBefore + entry.RatingDelta, entry.RatingDelta));
                }
            }

            yield return (new SessionReplayResult(replays.ToArray(),
                latest.Values.OrderBy(p => p.Profile.Name).ThenBy(p => p.Profile.ToonId.Region).ToList()),
                new SessionRatingUpdate(replay.ReplayHash, ratings));
        }
    }
}
