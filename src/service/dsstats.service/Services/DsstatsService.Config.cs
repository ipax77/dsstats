using dsstats.service.Models;
using dsstats.shared;
using Microsoft.Win32;
using System.Management;
using dsstats.decode.Discovery;
using System.Runtime.Versioning;

namespace dsstats.service.Services;

internal sealed partial class DsstatsService
{
    private readonly SemaphoreSlim configSemaphore = new(1, 1);

    internal async Task<AppOptions> GetConfig(CancellationToken token)
    {
        await configSemaphore.WaitAsync(token);
        try
        {
            var loaded = await DsstatsConfigLoader.Load(appFolder,
                DsstatsServicePaths.GetLegacyAppFolders(appFolder, logger), token);
            return loaded.Options;
        }
        finally
        {
            configSemaphore.Release();
        }
    }

    private async Task DiscoverProfiles(AppOptions config, CancellationToken token)
    {
        var roots = new HashSet<string>(config.Sc2Directories, StringComparer.OrdinalIgnoreCase);
        if (OperatingSystem.IsWindows()) AddUserDirectories(roots, token);

        var result = await Sc2ProfileDiscovery.DiscoverAsync(roots, token);
        foreach (var issue in result.Issues)
            logger.LogWarning("Cannot discover SC2 profiles in {Directory}: {Reason}", issue.Path, issue.Reason);

        config.Sc2Profiles = result.Profiles.Select(p => new Sc2Profile
        {
            Name = p.Name ?? string.Empty,
            PlayerId = new(p.ToonId.Id, p.ToonId.Realm, p.ToonId.Region),
            Folder = p.ReplayFolder
        }).ToList();

        if (config.Sc2Profiles.Count == 0 && config.CustomFolders.Count == 0)
            logger.LogWarning("No SC2 profiles found in {Count} locations.", roots.Count);
    }

    [SupportedOSPlatform("windows")]
    private void AddUserDirectories(HashSet<string> roots, CancellationToken token)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT SID, LocalPath, Loaded, Special FROM Win32_UserProfile WHERE Special = FALSE");
            using var users = searcher.Get();
            foreach (ManagementObject user in users)
            {
                token.ThrowIfCancellationRequested();
                using (user)
                {
                    try
                    {
                        if (user["LocalPath"] is not string home || user["SID"] is not string sid) continue;
                        AddLocalRoots(roots, home, null, Path.Combine(home, "OneDrive"));
                        if (user["Loaded"] is not true) continue;

                        using var hive = Registry.Users.OpenSubKey(sid);
                        using var folders = hive?.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders");
                        AddLocalRoots(roots, home, folders?.GetValue("Personal") as string);
                        using var accounts = hive?.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts");
                        if (accounts == null) continue;
                        foreach (var name in accounts.GetSubKeyNames())
                        {
                            using var account = accounts.OpenSubKey(name);
                            AddLocalRoots(roots, home, null, account?.GetValue("UserFolder") as string);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning("Could not read one Windows profile: {Reason}", ex.Message);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not enumerate Windows profiles: {Reason}", ex.Message);
        }
    }

    private static void AddLocalRoots(HashSet<string> roots, string home, string? documents, params string?[] oneDrive)
    {
        foreach (var path in Sc2ProfileDiscovery.UserDirectories(documents, home, oneDrive))
            if (!path.StartsWith('\\') && Directory.Exists(path)) roots.Add(path);
    }

    internal static List<ToonIdDto> GetToonIds(AppOptions config)
    {
        return FilterProfiles(config)
            .DistinctBy(p => p.PlayerId)
            .Select(s => new ToonIdDto
            {
                Id = s.PlayerId.ToonId,
                Realm = s.PlayerId.RealmId,
                Region = s.PlayerId.RegionId
            })
            .ToList();
    }

    internal static List<string> GetReplayFolders(AppOptions config)
    {
        return FilterProfiles(config)
            .Select(s => s.Folder)
            .Concat(config.CustomFolders)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IEnumerable<Sc2Profile> FilterProfiles(AppOptions config)
    {
        var ignoreIds = config.IgnoreProfiles
            .Select(p => p.PlayerId)
            .ToHashSet();

        return config.Sc2Profiles
            .Where(p => !ignoreIds.Contains(p.PlayerId));
    }
}
