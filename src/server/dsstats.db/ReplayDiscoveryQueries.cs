using dsstats.shared;
using dsstats.shared.Upload;
using Microsoft.EntityFrameworkCore;

namespace dsstats.db;

public static class ReplayDiscoveryQueries
{
    public static async Task<Dictionary<ToonIdRec, string>> GetLocalPlayerNamesAsync(
        this DsstatsContext context, IEnumerable<ToonIdRec> missing, CancellationToken token)
    {
        var ids = missing.Select(id => id.Id).Distinct().ToArray();
        if (ids.Length == 0) return [];
        return await context.Players.AsNoTracking().Where(p => ids.Contains(p.ToonId.Id))
            .Select(p => new { p.ToonId.Region, p.ToonId.Realm, p.ToonId.Id, p.Name })
            .ToDictionaryAsync(p => new ToonIdRec(p.Region, p.Realm, p.Id), p => p.Name, token);
    }

    // A first import may have supplied a name that wasn't known during discovery.
    public static async Task<List<RequestNames>> GetUploadNamesAsync(this DsstatsContext context,
        IEnumerable<(ToonIdRec Id, string Name)> profiles, CancellationToken token)
    {
        var active = profiles.Where(p => p.Id.Id > 0).DistinctBy(p => p.Id).ToList();
        var local = await context.GetLocalPlayerNamesAsync(
            active.Where(p => string.IsNullOrWhiteSpace(p.Name)).Select(p => p.Id), token);
        List<RequestNames> result = [];
        foreach (var (id, name) in active)
        {
            var resolved = string.IsNullOrWhiteSpace(name) ? local.GetValueOrDefault(id) : name;
            if (!string.IsNullOrWhiteSpace(resolved))
                result.Add(new() { RegionId = id.Region, RealmId = id.Realm, ToonId = id.Id, Name = resolved });
        }
        return result;
    }

    public static async Task<HashSet<int>> GetExcludedUploaderReplayIdsAsync(this DsstatsContext context,
        IReadOnlyCollection<int> replayIds, IReadOnlySet<ToonIdRec> excludedIds, CancellationToken token)
    {
        if (excludedIds.Count == 0 || replayIds.Count == 0) return [];
        var uploaders = await context.ReplayPlayers.AsNoTracking()
            .Where(p => p.IsUploader && replayIds.Contains(p.ReplayId) && p.Player != null)
            .Select(p => new { p.ReplayId, p.Player!.ToonId.Region, p.Player.ToonId.Realm, p.Player.ToonId.Id })
            .ToListAsync(token);
        return uploaders.Where(p => excludedIds.Contains(new(p.Region, p.Realm, p.Id)))
            .Select(p => p.ReplayId).ToHashSet();
    }

    public static async Task<List<int>> GetPendingUploadIdsAsync(this DsstatsContext context,
        Func<string?, bool> isExcluded, IReadOnlySet<ToonIdRec> excludedIds, CancellationToken token)
    {
        const int pageSize = 250;
        const int sidecarLimit = 50;
        List<int> eligible = [];
        var limit = pageSize;
        // Page past excluded rows without marking them uploaded or starving older replays.
        for (int offset = 0; eligible.Count < limit; offset += pageSize)
        {
            var page = await context.Replays.AsNoTracking().Where(r => !r.Uploaded)
                .OrderByDescending(r => r.Gametime).ThenByDescending(r => r.ReplayId)
                .Select(r => new { r.ReplayId, r.FileName, HasSidecar = r.SpawnPlayback != null })
                .Skip(offset).Take(pageSize).ToListAsync(token);
            var blocked = await context.GetExcludedUploaderReplayIdsAsync(
                page.Select(r => r.ReplayId).ToArray(), excludedIds, token);
            foreach (var row in page)
            {
                if (blocked.Contains(row.ReplayId) || isExcluded(row.FileName)) continue;
                if (row.HasSidecar) limit = sidecarLimit;
                eligible.Add(row.ReplayId);
                if (eligible.Count >= limit) break;
            }
            if (page.Count < pageSize) break;
        }
        return eligible.Take(limit).ToList();
    }

    public static async Task<HashSet<string>> GetExistingReplayPathsAsync(this DsstatsContext context,
        IReadOnlyCollection<string> replayPaths, CancellationToken token)
    {
        if (replayPaths.Count == 0) return [];
        var paths = await context.Replays.AsNoTracking()
            .Where(x => x.FileName != null && replayPaths.Contains(x.FileName))
            .Select(x => x.FileName!)
            .ToListAsync(token);
        return paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
