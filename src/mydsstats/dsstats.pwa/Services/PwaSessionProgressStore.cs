using dsstats.indexedDb.Services;
using dsstats.shared;
using dsstats.shared.Interfaces;

namespace dsstats.pwa.Services;

public class PwaSessionProgressStore(IndexedDbService dbService) : ISessionProgressStore
{
    private const int ProfileDetectionReplayLimit = 10;

    public async Task<List<TrackedProfileDto>> GetTrackedProfilesAsync()
        => await dbService.GetTrackedProfiles();

    public async Task SaveTrackedProfilesAsync(List<TrackedProfileDto> profiles)
    {
        foreach (var profile in profiles)
        {
            profile.Name = profile.Name.Trim();
        }

        await dbService.SaveTrackedProfiles(profiles);
    }

    public async Task<List<ProfileCandidateDto>> GetProfileCandidatesAsync(int replayLimit = ProfileDetectionReplayLimit)
        => await dbService.DetectTrackedProfileCandidates(replayLimit);

    public async Task EnsureDefaultTrackedProfileAsync()
    {
        var profiles = await GetTrackedProfilesAsync();
        if (profiles.Count > 0)
        {
            return;
        }

        var candidates = await GetProfileCandidatesAsync();
        var candidate = candidates.FirstOrDefault();
        if (candidate is null)
        {
            return;
        }

        await SaveTrackedProfilesAsync([
            new TrackedProfileDto
            {
                Active = true,
                AutoDetected = true,
                Name = candidate.Name,
                ToonId = candidate.ToonId with { },
            }
        ]);
    }

    public async Task<SessionWindowSettings> GetSettingsAsync()
        => (await dbService.GetSessionWindowSettings() ?? new SessionWindowSettings()).Normalize();

    public Task SaveSettingsAsync(SessionWindowSettings settings)
        => dbService.SaveSessionWindowSettings(settings.Normalize());

    public async Task<List<SessionProfile>> GetActiveProfilesAsync(CancellationToken token)
    {
        await EnsureDefaultTrackedProfileAsync();
        token.ThrowIfCancellationRequested();
        return (await GetTrackedProfilesAsync())
            .Where(p => p.Active && p.ToonId.Id > 0)
            .Select(p => new SessionProfile(p.Name, p.ToonId))
            .DistinctBy(p => p.ToonId)
            .ToList();
    }

    public Task<List<string>> GetReplayHashesAsync(SessionWindowSettings settings, CancellationToken token)
        => settings.Mode == SessionWindowMode.Time
            ? dbService.GetReplayHashesSince(DateTime.UtcNow.AddHours(-settings.Hours))
            : dbService.GetRecentReplayHashes(settings.ReplayCount);
}
