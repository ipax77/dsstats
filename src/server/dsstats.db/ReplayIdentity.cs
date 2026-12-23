using System.ComponentModel.DataAnnotations;

namespace dsstats.db;

public sealed class ReplayHashAlias
{
    [Key, MaxLength(64)]
    public required string Hash { get; set; }
    public int ReplayId { get; set; }
    public Replay Replay { get; set; } = null!;
}

// No FK. Keep the evidence and job reference even if the replay is later removed.
public sealed class ReplayImportConflict
{
    [Key, MaxLength(64)]
    public required string Fingerprint { get; set; }
    [MaxLength(64)]
    public required string ReplayHash { get; set; }
    [MaxLength(64)]
    public required string CanonicalHash { get; set; }
    public long? StoredSeed { get; set; }
    public long? IncomingSeed { get; set; }
    public DateTime Gametime { get; set; }
    public DateTime DetectedAt { get; set; }
    [MaxLength(128)]
    public required string Source { get; set; }
    [MaxLength(32)]
    public required string Reason { get; set; }
}

public static class ReplayLookup
{
    // Both branches use unique indexes. A single level of indirection prevents alias chains.
    public static IQueryable<int> ReplayIdsForHash(this DsstatsContext db, string hash) =>
        db.Replays.Where(r => r.ReplayHash == hash).Select(r => r.ReplayId)
            .Concat(db.ReplayHashAliases.Where(a => a.Hash == hash).Select(a => a.ReplayId));

    public static IQueryable<Replay> ByReplayHash(this DsstatsContext db, string hash)
    {
        // SQLite scans Replays for a correlated EXISTS. Look up both indexed IDs first.
        if (db.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            var ids = db.ReplayIdsForHash(hash);
            return db.Replays.Where(r => ids.Contains(r.ReplayId));
        }

        // An IN over ReplayIdsForHash can make MySQL evaluate the hash lookup for every row.
        return db.Replays.Where(r => r.ReplayHash == hash)
            .Union(db.Replays.Where(r => db.ReplayHashAliases.Any(a => a.Hash == hash && a.ReplayId == r.ReplayId)));
    }
}
