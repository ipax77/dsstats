using dsstats.shared;
using s2protocol.NET;

namespace dsstats.parser;

public static class ReplayMetadataReader
{
    // A folder may have been rebound or a file replaced since the original import.
    public static async Task<string> EnrichAsync(Stream stream, ReplayDto local, CancellationToken token)
    {
        var replay = await new ReplayDecoder().DecodeAsync(stream, new ReplayDecoderOptions
        {
            Details = true, Initdata = true, Metadata = false, MessageEvents = false,
            GameEvents = false, TrackerEvents = false, AttributeEvents = false
        }, token);
        if (replay.Details is not { } details || details.DateTimeUTC != ReplayEvidence.Utc(local.Gametime)
            || details.Title != local.Title || (local.BaseBuild > 0 && replay.Header?.BaseBuild != local.BaseBuild))
            return "skipped";
        var roster = details.Players.Where(p => p.Observe == 0)
            .Select(p => new ToonIdDto { Region = p.Toon.Region, Realm = p.Toon.Realm, Id = p.Toon.Id }).ToArray();
        if (roster.Length != local.Players.Count || roster.Distinct().Count() != roster.Length
            || !roster.ToHashSet().SetEquals(local.Players.Select(p => p.Player.ToonId))) return "skipped";

        long? seed = replay.Initdata?.LobbyState?.RandomSeed;
        var length = DirectStrikeReplayDtoMapper.RecordingLength(replay);
        if (ReplayTiming.HeaderStart(local.Gametime, local.Duration, length) == null) length = null;
        if ((local.RandomSeed.HasValue && seed.HasValue && seed != local.RandomSeed)
            || (local.RecordingDurationMs.HasValue && length.HasValue && length != local.RecordingDurationMs))
            return "conflict";
        if ((local.RandomSeed.HasValue || !seed.HasValue) && (local.RecordingDurationMs.HasValue || !length.HasValue))
            return "unchanged";
        local.RandomSeed ??= seed;
        local.RecordingDurationMs ??= length;
        if (length.HasValue) ReplayTiming.Validate(local);
        return "enriched";
    }
}
