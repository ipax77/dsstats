using dsstats.indexedDb.Services;
using dsstats.shared;
using dsstats.shared.Interfaces;

namespace dsstats.pwa.Services;

public class PwaSessionProgressStore(IndexedDbService dbService) : ISessionProgressStore
{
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

    public Task<ProfileDetectionDto> RefreshTrackedProfilesAsync()
        => dbService.RefreshTrackedProfiles();

    public async Task<SessionWindowSettings> GetSettingsAsync()
        => (await dbService.GetSessionWindowSettings() ?? new SessionWindowSettings()).Normalize();

    public Task SaveSettingsAsync(SessionWindowSettings settings)
        => dbService.SaveSessionWindowSettings(settings.Normalize());

    public async Task<List<SessionProfile>> GetActiveProfilesAsync(CancellationToken token)
    {
        var detection = await dbService.RefreshTrackedProfiles(skipTrackedRegions: true, token);
        token.ThrowIfCancellationRequested();
        return detection.Profiles
            .Where(p => p.Active && p.ToonId.Id > 0)
            .Select(p => new SessionProfile(p.Name, p.ToonId))
            .DistinctBy(p => p.ToonId)
            .ToList();
    }

    public Task<List<SessionReplaySummary>> GetSessionReplaysAsync(SessionWindowSettings settings, CancellationToken token)
        => dbService.GetSessionReplaysAsync(settings, token);
}
