using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;

namespace dsstats.dbServices;

internal static class ReplayShareStore
{
    // Caller holds ReplayIdentityLock for the entire transaction. Only accepted IDs can claim a key.
    public static async Task PublishAsync(DsstatsContext db, IEnumerable<(int Id, string? Digest)> accepted,
        CancellationToken token)
    {
        var claims = accepted.Where(x => x.Digest != null).Distinct().ToList();
        if (claims.Count == 0) return;
        var keys = claims.Select(c => c.Digest!).Distinct().ToArray();
        var existing = await db.ReplayShares.Where(s => s.Version == 1 && keys.Contains(s.Digest))
            .ToDictionaryAsync(s => s.Digest, token);
        var conflicts = await db.ReplayShareConflicts.Where(s => s.Version == 1 && keys.Contains(s.Digest))
            .Select(s => new { s.Digest, s.ReplayId }).ToHashSetAsync(token);
        foreach (var (id, digest) in claims)
        {
            if (!existing.TryGetValue(digest!, out var share))
            {
                existing[digest!] = share = new() { Version = 1, Digest = digest!, ReplayId = id };
                db.ReplayShares.Add(share);
            }
            if (share.ReplayId == id) continue;
            share.Ambiguous = true;
            if (conflicts.Add(new { share.Digest, ReplayId = id }))
                db.ReplayShareConflicts.Add(new() { Version = 1, Digest = share.Digest, ReplayId = id, DetectedAt = DateTime.UtcNow });
        }
    }
}
