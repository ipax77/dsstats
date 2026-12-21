using dsstats.shared;
using dsstats.shared.Maui;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace dsstats.db;

public sealed class MauiConfig
{
    public int MauiConfigId { get; set; }
    public Guid AppGuid { get; set; } = Guid.NewGuid();
    [MaxLength(10)]
    public string Version { get; set; } = string.Empty;
    public int CPUCores { get; set; } = 2;
    public bool AutoDecode { get; set; } = true;
    public bool CheckForUpdates { get; set; } = true;
    public bool UploadCredential { get; set; }
    public string ReplayStartName { get; set; } = "Direct Strike";
    public string Culture { get; set; } = "iv";
    [Precision(0)]
    public DateTime UploadAskTime { get; set; }
    public string[] Sc2Directories { get; set; } = [];
    public string[] IgnoreReplays { get; set; } = [];
    public SessionWindowMode SessionWindowMode { get; set; } = SessionWindowMode.Time;
    public int SessionWindowHours { get; set; } = 6;
    public int SessionWindowReplayCount { get; set; } = 10;
    public GameMode SessionWindowGameMode { get; set; } = GameMode.None;
    public SessionRatingMode SessionRatingMode { get; set; }
    public bool SessionWindowInitialized { get; set; }
    public ICollection<Sc2Profile> Sc2Profiles { get; set; } = [];
    public ICollection<MauiReplayFolder> ManualReplayFolders { get; set; } = [];

    public void SetSessionSettings(SessionWindowSettings settings)
    {
        SessionWindowMode = settings.Mode;
        SessionWindowHours = settings.Hours;
        SessionWindowReplayCount = settings.ReplayCount;
        SessionWindowGameMode = settings.GameMode;
        SessionRatingMode = settings.RatingMode;
    }
}

public sealed class Sc2Profile
{
    public int Sc2ProfileId { get; set; }
    public string[] AdditionalFolders { get; set; } = [];
    [MaxLength(30)]
    public string Name { get; set; } = string.Empty;
    [MaxLength(200)]
    public string Folder { get; set; } = string.Empty;
    public ToonId ToonId { get; set; } = null!;
    public bool Active { get; set; }
    public int MauiConfigId { get; set; }
    public MauiConfig? MauiConfig { get; set; }
}

public sealed class MauiReplayFolder
{
    public int MauiReplayFolderId { get; set; }
    [MaxLength(200)]
    public string Folder { get; set; } = string.Empty;
    public bool Active { get; set; } = true;
    [MaxLength(30)]
    public string? DetectedName { get; set; }
    public int? DetectedToonIdRegion { get; set; }
    public int? DetectedToonIdRealm { get; set; }
    public int? DetectedToonIdId { get; set; }
    [Precision(0)]
    public DateTime? DetectedAtUtc { get; set; }
    public int DetectedReplayCount { get; set; }
    public int MauiConfigId { get; set; }
    public MauiConfig? MauiConfig { get; set; }
}

public static class MauiConfigExtensions
{
    public static List<ToonIdDto> GetToonIdDtos(this MauiConfig config)
    {
        return config.Sc2Profiles
            .Where(p => p.Active && p.ToonId.Id > 0)
            .Select(p => new ToonIdDto
            {
                Region = p.ToonId.Region,
                Realm = p.ToonId.Realm,
                Id = p.ToonId.Id
            })
            .ToList();
    }

    public static MauiConfigDto ToDto(this MauiConfig entity) => new()
    {
        Version = entity.Version,
        CPUCores = entity.CPUCores,
        AutoDecode = entity.AutoDecode,
        CheckForUpdates = entity.CheckForUpdates,
        UploadCredential = entity.UploadCredential,
        ReplayStartName = entity.ReplayStartName,
        Culture = entity.Culture,
        UploadAskTime = entity.UploadAskTime,
        IgnoreReplays = entity.IgnoreReplays,
        Sc2Directories = entity.Sc2Directories,
        SessionWindowMode = entity.SessionWindowMode,
        SessionWindowHours = entity.SessionWindowHours,
        SessionWindowReplayCount = entity.SessionWindowReplayCount,
        SessionWindowGameMode = entity.SessionWindowGameMode,
        SessionRatingMode = entity.SessionRatingMode,
        SessionWindowInitialized = entity.SessionWindowInitialized,
        Sc2Profiles = entity.Sc2Profiles
            .Select(p => p.ToDto()).ToList(),
        ManualReplayFolders = entity.ManualReplayFolders
            .Select(p => p.ToDto()).ToList()
    };

    public static Sc2ProfileDto ToDto(this Sc2Profile entity) => new()
    {
        Name = entity.Name,
        AdditionalFolders = entity.AdditionalFolders,
        Folder = entity.Folder,
        Active = entity.Active,
        ToonId = new ToonIdDto
        {
            Region = entity.ToonId.Region,
            Realm = entity.ToonId.Realm,
            Id = entity.ToonId.Id
        }
    };

    public static MauiReplayFolderDto ToDto(this MauiReplayFolder entity) => new()
    {
        MauiReplayFolderId = entity.MauiReplayFolderId,
        Folder = entity.Folder,
        Active = entity.Active,
        DetectedName = entity.DetectedName,
        DetectedToonId = entity.DetectedToonIdId > 0
            ? new()
            {
                Region = entity.DetectedToonIdRegion.GetValueOrDefault(),
                Realm = entity.DetectedToonIdRealm.GetValueOrDefault(),
                Id = entity.DetectedToonIdId.GetValueOrDefault(),
            }
            : null,
        DetectedAtUtc = entity.DetectedAtUtc,
        DetectedReplayCount = entity.DetectedReplayCount,
    };
}

public static class MauiConfigPersistence
{
    public static string NormalizeFolderPath(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return string.Empty;
        }

        return Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(folder.Trim()));
    }

    public static string NormalizeReplayPath(string replayPath)
    {
        if (string.IsNullOrWhiteSpace(replayPath))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(replayPath.Trim());
        }
        catch (Exception)
        {
            return replayPath.Trim();
        }
    }

    public static void AddIgnoredReplays(MauiConfig entity, IEnumerable<string> paths)
    {
        entity.IgnoreReplays = entity.IgnoreReplays.Concat(paths)
            .Select(NormalizeReplayPath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static List<MauiReplayFolderAssignment> ApplyConfig(
        MauiConfig entity,
        MauiConfigDto dto,
        DsstatsContext context)
    {
        ApplyScalars(entity, dto);
        foreach (var old in entity.Sc2Profiles.ToList())
        {
            if (dto.RemovedProfiles.Contains(old.ToDto().ToonId))
                context.Sc2Profiles.Remove(old);
        }
        MergeProfiles(entity, dto.Sc2Profiles, updateActivation: true);
        return ApplyManualReplayFolders(entity, dto, context);
    }

    public static bool RefreshDiscoveredProfiles(
        MauiConfig entity,
        IEnumerable<Sc2Profile> discoveredProfiles,
        DsstatsContext context)
    {
        var migrated = MigrateInvalidProfilesToManualReplayFolders(entity, context);
        return MergeProfiles(entity, discoveredProfiles.Select(p => p.ToDto()), updateActivation: false) || migrated;
    }

    private static bool MergeProfiles(MauiConfig entity, IEnumerable<Sc2ProfileDto> incoming, bool updateActivation)
    {
        bool changed = false;
        var existing = BuildValidToonIdLookup(entity.Sc2Profiles);
        foreach (var dto in incoming)
        {
            if (!IsValidToonId(dto.ToonId)) continue;
            var id = new ToonIdKey(dto.ToonId.Region, dto.ToonId.Realm, dto.ToonId.Id);
            if (!existing.TryGetValue(id, out var profile))
            {
                profile = new Sc2Profile
                {
                    ToonId = new() { Region = id.Region, Realm = id.Realm, Id = id.Id },
                    Active = dto.Active
                };
                existing.Add(id, profile);
                entity.Sc2Profiles.Add(profile);
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(dto.Name))
                changed |= SetIfChanged(profile.Name, dto.Name, value => profile.Name = value);
            changed |= SetIfChanged(profile.Folder, dto.Folder, value => profile.Folder = value);
            if (!profile.AdditionalFolders.SequenceEqual(dto.AdditionalFolders, StringComparer.OrdinalIgnoreCase))
            {
                profile.AdditionalFolders = dto.AdditionalFolders;
                changed = true;
            }
            if (updateActivation)
                changed |= SetIfChanged(profile.Active, dto.Active, value => profile.Active = value);
        }
        // An unavailable profile is not evidence that the user removed it.
        return changed;
    }

    public static void RemoveSc2Directory(MauiConfigDto dto, string path)
    {
        var root = NormalizeFolderPath(path);
        bool Outside(string folder)
        {
            var normalized = NormalizeFolderPath(folder);
            return !normalized.Equals(root, StringComparison.OrdinalIgnoreCase)
                && !MauiManualReplayFolderDetection.IsPathInFolder(normalized, root);
        }

        dto.Sc2Directories = dto.Sc2Directories.Where(p =>
            !NormalizeFolderPath(p).Equals(root, StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var profile in dto.Sc2Profiles.ToArray())
        {
            var remaining = profile.ReplayFolders().Where(Outside).ToArray();
            if (remaining.Length == 0)
            {
                dto.Sc2Profiles.Remove(profile);
                dto.RemovedProfiles.Add(profile.ToonId);
                continue;
            }
            profile.Folder = remaining[0];
            profile.AdditionalFolders = remaining[1..];
        }
    }

    public static void RefreshDiscoveredProfileDtos(
        MauiConfigDto dto, IEnumerable<Sc2Profile> discoveredProfiles)
    {
        var existing = dto.Sc2Profiles.DistinctBy(p => p.ToonId).ToDictionary(p => p.ToonId);
        foreach (var profile in discoveredProfiles)
        {
            if (!IsValidToonId(profile.ToonId)) continue;
            var updated = profile.ToDto();
            if (existing.TryGetValue(updated.ToonId, out var old))
            {
                updated.Active = old.Active;
                if (string.IsNullOrWhiteSpace(updated.Name)) updated.Name = old.Name;
            }
            dto.RemovedProfiles.Remove(updated.ToonId);
            existing[updated.ToonId] = updated;
        }
        dto.Sc2Profiles = existing.Values.ToList();
    }

    public static void SyncGeneratedManualReplayFolderIds(IEnumerable<MauiReplayFolderAssignment> assignments)
    {
        foreach (var assignment in assignments)
        {
            assignment.Dto.MauiReplayFolderId = assignment.Entity.MauiReplayFolderId;
        }
    }

    private static void ApplyScalars(MauiConfig entity, MauiConfigDto dto)
    {
        _ = SetIfChanged(entity.Version, dto.Version, value => entity.Version = value);
        _ = SetIfChanged(entity.CPUCores, dto.CPUCores, value => entity.CPUCores = value);
        _ = SetIfChanged(entity.AutoDecode, dto.AutoDecode, value => entity.AutoDecode = value);
        _ = SetIfChanged(entity.CheckForUpdates, dto.CheckForUpdates, value => entity.CheckForUpdates = value);
        _ = SetIfChanged(entity.UploadCredential, dto.UploadCredential, value => entity.UploadCredential = value);
        _ = SetIfChanged(entity.ReplayStartName, dto.ReplayStartName, value => entity.ReplayStartName = value);
        _ = SetIfChanged(entity.Culture, dto.Culture, value => entity.Culture = value);
        _ = SetIfChanged(entity.UploadAskTime, dto.UploadAskTime, value => entity.UploadAskTime = value);

        entity.Sc2Directories = dto.Sc2Directories.Select(NormalizeFolderPath)
            .Where(p => p.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        dto.Sc2Directories = entity.Sc2Directories;
        var ignoreReplays = dto.IgnoreReplays
            .Select(NormalizeReplayPath)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (!entity.IgnoreReplays.SequenceEqual(ignoreReplays, StringComparer.OrdinalIgnoreCase))
        {
            entity.IgnoreReplays = ignoreReplays;
        }
        dto.IgnoreReplays = ignoreReplays;

        entity.SetSessionSettings(dto.GetSessionSettings());
        _ = SetIfChanged(entity.SessionWindowInitialized, dto.SessionWindowInitialized, value => entity.SessionWindowInitialized = value);
    }

    private static List<MauiReplayFolderAssignment> ApplyManualReplayFolders(
        MauiConfig entity,
        MauiConfigDto dto,
        DsstatsContext context)
    {
        var assignments = new List<MauiReplayFolderAssignment>();
        var existingFolders = entity.ManualReplayFolders.ToList();
        var existingById = existingFolders
            .Where(folder => folder.MauiReplayFolderId > 0)
            .ToDictionary(folder => folder.MauiReplayFolderId);
        var existingByPath = existingFolders
            .GroupBy(folder => NormalizeFolderPath(folder.Folder), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        HashSet<MauiReplayFolder> matchedFolders = [];
        HashSet<string> matchedPaths = new(StringComparer.OrdinalIgnoreCase);

        foreach (var dtoFolder in dto.ManualReplayFolders)
        {
            var normalizedFolder = NormalizeFolderPath(dtoFolder.Folder);
            if (string.IsNullOrWhiteSpace(normalizedFolder) || !matchedPaths.Add(normalizedFolder))
            {
                continue;
            }

            if (dtoFolder.MauiReplayFolderId > 0 &&
                existingById.TryGetValue(dtoFolder.MauiReplayFolderId, out var folder) &&
                matchedFolders.Add(folder))
            {
                ApplyManualReplayFolder(folder, dtoFolder);
                assignments.Add(new(dtoFolder, folder));
                continue;
            }

            if (existingByPath.TryGetValue(normalizedFolder, out folder) &&
                matchedFolders.Add(folder))
            {
                ApplyManualReplayFolder(folder, dtoFolder);
                assignments.Add(new(dtoFolder, folder));
                continue;
            }

            folder = new MauiReplayFolder();
            ApplyManualReplayFolder(folder, dtoFolder);
            entity.ManualReplayFolders.Add(folder);
            matchedFolders.Add(folder);
            assignments.Add(new(dtoFolder, folder));
        }

        foreach (var existingFolder in existingFolders)
        {
            if (!matchedFolders.Contains(existingFolder))
            {
                context.Set<MauiReplayFolder>().Remove(existingFolder);
            }
        }

        return assignments;
    }

    private static bool MigrateInvalidProfilesToManualReplayFolders(
        MauiConfig entity,
        DsstatsContext context)
    {
        var changed = false;
        HashSet<string> manualFolders = entity.ManualReplayFolders
            .Select(folder => NormalizeFolderPath(folder.Folder))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var profile in entity.Sc2Profiles.ToList())
        {
            if (IsValidToonId(profile.ToonId))
            {
                continue;
            }

            var normalizedFolder = NormalizeFolderPath(profile.Folder);
            if (!string.IsNullOrWhiteSpace(normalizedFolder) && manualFolders.Add(normalizedFolder))
            {
                entity.ManualReplayFolders.Add(new()
                {
                    Folder = normalizedFolder,
                    Active = profile.Active,
                });
            }

            context.Sc2Profiles.Remove(profile);
            changed = true;
        }

        return changed;
    }

    private static Dictionary<ToonIdKey, Sc2Profile> BuildValidToonIdLookup(IEnumerable<Sc2Profile> profiles)
    {
        Dictionary<ToonIdKey, Sc2Profile> profilesByToonId = [];
        foreach (var profile in profiles)
        {
            if (!IsValidToonId(profile.ToonId))
            {
                continue;
            }

            profilesByToonId.TryAdd(new(profile.ToonId.Region, profile.ToonId.Realm, profile.ToonId.Id), profile);
        }

        return profilesByToonId;
    }

    private static void ApplyManualReplayFolder(MauiReplayFolder entity, MauiReplayFolderDto dto)
    {
        var normalizedFolder = NormalizeFolderPath(dto.Folder);
        var folderChanged = !string.Equals(entity.Folder, normalizedFolder, StringComparison.OrdinalIgnoreCase);
        _ = SetIfChanged(entity.Folder, normalizedFolder, value => entity.Folder = value);
        dto.Folder = normalizedFolder;
        _ = SetIfChanged(entity.Active, dto.Active, value => entity.Active = value);

        if (folderChanged)
        {
            ClearDetectedProfile(entity);
            dto.DetectedName = null;
            dto.DetectedToonId = null;
            dto.DetectedAtUtc = null;
            dto.DetectedReplayCount = 0;
        }
    }

    public static bool SetDetectedProfile(
        MauiReplayFolder entity,
        string name,
        ToonIdDto toonId,
        DateTime detectedAtUtc,
        int replayCount)
    {
        var changed = false;
        changed |= SetIfChanged(entity.DetectedName, name, value => entity.DetectedName = value);
        changed |= SetIfChanged(entity.DetectedToonIdRegion, toonId.Region, value => entity.DetectedToonIdRegion = value);
        changed |= SetIfChanged(entity.DetectedToonIdRealm, toonId.Realm, value => entity.DetectedToonIdRealm = value);
        changed |= SetIfChanged(entity.DetectedToonIdId, toonId.Id, value => entity.DetectedToonIdId = value);
        changed |= SetIfChanged(entity.DetectedAtUtc, detectedAtUtc, value => entity.DetectedAtUtc = value);
        changed |= SetIfChanged(entity.DetectedReplayCount, replayCount, value => entity.DetectedReplayCount = value);
        return changed;
    }

    private static void ClearDetectedProfile(MauiReplayFolder entity)
    {
        entity.DetectedName = null;
        entity.DetectedToonIdRegion = null;
        entity.DetectedToonIdRealm = null;
        entity.DetectedToonIdId = null;
        entity.DetectedAtUtc = null;
        entity.DetectedReplayCount = 0;
    }

    private static bool IsValidToonId(ToonId toonId)
        => toonId.Id > 0;

    private static bool IsValidToonId(ToonIdDto toonId)
        => toonId.Id > 0;

    private static bool SetIfChanged<T>(T currentValue, T newValue, Action<T> setValue)
    {
        if (EqualityComparer<T>.Default.Equals(currentValue, newValue))
        {
            return false;
        }

        setValue(newValue);
        return true;
    }

    private readonly record struct ToonIdKey(int Region, int Realm, int Id);
}

public readonly record struct MauiReplayFolderAssignment(
    MauiReplayFolderDto Dto,
    MauiReplayFolder Entity);

public static class MauiDuplicateReplayPathDetector
{
    public static string[] GetDuplicateReplayPaths(
        IReadOnlyCollection<ReplayImportDto> imports,
        IReadOnlySet<string> existingReplayHashes,
        IEnumerable<string> ignoreReplays)
    {
        if (imports.Count == 0)
        {
            return [];
        }

        HashSet<string> ignoredPaths = ignoreReplays
            .Select(MauiConfigPersistence.NormalizeReplayPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> importedReplayHashes = existingReplayHashes
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> duplicatePaths = new(StringComparer.OrdinalIgnoreCase);
        List<ReplayImportCandidate> candidates = new(imports.Count);

        var index = 0;
        foreach (var import in imports)
        {
            var path = MauiConfigPersistence.NormalizeReplayPath(import.Replay.FileName);
            if (string.IsNullOrWhiteSpace(path) || ignoredPaths.Contains(path))
            {
                index++;
                continue;
            }

            var replayHash = import.Replay.ComputeHash();
            candidates.Add(new(replayHash, path, import.Replay.Duration, index++));
        }

        foreach (var candidate in candidates)
        {
            if (importedReplayHashes.Contains(candidate.ReplayHash))
            {
                duplicatePaths.Add(candidate.Path);
            }
        }

        foreach (var group in candidates
            .Where(candidate => !importedReplayHashes.Contains(candidate.ReplayHash))
            .GroupBy(candidate => candidate.ReplayHash, StringComparer.OrdinalIgnoreCase))
        {
            var keeper = group
                .OrderByDescending(candidate => candidate.Duration)
                .ThenBy(candidate => candidate.Index)
                .First();

            foreach (var duplicate in group.Where(candidate => candidate.Index != keeper.Index))
            {
                duplicatePaths.Add(duplicate.Path);
            }
        }

        return duplicatePaths
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private sealed record ReplayImportCandidate(
        string ReplayHash,
        string Path,
        int Duration,
        int Index);
}
