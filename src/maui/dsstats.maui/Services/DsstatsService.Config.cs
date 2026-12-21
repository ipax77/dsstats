using dsstats.db;
using dsstats.shared;
using dsstats.shared.Maui;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using dsstats.decode.Discovery;

namespace dsstats.maui.Services;

public partial class DsstatsService
{
    public event EventHandler? CultureChanged;
    public event EventHandler? IgnoreReplaysChanged;
    private readonly SemaphoreSlim configSemaphore = new(1, 1);
    private bool sc2ProfilesRefreshedFromDisk;

    private void OnCultureChanged()
    {
        CultureChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnIgnoreReplaysChanged()
    {
        IgnoreReplaysChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<MauiConfig> GetConfig()
    {
        await configSemaphore.WaitAsync();
        try
        {
            using var scope = scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<DsstatsContext>();

            var config = await GetOrCreateConfig(context);
            return config;
        }
        finally
        {
            configSemaphore.Release();
        }
    }

    public async Task<MauiConfigDto> GetConfigDto()
    {
        await configSemaphore.WaitAsync();
        try
        {
            using var scope = scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<DsstatsContext>();

            var config = await GetOrCreateConfig(context);
            var dto = config.ToDto();
            if (dto.AutoDecode && WatchService == null) await ConfigureWatchingAsync(dto);
            return dto;
        }
        finally
        {
            configSemaphore.Release();
        }
    }

    internal async Task<SessionWindowSettings> GetOrUpdateSessionSettingsAsync(SessionWindowSettings? updated = null)
    {
        await configSemaphore.WaitAsync();
        try
        {
            using var scope = scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<DsstatsContext>();
            var config = await GetOrCreateConfig(context);
            var current = config.ToDto().GetSessionSettings();
            if (updated is null && config.SessionWindowInitialized)
                return current;

            var settings = updated?.Normalize() ?? current with { GameMode = GameMode.None };
            config.SetSessionSettings(settings);
            config.SessionWindowInitialized = true;
            await context.SaveChangesAsync();
            return settings;
        }
        finally
        {
            configSemaphore.Release();
        }
    }

    public Task IgnoreReplaysAsync(IEnumerable<string> paths)
        => UpdateConfigAsync(c => MauiConfigPersistence.AddIgnoredReplays(c, paths));

    public Task SetCultureAsync(string culture) => UpdateConfigAsync(c => c.Culture = culture);

    public Task SetUploadPreferenceAsync(bool enabled, DateTime? askedAt = null)
        => UpdateConfigAsync(c =>
        {
            c.UploadCredential = enabled;
            if (askedAt.HasValue) c.UploadAskTime = askedAt.Value;
        });

    // Only the Settings form replaces folders and profiles. Background operations
    // change individual fields on the latest tracked row under the same lock.
    private async Task UpdateConfigAsync(Action<MauiConfig> update)
    {
        bool cultureChanged, ignoredChanged;
        await configSemaphore.WaitAsync();
        try
        {
            using var scope = scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<DsstatsContext>();
            var current = await GetOrCreateConfig(context);
            var culture = current.Culture;
            var ignored = current.IgnoreReplays;
            update(current);
            cultureChanged = culture != current.Culture;
            ignoredChanged = !ignored.SequenceEqual(current.IgnoreReplays, StringComparer.OrdinalIgnoreCase);
            await context.SaveChangesAsync();
        }
        finally { configSemaphore.Release(); }

        if (cultureChanged) OnCultureChanged();
        if (ignoredChanged) OnIgnoreReplaysChanged();
    }

    public async Task SaveSettingsAsync(MauiConfigDto dto)
    {
        dto.Version = CurrentVersionText;
        bool cultureChanged;
        await configSemaphore.WaitAsync();
        try
        {
            using var scope = scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<DsstatsContext>();
            var config = await GetOrCreateConfig(context);
            cultureChanged = config.Culture != dto.Culture;
            var assignments = MauiConfigPersistence.ApplyConfig(config, dto, context);
            await context.SaveChangesAsync();
            dto.RemovedProfiles.Clear();
            MauiConfigPersistence.SyncGeneratedManualReplayFolderIds(assignments);
            await ConfigureWatchingAsync(dto);
        }
        finally { configSemaphore.Release(); }
        if (cultureChanged) OnCultureChanged();
        OnIgnoreReplaysChanged();
    }

    public Sc2DiscoveryResult? LastProfileScan { get; private set; }

    public async Task<Sc2DiscoveryResult> RefreshDiscoveredProfilesAsync(MauiConfigDto dto, CancellationToken token)
    {
        using var scope = scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DsstatsContext>();
        var profiles = await DiscoverProfilesAsync(context, dto, token);
        MauiConfigPersistence.RefreshDiscoveredProfileDtos(dto, profiles);
        return LastProfileScan!;
    }

    private async Task<List<Sc2Profile>> DiscoverProfilesAsync(DsstatsContext context, MauiConfigDto dto,
        CancellationToken token)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var defaults = Sc2ProfileDiscovery.UserDirectories(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            home, Path.Combine(home, "OneDrive"),
            Environment.GetEnvironmentVariable("OneDrive"),
            Environment.GetEnvironmentVariable("OneDriveConsumer"),
            Environment.GetEnvironmentVariable("OneDriveCommercial"));
        var result = await Sc2ProfileDiscovery.DiscoverAsync(dto.Sc2Directories.Concat(defaults),
            token, allowExternalShortcuts: true);
        var saved = dto.Sc2Profiles.DistinctBy(p => p.ToonId).ToDictionary(
            p => new ToonIdRec(p.ToonId.Region, p.ToonId.Realm, p.ToonId.Id));
        var localNames = await context.GetLocalPlayerNamesAsync(result.Profiles
            .Where(p => p.Name == null && (!saved.TryGetValue(p.ToonId, out var old) || old.Name.Length == 0))
            .Select(p => p.ToonId), token);
        List<Sc2Profile> profiles = [];
        foreach (var group in result.Profiles.GroupBy(p => p.ToonId))
        {
            var id = group.Key;
            var first = group.First();
            saved.TryGetValue(id, out var old);
            var locations = group.Select(p => p.ReplayFolder).Concat(old?.ReplayFolders() ?? [])
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            profiles.Add(new()
            {
                ToonId = new() { Region = id.Region, Realm = id.Realm, Id = id.Id },
                Name = first.Name ?? (string.IsNullOrEmpty(old?.Name) ? localNames.GetValueOrDefault(id) : old.Name) ?? "",
                Folder = locations[0],
                AdditionalFolders = locations[1..],
                Active = true
            });
        }
        LastProfileScan = result;
        return profiles;
    }

    private async Task<MauiConfig> GetOrCreateConfig(DsstatsContext context)
    {
        var config = await context.MauiConfig
            .Include(i => i.Sc2Profiles)
            .Include(i => i.ManualReplayFolders)
            .OrderBy(o => o.MauiConfigId)
            .FirstOrDefaultAsync();

        if (config is null)
        {
            config = new() { Version = CurrentVersionText };
            config.Sc2Profiles = await DiscoverProfilesAsync(context, config.ToDto(), CancellationToken.None);
            context.MauiConfig.Add(config);
            await context.SaveChangesAsync();
            sc2ProfilesRefreshedFromDisk = true;
            return config;
        }

        var changed = false;
        if (!string.Equals(config.Version, CurrentVersionText, StringComparison.Ordinal))
        {
            config.Version = CurrentVersionText;
            changed = true;
        }

        if (!sc2ProfilesRefreshedFromDisk)
        {
            changed |= MauiConfigPersistence.RefreshDiscoveredProfiles(
                config,
                await DiscoverProfilesAsync(context, config.ToDto(), CancellationToken.None),
                context);
            sc2ProfilesRefreshedFromDisk = true;
        }

        if (changed)
        {
            await context.SaveChangesAsync();
        }

        return config;
    }


    public static List<CultureInfo> GetSupportedCultures()
    {
        return
        [
            new CultureInfo("en"),
            new CultureInfo("de"),
            new CultureInfo("fr"),
            new CultureInfo("es"),
            new CultureInfo("ru"),
            new CultureInfo("uk"),
        ];
    }
}
