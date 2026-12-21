using dsstats.shared;

namespace dsstats.shared.Maui;

public sealed class MauiConfigDto
{
    public string Version { get; set; } = string.Empty;
    public int CPUCores { get; set; }
    public bool AutoDecode { get; set; }
    public bool CheckForUpdates { get; set; }
    public bool UploadCredential { get; set; }
    public string ReplayStartName { get; set; } = string.Empty;
    public string Culture { get; set; } = string.Empty;
    public DateTime UploadAskTime { get; set; }
    public string[] Sc2Directories { get; set; } = [];
    public string[] IgnoreReplays { get; set; } = [];
    public SessionWindowMode SessionWindowMode { get; set; } = SessionWindowMode.Time;
    public int SessionWindowHours { get; set; } = 6;
    public int SessionWindowReplayCount { get; set; } = 10;
    public GameMode SessionWindowGameMode { get; set; } = GameMode.None;
    public SessionRatingMode SessionRatingMode { get; set; }
    public bool SessionWindowInitialized { get; set; }
    public HashSet<ToonIdDto> RemovedProfiles { get; } = [];
    public List<Sc2ProfileDto> Sc2Profiles { get; set; } = new();
    public List<MauiReplayFolderDto> ManualReplayFolders { get; set; } = new();

    public SessionWindowSettings GetSessionSettings() => new SessionWindowSettings
    {
        Mode = SessionWindowMode,
        Hours = SessionWindowHours,
        ReplayCount = SessionWindowReplayCount,
        GameMode = SessionWindowGameMode,
        RatingMode = SessionRatingMode,
    }.Normalize();
}

public sealed class Sc2ProfileDto
{
    public string[] AdditionalFolders { get; set; } = [];
    public string Name { get; set; } = string.Empty;
    public string Folder { get; set; } = string.Empty;
    public IEnumerable<string> ReplayFolders() => AdditionalFolders.Prepend(Folder);
    public ToonIdDto ToonId { get; set; } = new();
    public bool Active { get; set; }
}

public sealed class MauiReplayFolderDto
{
    public int MauiReplayFolderId { get; set; }
    public string Folder { get; set; } = string.Empty;
    public bool Active { get; set; }
    public string? DetectedName { get; set; }
    public ToonIdDto? DetectedToonId { get; set; }
    public DateTime? DetectedAtUtc { get; set; }
    public int DetectedReplayCount { get; set; }
}
