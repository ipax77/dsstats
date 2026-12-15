namespace dsstats.shared.Arcade;

public enum ArcadeLobbyMode { Unknown, Public, Private, Matchmade }

public record ArcadeReplayDto
{
    public int RegionId { get; set; }
    public long BnetBucketId { get; set; }
    public long BnetRecordId { get; set; }
    // Older lobbies lack a summary. Bad depot metadata must not discard an otherwise valid replay.
    public string? S2gsHash
    {
        get;
        set => field = value is { Length: 64 } && value.All(char.IsAsciiHexDigit) ? value.ToLowerInvariant() : null;
    }
    public long? RandomSeed { get; set; }
    public int? DurationSeconds { get; set; }
    public DateTime? EndedAt { get; set; }
    public ArcadeLobbyMode? LobbyMode { get; set; }
    public GameMode GameMode { get; set; }
    public DateTime CreatedAt { get; set; }
    public int Duration { get; set; }
    public int PlayerCount { get; set; }
    public int WinnerTeam { get; set; }
    public List<ArcadeReplayPlayerDto> Players { get; set; } = [];
}

public class ArcadeReplayPlayerDto
{
    public int SlotNumber { get; set; }
    public int Team { get; set; }
    public int ArcadeReplayId { get; set; }
    public PlayerDto Player { get; set; } = new();
}

public sealed record ArcadeReplayKey(int RegionId, long BnetBucketId, long BnetRecordId);
