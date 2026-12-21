using dsstats.db;
using dsstats.parser;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Json;
using System.Text.Json;

namespace dsstats.maui.Services;

public sealed record MetadataInventory(int[] Eligible, int Uploaded, int[] Pending);

public sealed class MetadataProgress
{
    public Guid RunId { get; set; } = Guid.NewGuid();
    public bool SyncOnly { get; set; }
    public int LastId { get; set; }
    public int Scanned { get; set; }
    public int Enriched { get; set; }
    public int Synced { get; set; }
    public int Unchanged { get; set; }
    public int Skipped { get; set; }
    public int Conflicts { get; set; }
    public int Failed { get; set; }
}

public sealed class MauiReplayMetadata(IDbContextFactory<DsstatsContext> factory)
{
    private const string Pending = "maui-pending";
    private const string Unavailable = "maui-unavailable";

    private static IQueryable<ReplayMetadataAudit> Unconfirmed(DsstatsContext db) =>
        db.ReplayMetadataAudits.Where(a => !a.Superseded && (a.Status == Pending || a.Status == Unavailable));

    private static ReplayMetadataUpdate Evidence(Replay row) =>
        new(row.ReplayHash, ReplayEvidence.Utc(row.Gametime), row.RandomSeed, row.RecordingDurationMs);

    private static async Task QueueAsync(DsstatsContext db, Replay row, ReplayMetadataUpdate before,
        Guid runId, CancellationToken token)
    {
        await Unconfirmed(db).Where(a => a.ReplayId == row.ReplayId)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.Superseded, true), token);
        db.ReplayMetadataAudits.Add(new()
        {
            RunId = runId, ReplayId = row.ReplayId, Hash = row.ReplayHash, EndTicks = before.Gametime.Ticks,
            CreatedAt = DateTime.UtcNow, Status = Pending,
            Before = JsonSerializer.Serialize(before), After = JsonSerializer.Serialize(Evidence(row))
        });
    }

    public async Task AcceptAsync(List<Replay> sent, List<int> acceptedIds, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var current = await db.Replays.Where(r => acceptedIds.Contains(r.ReplayId) && !r.Uploaded)
            .ToDictionaryAsync(r => r.ReplayId, token);
        var runId = Guid.NewGuid();
        foreach (var replay in sent)
        {
            if (!current.TryGetValue(replay.ReplayId, out var saved) || replay.ReplayHash != saved.ReplayHash) continue;
            saved.Uploaded = true;
            // Metadata may have changed while the upload was in flight.
            if (replay.RandomSeed != saved.RandomSeed || replay.RecordingDurationMs != saved.RecordingDurationMs)
                await QueueAsync(db, saved, Evidence(replay), runId, token);
        }
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
    }

    public async Task<bool> CanShareAsync(string hash, CancellationToken token = default)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var blocked = Unconfirmed(db).Where(a => a.Hash == hash).Select(a => a.ReplayId);
        return await db.Replays.AnyAsync(r => r.ReplayHash == hash && r.Uploaded && !blocked.Contains(r.ReplayId), token);
    }

    public async Task<MetadataInventory> InventoryAsync(CancellationToken token, bool brawl = false)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var config = await ConfigAsync(db, token);
        var ignored = Ignored(config);
        if (brawl)
        {
            var candidates = await db.Replays.AsNoTracking()
                .Where(r => r.GameMode == GameMode.BrawlCommanders && !r.BrawlModifiers!.Any())
                .OrderBy(r => r.ReplayId).Select(r => new { r.ReplayId, r.FileName, r.Uploaded }).ToListAsync(token);
            var files = candidates.Where(r => !string.IsNullOrWhiteSpace(r.FileName)
                && !ignored.Contains(MauiConfigPersistence.NormalizeReplayPath(r.FileName))).ToArray();
            return new(files.Select(r => r.ReplayId).ToArray(), files.Count(r => r.Uploaded), []);
        }
        var pending = Unconfirmed(db).Where(a => a.Status == Pending).Select(a => a.ReplayId);
        var rows = await db.Replays.AsNoTracking().OrderBy(r => r.ReplayId)
            .Select(r => new
            {
                r.ReplayId, r.FileName,
                Missing = r.RandomSeed == null || r.RecordingDurationMs == null,
                r.Uploaded,
                Pending = pending.Contains(r.ReplayId)
            }).Where(r => r.Missing || r.Pending).ToListAsync(token);
        var included = rows.Where(r => !string.IsNullOrWhiteSpace(r.FileName)
            && !ignored.Contains(MauiConfigPersistence.NormalizeReplayPath(r.FileName))).ToList();
        return new(included.Where(r => r.Missing).Select(r => r.ReplayId).ToArray(),
            included.Count(r => r.Missing && r.Uploaded),
            included.Where(r => r.Pending && r.Uploaded).Select(r => r.ReplayId).ToArray());
    }

    private static Task<MauiConfig?> ConfigAsync(DsstatsContext db, CancellationToken token) =>
        db.MauiConfig.AsNoTracking().OrderBy(c => c.MauiConfigId).FirstOrDefaultAsync(token);

    private static HashSet<string> Ignored(MauiConfig? config) =>
        (config?.IgnoreReplays ?? []).Select(MauiConfigPersistence.NormalizeReplayPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public async Task<string> EnrichAsync(int id, CancellationToken token, string? fallbackFolder = null, Guid? runId = null, bool brawl = false)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var stored = await db.Replays.AsNoTracking().Include(r => r.Players).ThenInclude(p => p.Player)
            .SingleOrDefaultAsync(r => r.ReplayId == id, token);
        if (stored?.FileName is not { Length: > 0 } original
            || !original.EndsWith(".SC2Replay", StringComparison.OrdinalIgnoreCase)) return "skipped";
        var ignored = Ignored(await ConfigAsync(db, token));
        if (ignored.Contains(MauiConfigPersistence.NormalizeReplayPath(original))) return "skipped";
        var path = original;
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
        {
            if (fallbackFolder == null) return "skipped";
            path = Path.Combine(fallbackFolder, Path.GetFileName(original));
            if (!File.Exists(path) || ignored.Contains(MauiConfigPersistence.NormalizeReplayPath(path))) return "skipped";
        }

        var dto = stored.ToDto();
        await using var file = File.OpenRead(path);
        if (file.Length is 0 or > 5 * 1024 * 1024) return "skipped";
        var outcome = brawl ? await ReplayMetadataReader.EnrichBrawlAsync(file, dto, token)
            : await ReplayMetadataReader.EnrichAsync(file, dto, token);
        if (outcome != "enriched") return outcome;

        // Keep file I/O outside the write transaction. Never replace a replay or its dependents.
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var row = await db.Replays.SingleOrDefaultAsync(r => r.ReplayId == id, token);
        if (row == null || row.FileName != original || row.ReplayHash != stored.ReplayHash || row.Gametime != stored.Gametime
            || row.RandomSeed != stored.RandomSeed || row.RecordingDurationMs != stored.RecordingDurationMs)
            return "conflict";
        if (brawl)
        {
            if (row.GameMode != GameMode.BrawlCommanders || row.Duration != stored.Duration) return "conflict";
            if (await db.ReplayBrawlModifiers.AnyAsync(m => m.ReplayId == id, token)) return "unchanged";
            var players = await db.ReplayPlayers.Where(p => p.ReplayId == id).ToListAsync(token);
            if (players.Count != stored.Players.Count || players.Any(p => !stored.Players.Any(s =>
                s.ReplayPlayerId == p.ReplayPlayerId && s.PlayerId == p.PlayerId))) return "conflict";
            row.BrawlModifiers = BrawlData.Modifiers(dto);
            foreach (var player in players)
                player.AuraPicks = BrawlData.Picks(dto.Players.Single(p => p.Player.PlayerId == player.PlayerId), dto);
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return "enriched";
        }
        row.RandomSeed ??= dto.RandomSeed;
        if (row.RecordingDurationMs == null && dto.RecordingDurationMs != null)
        {
            row.RecordingDurationMs = dto.RecordingDurationMs;
            if (row.GameStartTimeSource < GameStartTimeSource.ReplayHeader)
            {
                row.GameStartTime = dto.GameStartTime;
                row.GameStartTimeSource = dto.GameStartTimeSource;
                row.GameStartHash = row.ReplayHash;
            }
        }

        if (row.Uploaded)
            await QueueAsync(db, row, Evidence(stored), runId ?? Guid.NewGuid(), token);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return "enriched";
    }

    public async Task SyncAsync(HttpClient client, int[] ids, MetadataProgress progress, CancellationToken token)
    {
        if (ids.Length is < 1 or > 50) throw new ArgumentOutOfRangeException(nameof(ids));
        await using var db = await factory.CreateDbContextAsync(token);
        var config = await db.MauiConfig.AsNoTracking().AsSplitQuery().Include(c => c.Sc2Profiles)
            .Include(c => c.ManualReplayFolders).OrderBy(c => c.MauiConfigId).FirstOrDefaultAsync(token);
        if (config?.UploadCredential != true) return;
        var scanner = config.ToDto().CreateScanner();
        var blocked = await db.GetExcludedUploaderReplayIdsAsync(ids, scanner.ExcludedIds, token);
        var pending = Unconfirmed(db).Where(a => a.Status == Pending && ids.Contains(a.ReplayId));
        var rows = await (from s in pending
                          join r in db.Replays on s.ReplayId equals r.ReplayId
                          where r.Uploaded && s.Hash == r.ReplayHash
                          select new { s.ReplayMetadataAuditId, r.ReplayId, r.ReplayHash, r.Gametime, r.FileName, r.RandomSeed, r.RecordingDurationMs })
                          .ToListAsync(token);
        var batch = rows.Where(r => r.FileName != null && !blocked.Contains(r.ReplayId) && !scanner.IsReplayExcluded(r.FileName))
            .Select(r => new ReplayMetadataUpdate(r.ReplayHash, ReplayEvidence.Utc(r.Gametime), r.RandomSeed, r.RecordingDurationMs))
            .ToDictionary(r => r.Hash);
        if (batch.Count == 0) return;
        using var response = await client.PostAsJsonAsync($"api10/upload/metadata/{progress.RunId}", batch.Values, token);
        response.EnsureSuccessStatusCode();
        var results = await response.Content.ReadFromJsonAsync<List<ReplayMetadataResult>>(token) ?? [];
        var statuses = results.ToDictionary(r => r.Hash, r => r.Status);

        await using var tx = await db.Database.BeginTransactionAsync(token);
        var sentAudits = rows.Select(r => r.ReplayMetadataAuditId).ToArray();
        var current = await (from s in pending
                             join r in db.Replays on s.ReplayId equals r.ReplayId
                             where sentAudits.Contains(s.ReplayMetadataAuditId) && s.Hash == r.ReplayHash && r.Uploaded
                             select new { Audit = s, r.ReplayHash, r.RandomSeed, r.RecordingDurationMs }).ToListAsync(token);
        foreach (var row in current)
        {
            if (!batch.TryGetValue(row.ReplayHash, out var item) || item.RandomSeed != row.RandomSeed
                || item.RecordingDurationMs != row.RecordingDurationMs) continue;
            switch (statuses.GetValueOrDefault(item.Hash))
            {
                case "synced": case "unchanged":
                    row.Audit.Status = "maui-confirmed";
                    progress.Synced++;
                    break;
                case "conflict": case "skipped":
                    row.Audit.Status = Unavailable;
                    if (statuses[item.Hash] == "conflict") progress.Conflicts++;
                    else progress.Skipped++;
                    break;
                default: progress.Failed++; break;
            }
        }
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
    }
}
