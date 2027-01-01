namespace dsstats.shared.Interfaces;

public interface ISessionProgressStore
{
    Task<SessionWindowSettings> GetSettingsAsync();
    Task SaveSettingsAsync(SessionWindowSettings settings);
    Task<List<SessionProfile>> GetActiveProfilesAsync(CancellationToken token);
    // Newest first, so the first rating for each profile is its latest.
    Task<List<SessionReplaySummary>> GetSessionReplaysAsync(SessionWindowSettings settings, CancellationToken token);
}
