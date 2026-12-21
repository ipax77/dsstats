using dsstats.decode.Discovery;
using dsstats.shared;
using dsstats.shared.Maui;

namespace dsstats.maui.Services;

internal static class MauiReplayDiscovery
{
    internal static ReplayFileDiscovery CreateScanner(this MauiConfigDto config)
    {
        var inactive = config.Sc2Profiles.Where(p => !p.Active);
        return new(config.Sc2Profiles.Where(p => p.Active).SelectMany(p => p.ReplayFolders())
                .Concat(config.ManualReplayFolders.Where(f => f.Active).Select(f => f.Folder)),
            config.ReplayStartName, config.IgnoreReplays, inactive.SelectMany(p => p.ReplayFolders())
                .Concat(config.ManualReplayFolders.Where(f => !f.Active).Select(f => f.Folder)),
            inactive.Select(p => new ToonIdRec(p.ToonId.Region, p.ToonId.Realm, p.ToonId.Id)));
    }
}

// All entry points share the same gate. Recheck the latest configuration and
// imported paths after waiting for any manual import or earlier file event.
internal sealed class MauiReplayMonitor(
    SemaphoreSlim gate,
    Func<Task<MauiConfigDto>> getConfig,
    Func<IReadOnlyCollection<string>, CancellationToken, Task<HashSet<string>>> getExisting,
    Func<List<string>, Task> import)
{
    internal Task OnFileAsync(string path, CancellationToken token) => RunAsync(path, null, token);

    internal Task RecoverAsync(IReadOnlySet<string> folders, CancellationToken token)
        => RunAsync(null, folders, token);

    private async Task RunAsync(string? path, IReadOnlySet<string>? recovered, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var config = await getConfig().ConfigureAwait(false);
            if (!config.AutoDecode) return;
            var scanner = config.CreateScanner();
            List<string> pending;
            if (path != null)
            {
                if (!scanner.Includes(path) || (await getExisting([path], token)).Contains(path)) return;
                pending = [path];
            }
            else
            {
                var scan = await scanner.ScanAsync(null, getExisting, token, recovered).ConfigureAwait(false);
                pending = scan.ReplayPaths.ToList();
            }
            token.ThrowIfCancellationRequested();
            if (pending.Count > 0) await import(pending).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
}
