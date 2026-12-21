using dsstats.shared;

namespace dsstats.decode.Discovery;

public sealed record ReplayDiscoveryResult(IReadOnlyList<string> ReplayPaths, int ReplayFolderCount,
    int ScannedReplayCount, int IgnoredReplayCount, int ExistingReplayCount, int PendingCount,
    IReadOnlyList<DiscoveryIssue> Issues);

public sealed class ReplayFileDiscovery
{
    private readonly HashSet<string> roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> excludedFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<ToonIdRec> excludedIds;
    private readonly HashSet<string> ignoredFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly string prefix;

    public ReplayFileDiscovery(IEnumerable<string> folders, string replayStartName,
        IEnumerable<string> ignoreReplays, IEnumerable<string> inactiveFolders, IEnumerable<ToonIdRec> inactiveIds)
    {
        prefix = replayStartName;
        excludedIds = inactiveIds.ToHashSet();
        foreach (var path in inactiveFolders)
            if (Normalize(path) is { } folder) excludedFolders.Add(folder);
        foreach (var path in ignoreReplays)
            if (!string.IsNullOrWhiteSpace(path)) ignoredFiles.Add(Normalize(path) ?? path.Trim());
        foreach (var path in folders)
            if (Normalize(path) is { } folder && !IsExcluded(folder)) roots.Add(folder);
    }

    public IReadOnlyCollection<string> Folders => roots;
    public IReadOnlySet<ToonIdRec> ExcludedIds => excludedIds;

    // Previously imported replays may come from an archive or use an older filename
    // prefix. Apply exclusions independently of the current discovery roots.
    public bool IsReplayExcluded(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var file = Normalize(path) ?? path.Trim();
        return ignoredFiles.Contains(file) || (Path.GetDirectoryName(file) is { } folder && IsExcluded(folder));
    }

    internal static bool IsPathError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or System.Security.SecurityException;

    public static string? Normalize(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path.Trim())) return null;
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
        }
        catch (Exception ex) when (IsPathError(ex)) { return null; }
    }

    public static bool IsOffline(FileAttributes attributes)
    {
        const FileAttributes recallOnDataAccess = (FileAttributes)0x00400000;
        return (attributes & (FileAttributes.Offline | recallOnDataAccess)) != 0;
    }

    private bool IsExcluded(string folder)
    {
        if (excludedFolders.Count == 0 && excludedIds.Count == 0) return false;
        for (string? path = folder; path != null; path = Path.GetDirectoryName(path))
            if (excludedFolders.Contains(path) ||
                (Sc2ProfileDiscovery.ParseToonId(Path.GetFileName(path)) is { } id && excludedIds.Contains(id)))
                return true;
        return false;
    }

    private bool Matches(string name) =>
        name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(".SC2Replay", StringComparison.OrdinalIgnoreCase);

    public bool Includes(string path)
    {
        if (Normalize(path) is not { } file || !Matches(Path.GetFileName(file)) || ignoredFiles.Contains(file))
            return false;
        var folder = Path.GetDirectoryName(file);
        if (folder == null || IsExcluded(folder)) return false;
        for (; folder != null; folder = Path.GetDirectoryName(folder))
            if (roots.Contains(folder)) return true;
        return false;
    }

    // A null limit collects all pending files. Zero counts without retaining them.
    public async Task<ReplayDiscoveryResult> ScanAsync(int? limit,
        Func<IReadOnlyCollection<string>, CancellationToken, Task<HashSet<string>>> getExisting,
        CancellationToken token, IReadOnlySet<string>? onlyFolders = null)
    {
        token.ThrowIfCancellationRequested();
        List<DiscoveryIssue> issues = [];
        HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase);
        var selected = new PriorityQueue<string, DateTime>();
        List<(string Path, DateTime Created)> batch = new(250);
        int scanned = 0, ignored = 0, existing = 0, pending = 0;

        async Task Flush()
        {
            var known = await getExisting(batch.Select(x => x.Path).ToArray(), token).ConfigureAwait(false);
            foreach (var item in batch)
            {
                if (known.Contains(item.Path))
                {
                    existing++;
                    continue;
                }
                pending++;
                if (limit == 0) continue;
                if (selected.Count == limit)
                    selected.EnqueueDequeue(item.Path, item.Created);
                else
                    selected.Enqueue(item.Path, item.Created);
            }
            batch.Clear();
        }

        var stack = new Stack<string>(onlyFolders == null ? roots : roots.Where(onlyFolders.Contains));
        while (stack.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            if (!visited.Add(folder) || IsExcluded(folder)) continue;
            int offline = 0;
            foreach (var item in Entries(folder, issues))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (item is DirectoryInfo)
                    {
                        if (!IsLink(item)) stack.Push(item.FullName);
                        continue;
                    }
                    if (!Matches(item.Name)) continue;
                    scanned++;
                    if (IsOffline(item.Attributes))
                    {
                        offline++;
                        ignored++;
                        continue;
                    }
                    if (ignoredFiles.Contains(item.FullName) || IsLink(item))
                    {
                        ignored++;
                        continue;
                    }
                    batch.Add((item.FullName, item.CreationTimeUtc));
                }
                catch (Exception ex) when (IsPathError(ex)) { issues.Add(new(item.FullName, ex.Message)); }
                if (batch.Count == 250) await Flush().ConfigureAwait(false);
            }
            if (offline > 0) issues.Add(new(folder, $"Skipped {offline} online-only replay(s)"));
        }
        if (batch.Count > 0) await Flush().ConfigureAwait(false);
        var paths = selected.UnorderedItems.OrderByDescending(x => x.Priority).Select(x => x.Element).ToList();
        return new(paths, roots.Count, scanned, ignored, existing, pending, issues);
    }

    // Cloud placeholders can be reparse points without being symbolic links or junctions.
    private static bool IsLink(FileSystemInfo item) =>
        (item.Attributes & FileAttributes.ReparsePoint) != 0 && item.LinkTarget != null;

    private static IEnumerable<FileSystemInfo> Entries(string folder, List<DiscoveryIssue> issues)
    {
        IEnumerator<FileSystemInfo> entries;
        try
        {
            var directory = new DirectoryInfo(folder);
            if (directory.Exists && directory.Attributes.HasFlag(FileAttributes.Offline))
            {
                issues.Add(new(folder, "Folder is online-only"));
                yield break;
            }
            entries = directory.EnumerateFileSystemInfos().GetEnumerator();
        }
        catch (Exception ex) when (IsPathError(ex))
        {
            issues.Add(new(folder, ex.Message));
            yield break;
        }
        using (entries)
        {
            while (true)
            {
                try { if (!entries.MoveNext()) yield break; }
                catch (Exception ex) when (IsPathError(ex))
                {
                    issues.Add(new(folder, ex.Message));
                    yield break;
                }
                yield return entries.Current;
            }
        }
    }
}
