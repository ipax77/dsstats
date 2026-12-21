using dsstats.shared;
using System.Text.RegularExpressions;

namespace dsstats.decode.Discovery;

public sealed record Sc2ProfileCandidate(ToonIdRec ToonId, string? Name, string ReplayFolder);
public sealed record DiscoveryIssue(string Path, string Reason);
public sealed record Sc2DiscoveryResult(IReadOnlyList<Sc2ProfileCandidate> Profiles,
    IReadOnlyList<string> SearchedDirectories, IReadOnlyList<DiscoveryIssue> Issues);

public static partial class Sc2ProfileDiscovery
{
    public static IEnumerable<string> UserDirectories(string? documents, string? profile, params string?[] oneDriveRoots)
    {
        if (!string.IsNullOrWhiteSpace(documents) && Path.IsPathFullyQualified(documents))
            yield return Path.Combine(documents, "StarCraft II");

        foreach (var root in oneDriveRoots.Prepend(profile))
            if (!string.IsNullOrWhiteSpace(root) && Path.IsPathFullyQualified(root))
                yield return Path.Combine(root, "Documents", "StarCraft II");
    }

    public static Task<IReadOnlySet<string>> CheckAvailabilityAsync(IEnumerable<string> paths, CancellationToken token)
    {
        var snapshot = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return Task.Run<IReadOnlySet<string>>(() =>
        {
            HashSet<string> available = new(StringComparer.OrdinalIgnoreCase);
            foreach (var path in snapshot)
            {
                token.ThrowIfCancellationRequested();
                if (Directory.Exists(path)) available.Add(path);
            }
            return available;
        }, token);
    }

    public static async Task<Sc2DiscoveryResult> DiscoverAsync(IEnumerable<string> directories,
        CancellationToken token = default, bool allowExternalShortcuts = false)
        => await Task.Run(() => Discover(directories, token, allowExternalShortcuts), token).ConfigureAwait(false);

    private static Sc2DiscoveryResult Discover(IEnumerable<string> directories, CancellationToken token, bool allowExternalShortcuts)
    {
        List<DiscoveryIssue> issues = [];
        HashSet<(string Path, bool Follow)> linkRoots = [];
        HashSet<string> searched = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, ToonIdRec> folders = new(StringComparer.OrdinalIgnoreCase);
        List<(string Target, ToonIdRec Id, string Name, DateTime Modified)> links = [];

        void Inspect(string path, Action action)
        {
            token.ThrowIfCancellationRequested();
            try { action(); }
            catch (Exception ex) when (ReplayFileDiscovery.IsPathError(ex))
            {
                issues.Add(new(path, ex.Message));
            }
        }

        void AddProfile(string path)
        {
            if (ParseToonId(Path.GetFileName(path)) is not { } id) return;
            var replayFolder = Path.Combine(path, "Replays", "Multiplayer");
            if (Directory.Exists(replayFolder))
                folders.TryAdd(replayFolder, id);
        }

        void ScanAccount(string account)
        {
            foreach (var profile in Directory.GetDirectories(account))
                Inspect(profile, () => AddProfile(profile));
        }

        void ScanRoot(string root)
        {
            var directory = new DirectoryInfo(root);
            if (!directory.Exists)
            {
                issues.Add(new(root, "Directory unavailable"));
                return;
            }
            if (directory.Name.Equals("Multiplayer", StringComparison.OrdinalIgnoreCase))
                directory = directory.Parent!;
            if (directory.Name.Equals("Replays", StringComparison.OrdinalIgnoreCase))
                directory = directory.Parent!;
            if (ParseToonId(directory.Name) != null)
            {
                AddProfile(directory.FullName);
                if (directory.Parent?.Parent is { } parent && parent.Name.Equals("Accounts", StringComparison.OrdinalIgnoreCase))
                    ReadShortcuts(parent.Parent, false);
                return;
            }
            if (directory.Parent?.Name.Equals("Accounts", StringComparison.OrdinalIgnoreCase) == true)
            {
                ScanAccount(directory.FullName);
                ReadShortcuts(directory.Parent.Parent, false);
                return;
            }

            bool isAccounts = directory.Name.Equals("Accounts", StringComparison.OrdinalIgnoreCase);
            var accounts = isAccounts ? directory.FullName : Path.Combine(root, "Accounts");
            if (Directory.Exists(accounts))
            {
                foreach (var account in Directory.GetDirectories(accounts))
                    Inspect(account, () => ScanAccount(account));
            }
            ReadShortcuts(isAccounts ? directory.Parent : directory, allowExternalShortcuts && !isAccounts);
        }

        void ReadShortcuts(DirectoryInfo? directory, bool followTargets)
        {
            if (directory == null || !linkRoots.Add((directory.FullName, followTargets))) return;
            var root = directory.FullName;
            foreach (var file in Directory.GetFiles(root, "*.lnk").Order(StringComparer.OrdinalIgnoreCase))
            {
                Inspect(file, () =>
                {
                    if (ReplayFileDiscovery.IsOffline(File.GetAttributes(file))) return;
                    var target = Sc2ShortcutReader.ReadTarget(file);
                    if (target is null) return;
                    if (ParseToonId(Path.GetFileName(target)) is not { } id) return;
                    var match = LinkRx().Match(Path.GetFileName(file));
                    if (match.Success)
                        links.Add((target, id, match.Groups[1].Value, File.GetLastWriteTimeUtc(file)));
                    // Services must not follow arbitrary user-provided shortcuts as LocalSystem.
                    if (followTargets) AddProfile(target);
                });
            }
        }

        foreach (var input in directories)
        {
            Inspect(input, () =>
            {
                var root = ReplayFileDiscovery.Normalize(input);
                if (root == null) issues.Add(new(input, "Expected an absolute directory"));
                else if (searched.Add(root)) ScanRoot(root);
            });
        }
        // Resolve names after all roots have been scanned. A newer stale link must
        // never override a live profile, including when a synced copy appears first.
        var names = links.Where(link => folders.ContainsKey(Path.Combine(link.Target, "Replays", "Multiplayer")))
            .GroupBy(link => link.Id)
            .ToDictionary(g => g.Key, g => g.MaxBy(link => link.Modified).Name);
        return new(folders.Select(f => new Sc2ProfileCandidate(f.Value, names.GetValueOrDefault(f.Value), f.Key)).ToList(),
            searched.ToList(), issues);
    }

    public static ToonIdRec? ParseToonId(string folder)
    {
        var match = ProfileRx().Match(folder);
        return match.Success && int.TryParse(match.Groups[1].Value, out var region) && region > 0
            && int.TryParse(match.Groups[2].Value, out var realm) && realm > 0
            && int.TryParse(match.Groups[3].Value, out var id) && id > 0
            ? new(region, realm, id) : null;
    }

    [GeneratedRegex(@"^(.+)_\d+@\d+\.lnk$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkRx();

    [GeneratedRegex(@"^([0-9]+)-S2-([0-9]+)-([0-9]+)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProfileRx();
}
