using dsstats.decode.Discovery;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace dsstats.maui.Services;

internal sealed class WatchService : IDisposable
{
    private readonly ReplayFileDiscovery scanner;
    private readonly Func<string, CancellationToken, Task> onReplay;
    private readonly Func<IReadOnlySet<string>, CancellationToken, Task> recover;
    private readonly HashSet<string> unavailable = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FileSystemWatcher> watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource stop = new();
    private readonly CancellationToken token;
    private readonly Timer retry;
    private readonly IGrouping<string, string>[] roots;

    internal WatchService(ReplayFileDiscovery scanner, Func<string, CancellationToken, Task> onReplay,
        Func<IReadOnlySet<string>, CancellationToken, Task> recover, TimeSpan? retryInterval = null)
    {
        this.scanner = scanner;
        this.onReplay = onReplay;
        this.recover = recover;
        token = stop.Token;
        roots = scanner.Folders.GroupBy(WatchRoot, StringComparer.OrdinalIgnoreCase).ToArray();
        var period = retryInterval ?? TimeSpan.FromMinutes(1);
        retry = new Timer(_ => EnsureWatchers(true), null, period, period);
        EnsureWatchers(false);
    }

    internal static string WatchRoot(string path)
    {
        var folder = new DirectoryInfo(path);
        var profile = folder.Parent?.Parent;
        var accounts = profile?.Parent?.Parent;
        return accounts?.Name.Equals("Accounts", StringComparison.OrdinalIgnoreCase) == true
            && Sc2ProfileDiscovery.ParseToonId(profile!.Name) != null ? accounts.FullName : path;
    }

    private void EnsureWatchers(bool recovering)
    {
        HashSet<string> restored = new(StringComparer.OrdinalIgnoreCase);
        lock (watchers)
        {
            if (token.IsCancellationRequested) return;
            foreach (var group in roots)
            {
                var root = group.Key;
                // A grouped Accounts watcher can stay alive while a single profile goes offline.
                foreach (var folder in group)
                {
                    if (!Directory.Exists(folder)) unavailable.Add(folder);
                    else if (unavailable.Remove(folder) && recovering) restored.Add(folder);
                }
                if (watchers.ContainsKey(root)) continue;
                if (!Directory.Exists(root)) continue;
                FileSystemWatcher? watcher = null;
                try
                {
                    watcher = new(root, "*.SC2Replay")
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName
                    };
                    watcher.Created += OnFile;
                    watcher.Renamed += OnFile;
                    watcher.Error += OnError;
                    watcher.EnableRaisingEvents = true;
                    watchers.Add(root, watcher);
                    if (recovering) restored.UnionWith(group.Where(f => !unavailable.Contains(f)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    watcher?.Dispose();
                    Debug.WriteLine(ex);
                }
            }
        }
        if (restored.Count > 0) _ = RecoverAsync(restored);
    }

    private async Task RecoverAsync(HashSet<string> folders)
    {
        try { await recover(folders, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            lock (watchers) unavailable.UnionWith(folders);
        }
    }

    private void OnError(object sender, ErrorEventArgs args)
    {
        if (sender is not FileSystemWatcher watcher) return;
        lock (watchers)
        {
            if (!watchers.TryGetValue(watcher.Path, out var current) || !ReferenceEquals(watcher, current)) return;
            watchers.Remove(watcher.Path);
            watcher.Dispose();
        }
        // The retry timer reattaches the watcher before scanning for missed events.
    }

    private void OnFile(object sender, FileSystemEventArgs args)
    {
        var path = args.FullPath;
        if (token.IsCancellationRequested || !scanner.Includes(path) || !pending.TryAdd(path, 0)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                for (int attempt = 0; attempt < 30; attempt++)
                {
                    await Task.Delay(250, token);
                    if (!IsReady(path)) continue;
                    await onReplay(path, token);
                    return;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { Debug.WriteLine(ex); }
            finally { pending.TryRemove(path, out _); }
        });
    }

    private static bool IsReady(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || ReplayFileDiscovery.IsOffline(file.Attributes) || file.LinkTarget != null) return false;
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            return stream.Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Dispose()
    {
        lock (watchers)
        {
            if (token.IsCancellationRequested) return;
            retry.Dispose();
            stop.Cancel();
            foreach (var watcher in watchers.Values) watcher.Dispose();
            watchers.Clear();
            stop.Dispose();
        }
    }
}
