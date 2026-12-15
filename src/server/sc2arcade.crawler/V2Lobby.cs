using System.Text.Json;

namespace sc2arcade.crawler.V2;

public sealed record Participant(string Handle, int? Team, string? Race, string? Result);
public sealed record RosterSlot(int Slot, string Kind, string? Handle, int? Team, string? Name = null);
public sealed record Lobby(
    int RegionId, long Epoch, long Id, DateTimeOffset CreatedAt, DateTimeOffset ObservedAt,
    string Status, string Variant, DateTimeOffset? ClosedAt, string State, string? Reason,
    string? Hash, DateTimeOffset? EndedAt, List<Participant> Players, List<RosterSlot> Roster)
{
    public long? RandomSeed { get; init; }
    public int? DurationSeconds { get; init; }
    public string? LobbyMode { get; init; }
    public bool HasRoster { get; init; } = true;
    public string Key => $"{RegionId}/{Epoch}/{Id}";
    public int Results => Players.Count(p => p.Result != null);
    public bool HasWinner => Players.Any(p => p.Result == "win");
    public string WinnerState
    {
        get
        {
            var winners = Players.Where(p => p.Result == "win").ToList();
            if (winners.Count == 0) return "NoWinEvidence";
            if (winners.Any(p => p.Team == null)) return "WinnerTeamMissing";
            return winners.Select(p => p.Team).Distinct().Count() == 1 ? "Determined" : "ConflictingWinners";
        }
    }
    // Both 0/1 and 1/2 occur in v2. Resolve a winner by handle against the roster.
    public int? WinningTeam => WinnerState == "Determined" ? Players.First(p => p.Result == "win").Team : null;
    public string? TeamResult(Participant player) => WinningTeam is not { } winner || player.Team == null
        ? null : player.Team == winner ? "win" : "loss";

    public static Lobby Parse(JsonElement row, DateTimeOffset observedAt, Action<string>? reportInvalid = null)
    {
        var matchInfo = row.GetProperty("match");
        var players = new List<Participant>();
        string? hash = null;
        DateTimeOffset? endedAt = null;
        long? seed = null;
        int? duration = null;
        string? mode = null;
        if (matchInfo.TryGetProperty("match", out var match) && match.ValueKind == JsonValueKind.Object)
        {
            if (match.TryGetProperty("map", out var map) && map.ValueKind == JsonValueKind.Object
                && row.TryGetProperty("map", out var lobbyMap) && lobbyMap.ValueKind == JsonValueKind.Object
                && (Number(map, "id") != Number(lobbyMap, "id")
                    || (Number(map, "regionId") is { } region && region != Number(row, "regionId"))))
                throw new InvalidDataException("Match and lobby maps disagree.");
            hash = Text(match, "hash");
            endedAt = Time(match, "endedAt");
            if (match.TryGetProperty("randomSeed", out var value) && value.ValueKind != JsonValueKind.Null)
            {
                if (value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out var number)) seed = number;
                else reportInvalid?.Invoke("randomSeed");
            }
            if (match.TryGetProperty("durationSeconds", out value) && value.ValueKind != JsonValueKind.Null)
            {
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var seconds) && seconds >= 0)
                    duration = seconds;
                else reportInvalid?.Invoke("durationSeconds");
            }
            if (match.TryGetProperty("lobbyMode", out value) && value.ValueKind != JsonValueKind.Null)
            {
                mode = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                if (mode == null) reportInvalid?.Invoke("lobbyMode");
            }
            foreach (var p in match.GetProperty("players").EnumerateArray())
                players.Add(new(p.GetProperty("player").GetProperty("handle").GetString()!, Number(p, "team"), Text(p, "race"), Text(p, "result")));
        }
        if (players.Select(p => p.Handle).Distinct().Count() != players.Count)
            throw new InvalidDataException("Duplicate player handles in a match.");
        var roster = new List<RosterSlot>();
        bool hasRoster = row.TryGetProperty("roster", out var rosterInfo) && rosterInfo.ValueKind == JsonValueKind.Object;
        if (hasRoster)
            foreach (var slot in rosterInfo.GetProperty("slots").EnumerateArray())
                roster.Add(new(slot.GetProperty("slot").GetInt32(), Text(slot, "kind") ?? "unknown",
                    slot.TryGetProperty("player", out var player) && player.ValueKind == JsonValueKind.Object ? Text(player, "handle") : null,
                    Number(slot, "team"), player.ValueKind == JsonValueKind.Object ? Text(player, "name") : null));
        string state = matchInfo.GetProperty("state").GetString() ?? throw new InvalidDataException("Missing match state.");
        if (state == "match" && hash is null) throw new InvalidDataException("Matched lobby has no match hash.");
        return new(row.GetProperty("regionId").GetInt32(), row.GetProperty("epoch").GetInt64(), row.GetProperty("id").GetInt64(),
            row.GetProperty("createdAt").GetDateTimeOffset(), observedAt, row.GetProperty("status").GetString()!,
            row.TryGetProperty("variant", out var variant) && variant.ValueKind == JsonValueKind.Object ? Text(variant, "name") ?? "unknown" : "unknown",
            Time(row, "closedAt"), state, Text(matchInfo, "reason"), hash, endedAt,
            players.OrderBy(p => p.Handle, StringComparer.Ordinal).ToList(), roster.OrderBy(s => s.Slot).ToList())
        {
            HasRoster = hasRoster, RandomSeed = seed, DurationSeconds = duration, LobbyMode = mode
        };
    }

    private static string? Text(JsonElement value, string name) => value.TryGetProperty(name, out var item) && item.ValueKind != JsonValueKind.Null ? item.GetString() : null;
    private static int? Number(JsonElement value, string name) => value.TryGetProperty(name, out var item) && item.ValueKind != JsonValueKind.Null ? item.GetInt32() : null;
    private static DateTimeOffset? Time(JsonElement value, string name) => value.TryGetProperty(name, out var item) && item.ValueKind != JsonValueKind.Null ? item.GetDateTimeOffset() : null;
}
