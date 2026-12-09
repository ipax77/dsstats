using dsstats.db;
using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace dsstats.maui.Services;

public sealed class MauiSessionProgressStore(IServiceScopeFactory scopeFactory, DsstatsService dsstatsService)
    : ISessionProgressStore
{
    public Task<SessionWindowSettings> GetSettingsAsync()
        => dsstatsService.GetOrUpdateSessionSettingsAsync();

    public Task SaveSettingsAsync(SessionWindowSettings settings)
        => dsstatsService.GetOrUpdateSessionSettingsAsync(settings);

    private async Task EnsureManualReplayFolderIdentities(MauiConfig config, CancellationToken token)
    {
        var folders = config.ManualReplayFolders
            .Where(folder => folder.Active &&
                !string.IsNullOrWhiteSpace(folder.Folder) &&
                !HasDetectedToonId(folder))
            .Select(folder => new ManualFolderDetectionTarget(
                folder.MauiReplayFolderId,
                MauiConfigPersistence.NormalizeFolderPath(folder.Folder)))
            .Where(folder => folder.MauiReplayFolderId > 0 && !string.IsNullOrWhiteSpace(folder.Folder))
            .DistinctBy(folder => folder.MauiReplayFolderId)
            .ToList();

        if (folders.Count == 0)
        {
            return;
        }

        using var scope = scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DsstatsContext>();
        var folderIds = folders
            .Select(target => target.MauiReplayFolderId)
            .ToArray();
        var dbFolders = await context.ManualReplayFolders
            .Where(folder => folderIds.Contains(folder.MauiReplayFolderId))
            .ToDictionaryAsync(folder => folder.MauiReplayFolderId, token);

        var changed = false;
        foreach (var folder in folders)
        {
            token.ThrowIfCancellationRequested();

            if (!dbFolders.TryGetValue(folder.MauiReplayFolderId, out var dbFolder) ||
                HasDetectedToonId(dbFolder))
            {
                continue;
            }

            var candidate = await MauiManualReplayFolderDetection.DetectProfileCandidate(context, folder.Folder, token);
            if (candidate is null)
            {
                continue;
            }

            changed |= MauiConfigPersistence.SetDetectedProfile(
                dbFolder,
                candidate.Name,
                candidate.ToonId,
                DateTime.UtcNow,
                candidate.ReplayCount);

            var configFolder = config.ManualReplayFolders
                .FirstOrDefault(existing => existing.MauiReplayFolderId == folder.MauiReplayFolderId);
            if (configFolder is not null)
            {
                configFolder.DetectedName = dbFolder.DetectedName;
                configFolder.DetectedToonIdRegion = dbFolder.DetectedToonIdRegion;
                configFolder.DetectedToonIdRealm = dbFolder.DetectedToonIdRealm;
                configFolder.DetectedToonIdId = dbFolder.DetectedToonIdId;
                configFolder.DetectedAtUtc = dbFolder.DetectedAtUtc;
                configFolder.DetectedReplayCount = dbFolder.DetectedReplayCount;
            }
        }

        if (changed)
        {
            await context.SaveChangesAsync(token);
        }
    }

    public async Task<List<string>> GetReplayHashesAsync(SessionWindowSettings settings, CancellationToken token)
    {
        using var scope = scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DsstatsContext>();

        var newest = context.Replays.AsNoTracking().OrderByDescending(replay => replay.Gametime);
        var fromUtc = DateTime.UtcNow.AddHours(-settings.Hours);
        var window = settings.Mode == SessionWindowMode.Time
            ? newest.Where(replay => replay.Gametime >= fromUtc)
            : newest.Take(settings.ReplayCount);
        return await window.Select(replay => replay.ReplayHash).ToListAsync(token);
    }

    public async Task<List<SessionProfile>> GetActiveProfilesAsync(CancellationToken token)
    {
        var config = await dsstatsService.GetConfig();
        await EnsureManualReplayFolderIdentities(config, token);
        var profiles = config.Sc2Profiles
            .Where(IsValidProfile)
            .Select(profile => new SessionProfile(
                profile.Name,
                CloneToonId(profile.ToonId)))
            .ToList();

        profiles.AddRange(config.ManualReplayFolders
            .Where(folder => folder.Active && HasDetectedToonId(folder))
            .Select(folder => new SessionProfile(
                string.IsNullOrWhiteSpace(folder.DetectedName)
                    ? Path.GetFileName(folder.Folder)
                    : folder.DetectedName!,
                new()
                {
                    Region = folder.DetectedToonIdRegion.GetValueOrDefault(),
                    Realm = folder.DetectedToonIdRealm.GetValueOrDefault(),
                    Id = folder.DetectedToonIdId.GetValueOrDefault(),
                })));

        return profiles
            .DistinctBy(profile => profile.ToonId)
            .ToList();
    }

    private static bool IsValidProfile(Sc2Profile profile)
        => profile.Active && profile.ToonId.Id > 0;

    private static bool HasDetectedToonId(MauiReplayFolder folder)
        => folder.DetectedToonIdId > 0;

    private static ToonIdDto CloneToonId(ToonId toonId)
        => new()
        {
            Id = toonId.Id,
            Region = toonId.Region,
            Realm = toonId.Realm,
        };

    private readonly record struct ManualFolderDetectionTarget(int MauiReplayFolderId, string Folder);
}
