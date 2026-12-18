using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace dsstats.db;

// Serialize canonical, alias and share claims across API processes, including negative lookups.
public sealed class ReplayIdentityLock
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }
    public long Revision { get; set; }

    public static async Task AcquireAsync(DsstatsContext db, CancellationToken token)
    {
        if (db.Database.CurrentTransaction == null || await db.Set<ReplayIdentityLock>().Where(l => l.Id == 1)
            .ExecuteUpdateAsync(set => set.SetProperty(l => l.Revision, l => l.Revision + 1), token) != 1)
            throw new InvalidOperationException("Replay identity lock unavailable.");
    }
}

[PrimaryKey(nameof(Version), nameof(Digest))]
public sealed class ReplayShare
{
    public int Version { get; set; }
    [MaxLength(64)] public required string Digest { get; set; }
    public int ReplayId { get; set; }
    public bool Ambiguous { get; set; }
}

// Retain claims even after deletion. A published address must never be reassigned.
[PrimaryKey(nameof(Version), nameof(Digest), nameof(ReplayId))]
public sealed class ReplayShareConflict
{
    public int Version { get; set; }
    [MaxLength(64)] public required string Digest { get; set; }
    public int ReplayId { get; set; }
    public DateTime DetectedAt { get; set; }
}

// Recording hashes use a time bucket. Multiple ends can legitimately share one hash.
[PrimaryKey(nameof(Hash), nameof(EndTicks))]
[Index(nameof(ReplayId))]
public sealed class ReplayRecording
{
    [MaxLength(64)] public required string Hash { get; set; }
    public long EndTicks { get; set; }
    public int ReplayId { get; set; }
    public int Duration { get; set; }
    public int? RecordingDurationMs { get; set; }
    public bool Selected { get; set; }
    public bool PlaybackSource { get; set; }
}

public sealed class ReplayRatingWork
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int ReplayId { get; set; }
    public Guid Revision { get; set; }
    public DateTime QueuedAt { get; set; }
}

[Index(nameof(RunId), nameof(ReplayId))]
public sealed class ReplayMetadataAudit
{
    public long ReplayMetadataAuditId { get; set; }
    public Guid RunId { get; set; }
    public int ReplayId { get; set; }
    [MaxLength(64)] public required string Hash { get; set; }
    public long EndTicks { get; set; }
    public DateTime CreatedAt { get; set; }
    [MaxLength(32)] public required string Status { get; set; }
    public required string Before { get; set; }
    public required string After { get; set; }
    public bool Superseded { get; set; }
}
