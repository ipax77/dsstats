using dsstats.shared;
using dsstats.shared.Interfaces;
using System.Runtime.CompilerServices;

namespace dsstats.apiServices;

public sealed class SessionProgressService(ISessionProgressStore store, IReplayRepository repository,
    DecoderReplayRatings decoderRatings) : ISessionProgressService
{
    public async IAsyncEnumerable<(SessionReplayResult Result, ReplayDetails Details)> GetProgressAsync(
        SessionWindowSettings settings, IReadOnlyList<SessionProfile> profiles,
        [EnumeratorCancellation] CancellationToken token)
    {
        if (profiles.Count == 0)
            yield break;

        List<SessionReplay> replays = [];
        Dictionary<ToonIdDto, SessionProfileRating> latest = [];
        var hashes = await store.GetReplayHashesAsync(settings, token);
        foreach (var hash in hashes)
        {
            token.ThrowIfCancellationRequested();
            var details = await repository.GetReplayDetails(hash);
            if (details is null || (settings.GameMode != GameMode.None && details.Replay.GameMode != settings.GameMode))
                continue;

            var replay = details.Replay;
            var matching = profiles.Where(profile => replay.Players.Any(p => p.Player.ToonId == profile.ToonId)).ToList();
            if (matching.Count == 0)
                continue;

            await decoderRatings.LoadAsync(details, token: token);
            token.ThrowIfCancellationRequested();
            var rating = settings.RatingMode == SessionRatingMode.All ? details.GetAllRating() : details.GetDefaultRating();
            var tracked = matching[0].ToonId;
            var gain = rating?.ReplayPlayerRatings.FirstOrDefault(p => p.ToonId == tracked)?.RatingDelta;
            var player = replay.Players.First(p => p.Player.ToonId == tracked);
            var row = new SessionReplay(hash, replay.Gametime, replay.GameMode, replay.Duration,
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
                latest.Values.OrderBy(p => p.Profile.Name).ThenBy(p => p.Profile.ToonId.Region).ToList()), details);
        }
    }
}
