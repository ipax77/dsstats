using System.Text.Json;

namespace sc2arcade.v2test;

public sealed record Participant(string Handle, int? Team, string? Race, string? Result);
public sealed record RosterSlot(int Slot, string Kind, string? Handle, int? Team);
public sealed record Lobby(
    int RegionId, long Epoch, long Id, DateTimeOffset CreatedAt, DateTimeOffset ObservedAt,
    string Status, string Variant, DateTimeOffset? ClosedAt, string State, string? Reason,
    string? Hash, DateTimeOffset? EndedAt, List<Participant> Players, List<RosterSlot> Roster)
{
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
    // v2 match teams are zero-based. Do not mix them with the lobby roster's team numbers.
    public int? WinningTeam => WinnerState == "Determined" ? Players.First(p => p.Result == "win").Team : null;
    public string? TeamResult(Participant player) => WinningTeam is not { } winner || player.Team == null
        ? null : player.Team == winner ? "win" : "loss";

    public static Lobby Parse(JsonElement row, DateTimeOffset observedAt)
    {
        var matchInfo = row.GetProperty("match");
        var players = new List<Participant>();
        string? hash = null;
        DateTimeOffset? endedAt = null;
        if (matchInfo.TryGetProperty("match", out var match) && match.ValueKind == JsonValueKind.Object)
        {
            hash = Text(match, "hash");
            endedAt = Time(match, "endedAt");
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
                    Number(slot, "team")));
        string state = matchInfo.GetProperty("state").GetString() ?? throw new InvalidDataException("Missing match state.");
        if (state == "match" && hash is null) throw new InvalidDataException("Matched lobby has no match hash.");
        return new(row.GetProperty("regionId").GetInt32(), row.GetProperty("epoch").GetInt64(), row.GetProperty("id").GetInt64(),
            row.GetProperty("createdAt").GetDateTimeOffset(), observedAt, row.GetProperty("status").GetString()!,
            row.TryGetProperty("variant", out var variant) && variant.ValueKind == JsonValueKind.Object ? Text(variant, "name") ?? "unknown" : "unknown",
            Time(row, "closedAt"), state, Text(matchInfo, "reason"), hash, endedAt,
            players.OrderBy(p => p.Handle, StringComparer.Ordinal).ToList(), roster.OrderBy(s => s.Slot).ToList()) { HasRoster = hasRoster };
    }

    private static string? Text(JsonElement value, string name) => value.TryGetProperty(name, out var item) && item.ValueKind != JsonValueKind.Null ? item.GetString() : null;
    private static int? Number(JsonElement value, string name) => value.TryGetProperty(name, out var item) && item.ValueKind != JsonValueKind.Null ? item.GetInt32() : null;
    private static DateTimeOffset? Time(JsonElement value, string name) => value.TryGetProperty(name, out var item) && item.ValueKind != JsonValueKind.Null ? item.GetDateTimeOffset() : null;
}

public sealed class RegionCoverage(int regionId, int mapId)
{
    public int RegionId { get; set; } = regionId;
    public int MapId { get; set; } = mapId;
    public int Pages { get; set; }
    public int Rows { get; set; }
    public int Duplicates { get; set; }
    public DateTimeOffset? Oldest { get; set; }
    public DateTimeOffset? Newest { get; set; }
    public JsonElement? DepthEnd { get; set; }
    public string StopReason { get; set; } = "NotStarted";
    public bool Complete => StopReason == "CutoffReached";
}

public sealed class Snapshot
{
    public int FormatVersion { get; set; } = 1;
    public const string ProductionApiBase = "https://sc2arcade.com/api/v2/";
    public string ApiBase { get; set; } = ProductionApiBase;
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset Cutoff { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string Status { get; set; } = "Running";
    public string? Error { get; set; }
    public List<RegionCoverage> Regions { get; set; } = [new(1, 208271), new(2, 140436)];
    public List<Lobby> Lobbies { get; set; } = [];
    public bool Complete => Status == "Finished" && Regions.All(r => r.Complete);
}

public static class Files
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static void Save(string path, object value)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }
    public static Snapshot Read(string directory) => JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(Path.Combine(directory, "snapshot.json")), Json)
        ?? throw new InvalidDataException("Missing snapshot.");
}
