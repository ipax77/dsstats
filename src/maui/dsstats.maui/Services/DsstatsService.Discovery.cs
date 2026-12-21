using dsstats.decode.Discovery;
using dsstats.db;
using dsstats.maui.Services.Models;
using dsstats.shared.Maui;
using Microsoft.EntityFrameworkCore;

namespace dsstats.maui.Services;

public sealed partial class DsstatsService
{
    private WatchService? WatchService;
    public IReadOnlyList<DiscoveryIssue> ReplayScanIssues { get; private set; } = [];

    public Task<DecodeStatus> GetDecodeStatus(CancellationToken token = default, bool dry = false)
        => Task.Run(async () =>
        {
            var config = await GetConfigDto().ConfigureAwait(false);
            var count = await GetExistingReplayCountAsync(token).ConfigureAwait(false);
            var result = await config.CreateScanner().ScanAsync(dry ? 0 : null, GetExistingReplayPathsAsync, token)
                .ConfigureAwait(false);
            ReplayScanIssues = result.Issues;
            return new DecodeStatus(count, result.PendingCount, result.ReplayPaths.ToList());
        }, token);

    private async Task ImportDetectedAsync(List<string> paths)
    {
        using var scope = scopeFactory.CreateScope();
        var state = scope.ServiceProvider.GetRequiredService<ImportState>();
        await RunImportAsync(state, new DecodeStatus(0, paths.Count, paths));
    }

    // Called under configSemaphore, only for committed settings. Watcher setup can
    // touch redirected directories, so keep it off the Settings render thread.
    private async Task ConfigureWatchingAsync(MauiConfigDto config)
    {
        var previous = WatchService;
        WatchService = null;
        WatchService = await Task.Run(() =>
        {
            previous?.Dispose();
            if (!config.AutoDecode) return null;
            var monitor = new MauiReplayMonitor(_runGate, GetConfigDto, GetExistingReplayPathsAsync, ImportDetectedAsync);
            return new WatchService(config.CreateScanner(), monitor.OnFileAsync, monitor.RecoverAsync);
        }).ConfigureAwait(false);
    }

    private async Task<int> GetExistingReplayCountAsync(
        CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DsstatsContext>();

        return await context.Replays
            .AsNoTracking()
            .Where(x => x.FileName != null)
            .CountAsync(ct)
            .ConfigureAwait(false);
    }

    private async Task<HashSet<string>> GetExistingReplayPathsAsync(
        IReadOnlyCollection<string> replayPaths,
        CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DsstatsContext>();
        return await context.GetExistingReplayPathsAsync(replayPaths, ct).ConfigureAwait(false);
    }
}
