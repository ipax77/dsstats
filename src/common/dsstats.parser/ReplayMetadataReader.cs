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
        var status = CheckIdentity(replay, local);
        if (status != null) return status;
        long? seed = replay.Initdata?.LobbyState?.RandomSeed;
        var length = ValidLength(replay, local);
        if ((local.RandomSeed.HasValue || !seed.HasValue) && (local.RecordingDurationMs.HasValue || !length.HasValue))
            return "unchanged";
        local.RandomSeed ??= seed;
        local.RecordingDurationMs ??= length;
        if (length.HasValue) ReplayTiming.Validate(local);
        return "enriched";
    }

    private static int? ValidLength(Sc2Replay replay, ReplayDto local)
    {
        var length = DirectStrikeReplayDtoMapper.RecordingLength(replay);
        return ReplayTiming.HeaderStart(local.Gametime, local.Duration, length) == null ? null : length;
    }

    private static string? CheckIdentity(Sc2Replay replay, ReplayDto local)
    {
        if (replay.Details is not { } details || details.DateTimeUTC != ReplayEvidence.Utc(local.Gametime)
            || details.Title != local.Title || (local.BaseBuild > 0 && replay.Header?.BaseBuild != local.BaseBuild))
            return "skipped";
        var roster = details.Players.Where(p => p.Observe == 0)
            .Select(p => new ToonIdDto { Region = p.Toon.Region, Realm = p.Toon.Realm, Id = p.Toon.Id }).ToArray();
        if (roster.Length != local.Players.Count || roster.Distinct().Count() != roster.Length
            || !roster.ToHashSet().SetEquals(local.Players.Select(p => p.Player.ToonId))) return "skipped";

        long? seed = replay.Initdata?.LobbyState?.RandomSeed;
        var length = ValidLength(replay, local);
        if ((local.RandomSeed.HasValue && seed.HasValue && seed != local.RandomSeed)
            || (local.RecordingDurationMs.HasValue && length.HasValue && length != local.RecordingDurationMs))
            return "conflict";
        return null;
    }

    public static async Task<string> EnrichBrawlAsync(Stream stream, ReplayDto local, CancellationToken token)
    {
        if (local.GameMode != GameMode.BrawlCommanders) return "skipped";
        if (local.BrawlModifiers is { Count: > 0 }) return "unchanged";
        var replay = await new ReplayDecoder().DecodeAsync(stream, new ReplayDecoderOptions
        {
            Details = true, Initdata = true, Metadata = true, TrackerEvents = true,
            GameEvents = false, MessageEvents = false, AttributeEvents = false
        }, token);
        var status = CheckIdentity(replay, local);
        if (status != null) return status;
        var parsed = Sc2DirectStrike.Parser.Sc2DirectStrikeParser.ReadBrawl(replay);
        if (parsed?.BrawlModifiers is not { Count: > 0 }) return "skipped";
        foreach (var player in local.Players)
        {
            var toon = player.Player.ToonId;
            player.AuraPicks = parsed.Players.Single(p =>
                p.Id == toon.Id && p.Region == toon.Region && p.Realm == toon.Realm).AuraPicks;
        }
        local.BrawlModifiers = parsed.BrawlModifiers;
        return "enriched";
    }
}
