using dsstats.service.Models;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Reflection;

namespace dsstats.service.Services;

internal static class DsstatsConfigLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private static readonly HashSet<string> PersistedKeys = typeof(AppOptions).GetProperties()
        .Where(p => p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>() == null)
        .Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static async Task<DsstatsConfigLoadResult> Load(
        string appFolder,
        IReadOnlyList<string> legacyFolders,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(appFolder);

        var stableConfigFile = Path.Combine(appFolder, DsstatsServicePaths.ConfigFileName);
        // Legacy locations are migration sources only. A newer file in a user profile
        // must never replace a machine-wide opt-out.
        var configFiles = File.Exists(stableConfigFile)
            ? [stableConfigFile] : GetConfigFiles(appFolder, legacyFolders);
        var configs = new List<DsstatsConfigCandidate>();
        foreach (var configFile in configFiles)
        {
            var config = await TryReadConfig(configFile, ct);
            if (config is not null)
            {
                configs.Add(config);
            }
            else if (string.Equals(configFile, stableConfigFile, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Cannot read {stableConfigFile}. Settings preserved, processing suspended.");
            }
        }

        var selected = configs
            .OrderByDescending(config => config.Options.ConfigVersion)
            .ThenByDescending(config => config.LastWriteTimeUtc)
            .ThenByDescending(config => GetConfigFileRank(config.Path))
            .FirstOrDefault();

        if (selected is null && configFiles.Count != 0)
            throw new InvalidDataException("No readable worker configuration found. Processing suspended.");

        var options = selected?.Options ?? new AppOptions();
        bool existing = string.Equals(selected?.Path, stableConfigFile, StringComparison.OrdinalIgnoreCase);
        if (!existing || selected?.UpgradedJson != null)
        {
            var temporary = stableConfigFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, selected?.UpgradedJson ?? JsonSerializer.Serialize(options, JsonOptions), ct);
                File.Move(temporary, stableConfigFile, overwrite: existing);
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        return new(
            options,
            stableConfigFile,
            selected?.Path,
            selected is null,
            configs.Count);
    }

    internal static AppOptions? ReadConfig(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        var settings = root;
        foreach (var item in root.EnumerateObject())
        {
            if (!item.Name.Equals(nameof(AppOptions), StringComparison.OrdinalIgnoreCase))
                continue;
            settings = item.Value;
            break;
        }
        if (settings.ValueKind != JsonValueKind.Object) return null;
        HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);
        foreach (var item in settings.EnumerateObject())
            if (PersistedKeys.Contains(item.Name) && !keys.Add(item.Name)) return null;
        if (keys.Count == 0) return null;
        var options = settings.Deserialize<AppOptions>(JsonOptions);
        if (options?.IgnoreProfiles == null || options.IgnoreProfiles.Any(p => p?.PlayerId == null)
            || options.CustomFolders == null || options.Sc2Directories == null || options.IgnoreReplays == null
            || options.ReplayStartName == null) return null;
        // First-run defaults apply only when no configuration exists.
        if (!keys.Contains(nameof(AppOptions.UploadCredential))) options.UploadCredential = false;
        return options;
    }

    private static List<string> GetConfigFiles(string appFolder, IReadOnlyList<string> legacyFolders)
    {
        var folders = new[] { appFolder }
            .Concat(legacyFolders)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        return folders
            .Where(Directory.Exists)
            .SelectMany(GetConfigFilesInFolder)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IEnumerable<string> GetConfigFilesInFolder(string folder)
    {
        foreach (var fileName in new[] { "workerconfig3.json", "workerconfig2.json", DsstatsServicePaths.ConfigFileName })
        {
            var path = Path.Combine(folder, fileName);
            if (File.Exists(path))
            {
                yield return path;
            }
        }
    }

    private static async Task<DsstatsConfigCandidate?> TryReadConfig(string configFile, CancellationToken ct)
    {
        try
        {
            var json = await File.ReadAllTextAsync(configFile, ct);
            var options = ReadConfig(json);
            if (options is null)
            {
                return null;
            }

            // Older partial configs need a persistent identity even though regular scans no longer rewrite settings.
            string? upgraded = null;
            var root = JsonNode.Parse(json, new JsonNodeOptions { PropertyNameCaseInsensitive = true })!.AsObject();
            var settings = root[nameof(AppOptions)]?.AsObject() ?? root;
            if (!settings.Any(p => p.Key.Equals(nameof(AppOptions.AppGuid), StringComparison.OrdinalIgnoreCase)))
            {
                settings[nameof(AppOptions.AppGuid)] = options.AppGuid;
                upgraded = root.ToJsonString(JsonOptions);
            }
            return new(options, configFile, File.GetLastWriteTimeUtc(configFile), upgraded);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static int GetConfigFileRank(string path)
    {
        var fileName = Path.GetFileName(path);
        return fileName switch
        {
            "workerconfig3.json" => 3,
            "workerconfig2.json" => 2,
            DsstatsServicePaths.ConfigFileName => 1,
            _ => 0
        };
    }

    private sealed record DsstatsConfigCandidate(
        AppOptions Options,
        string Path,
        DateTime LastWriteTimeUtc,
        string? UpgradedJson);
}

internal sealed record DsstatsConfigLoadResult(
    AppOptions Options,
    string StableConfigPath,
    string? SourceConfigPath,
    bool CreatedDefault,
    int ParsedConfigCount);
