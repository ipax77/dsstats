using Microsoft.EntityFrameworkCore;

namespace dsstats.db;

/// <summary>Replay coverage for the SC2Arcade period, published by the daily full rating calculation.</summary>
public sealed class PlayerReplayCounts
{
    public int PlayerId { get; set; }
    public long DsstatsReplayCount { get; set; }
    public long ArcadeReplayCount { get; set; }
    public long MatchedReplayCount { get; set; }
    [Precision(6)]
    public DateTime AsOfUtc { get; set; }
    [Precision(6)]
    public DateTime PublishedAtUtc { get; set; }
}
