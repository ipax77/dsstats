using dsstats.decode.Discovery;
using dsstats.maui.Services;
using dsstats.shared.Maui;
using System.Buffers.Binary;
using System.Text;

namespace dsstats.tests;

[TestClass]
public sealed class Sc2DiscoveryTests
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("dsstats-discovery-");

    [TestCleanup]
    public void CleanUp() => root.Delete(true);

    private static DirectoryInfo AddProfile(string sc2, int id)
        => Directory.CreateDirectory(Path.Combine(sc2, "Accounts", id.ToString(), $"2-S2-1-{id}", "Replays", "Multiplayer"));

    [TestMethod]
    public async Task DiscoverHandlesRedirectedDocumentsOneDriveAndOverHundredAccounts()
    {
        var documents = Path.Combine(root.FullName, "Redirected");
        var cloud = Path.Combine(root.FullName, "OneDrive - Test");
        var roots = Sc2ProfileDiscovery.UserDirectories(documents, root.FullName, cloud, null, cloud).ToList();
        var local = Path.Combine(documents, "StarCraft II");
        var synced = Path.Combine(cloud, "Documents", "StarCraft II");
        for (int id = 1; id <= 150; id++) AddProfile(local, id);
        AddProfile(synced, 1);
        AddProfile(synced, 151);
        AddProfile(local, 0);
        var scan = await Sc2ProfileDiscovery.DiscoverAsync(roots);
        Assert.AreEqual(3, scan.SearchedDirectories.Count);
        Assert.AreEqual(1, scan.Issues.Count);
        Assert.AreEqual(152, scan.Profiles.Count);
        Assert.AreEqual(151, scan.Profiles.DistinctBy(p => p.ToonId).Count());
        Assert.AreEqual(2, scan.Profiles.Count(p => p.ToonId.Id == 1));
        Assert.AreEqual(2, scan.Profiles.Select(p => WatchService.WatchRoot(p.ReplayFolder))
            .Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [TestMethod]
    public async Task PickerAcceptsEachLevelAndRescanFindsNewAccounts()
    {
        var profile = AddProfile(root.FullName, 42);
        for (var selected = profile; selected != null; selected = selected.Parent)
        {
            var scan = await Sc2ProfileDiscovery.DiscoverAsync([selected.FullName]);
            Assert.AreEqual(profile.FullName, scan.Profiles.Single().ReplayFolder);
            if (selected.FullName == root.FullName) break;
        }
        AddProfile(root.FullName, 43);
        var updated = await Sc2ProfileDiscovery.DiscoverAsync([root.FullName, profile.FullName]);
        Assert.AreEqual(2, updated.Profiles.Count);
    }

    [TestMethod]
    public async Task RescanPicksNewestShortcutNameAndIgnoresBrokenLinks()
    {
        var sc2 = Path.Combine(root.FullName, "Données");
        var folder = AddProfile(sc2, 42).Parent!.Parent!.FullName;
        var old = Path.Combine(sc2, "Old_1@2.lnk");
        WriteLink(old, folder, hasIdList: true);
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-1));
        var scan = await Sc2ProfileDiscovery.DiscoverAsync([sc2]);
        Assert.AreEqual("Old", scan.Profiles.Single().Name);

        WriteLink(Path.Combine(sc2, "Neuer_Name_1@2.lnk"), folder, hasIdList: false);
        File.WriteAllBytes(Path.Combine(sc2, "Broken_1@2.lnk"), [1, 2, 3]);
        var updated = await Sc2ProfileDiscovery.DiscoverAsync([sc2]);
        Assert.AreEqual("Neuer_Name", updated.Profiles.Single().Name);
        Assert.AreEqual(42, updated.Profiles.Single().ToonId.Id);
        AddProfile(sc2, 43);
        var selected = await Sc2ProfileDiscovery.DiscoverAsync([folder], allowExternalShortcuts: true);
        Assert.AreEqual("Neuer_Name", selected.Profiles.Single().Name);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task StaleShortcutCannotOverrideLiveName(bool followExternal)
    {
        var current = AddProfile(root.FullName, 42);
        var live = Path.Combine(root.FullName, "Current_7@2.lnk");
        WriteLink(live, current.Parent!.Parent!.FullName, true);
        File.SetLastWriteTimeUtc(live, DateTime.UtcNow.AddDays(-1));
        WriteLink(Path.Combine(root.FullName, "Old_7@2.lnk"),
            Path.Combine(root.FullName, "Missing", "2-S2-1-42"), true);
        var result = await Sc2ProfileDiscovery.DiscoverAsync([root.FullName], allowExternalShortcuts: followExternal);
        Assert.AreEqual("Current", result.Profiles.Single().Name);
    }

    [TestMethod]
    public async Task FolderAvailabilityIsACaseInsensitiveSnapshotUntilNextRefresh()
    {
        var folders = Enumerable.Range(1, 150).Select(i => AddProfile(root.FullName, i).FullName).ToArray();
        var missing = Path.Combine(root.FullName, "offline");
        var snapshot = await Sc2ProfileDiscovery.CheckAvailabilityAsync([.. folders, missing, folders[0]], default);
        Assert.AreEqual(150, snapshot.Count);
        Assert.IsTrue(snapshot.Contains(folders[0].ToUpperInvariant()));
        Directory.CreateDirectory(missing);
        Assert.IsFalse(snapshot.Contains(missing));
        Assert.IsTrue((await Sc2ProfileDiscovery.CheckAvailabilityAsync([missing], default)).Contains(missing));
    }

    [TestMethod]
    public async Task ExternalShortcutRequiresExplicitOptIn()
    {
        var folder = AddProfile(Path.Combine(root.FullName, "External"), 42);
        WriteLink(Path.Combine(root.FullName, "Player_1@2.lnk"), folder.Parent!.Parent!.FullName, true);
        Assert.AreEqual(0, (await Sc2ProfileDiscovery.DiscoverAsync([root.FullName])).Profiles.Count);
        var result = await Sc2ProfileDiscovery.DiscoverAsync([root.FullName], allowExternalShortcuts: true);
        Assert.AreEqual(folder.FullName, result.Profiles.Single().ReplayFolder);
    }

    private static void WriteLink(string file, string target, bool hasIdList)
    {
        var path = Encoding.Unicode.GetBytes(target + "\0");
        var offset = 0x4c + (hasIdList ? 4 : 0);
        var bytes = new byte[offset + 0x24 + path.Length + 2];
        void Put(int index, int value) => BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(index), value);
        Put(0, 0x4c);
        Put(0x14, hasIdList ? 3 : 2);
        if (hasIdList) bytes[0x4c] = 2;
        Put(offset, bytes.Length - offset);
        Put(offset + 4, 0x24);
        Put(offset + 8, 1);
        Put(offset + 0x1c, 0x24);
        Put(offset + 0x20, 0x24 + path.Length);
        path.CopyTo(bytes, offset + 0x24);
        File.WriteAllBytes(file, bytes);
    }

    [TestMethod]
    public async Task BatchesExistingLookupsDeduplicatesAndSupportsCountOnly()
    {
        var folder = AddProfile(root.FullName, 1);
        for (int i = 0; i < 260; i++)
            File.WriteAllText(Path.Combine(folder.FullName, $"Direct Strike {i}.SC2Replay"), "");
        var scanner = new ReplayFileDiscovery([root.FullName, folder.FullName], "Direct Strike",
            [Path.Combine(folder.FullName, "DIRECT STRIKE 0.SC2Replay")], [], []);
        int batches = 0;
        var result = await scanner.ScanAsync(0, (paths, _) =>
        {
            Assert.IsTrue(paths.Count <= 250);
            batches++;
            return Task.FromResult(new HashSet<string> { paths.First() });
        }, CancellationToken.None);
        Assert.AreEqual(2, batches);
        Assert.AreEqual(260, result.ScannedReplayCount);
        Assert.AreEqual(257, result.PendingCount);
        Assert.AreEqual(0, result.ReplayPaths.Count);
        Assert.IsTrue(ReplayFileDiscovery.IsOffline(FileAttributes.Offline));
        Assert.IsTrue(ReplayFileDiscovery.IsOffline((FileAttributes)0x400000));
        Assert.IsFalse(ReplayFileDiscovery.IsOffline(FileAttributes.ReparsePoint));
    }

    [TestMethod]
    public async Task CancelledScansDoNotStart()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Sc2ProfileDiscovery.DiscoverAsync([root.FullName], cts.Token));
        var scanner = new ReplayFileDiscovery([root.FullName], "", [], [], []);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            scanner.ScanAsync(null, (_, _) => throw new AssertFailedException(), cts.Token));
    }

    [TestMethod]
    public async Task RecoveryWaitsForImportAndRechecksDatabaseExclusionsAndAutoDecode()
    {
        var folder = AddProfile(root.FullName, 1).FullName;
        var other = AddProfile(root.FullName, 2).FullName;
        string Create(string location, string name)
        {
            string path = Path.Combine(location, $"Direct Strike {name}.SC2Replay");
            File.WriteAllText(path, "replay");
            return path;
        }
        var missed = Create(folder, "missed");
        var imported = Create(folder, "already imported");
        var ignored = Create(folder, "ignored");
        Create(other, "unrelated");
        var config = new MauiConfigDto
        {
            ManualReplayFolders = [new() { Folder = folder, Active = true }, new() { Folder = other, Active = true }],
            IgnoreReplays = [ignored], AutoDecode = true, ReplayStartName = "Direct Strike"
        };
        HashSet<string> existing = new(StringComparer.OrdinalIgnoreCase);
        List<string> processed = [];
        using var gate = new SemaphoreSlim(0, 1);
        var monitor = new MauiReplayMonitor(gate, () => Task.FromResult(config),
            (paths, _) => Task.FromResult(paths.Where(existing.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase)),
            batch =>
            {
                processed.AddRange(batch);
                existing.UnionWith(batch);
                return Task.CompletedTask;
            });
        var recovered = new HashSet<string> { folder };
        var scan = monitor.RecoverAsync(recovered, default);
        Assert.IsFalse(scan.IsCompleted);
        existing.Add(imported);
        gate.Release();
        await scan;
        Assert.AreEqual(missed, processed.Single());
        await monitor.OnFileAsync(missed, default);
        Assert.AreEqual(missed, processed.Single());

        Create(folder, "disabled");
        config.ManualReplayFolders[0].Active = false;
        await monitor.RecoverAsync(recovered, default);
        Assert.AreEqual(1, processed.Count);
        config.ManualReplayFolders[0].Active = true;
        config.AutoDecode = false;
        await monitor.RecoverAsync(recovered, default);
        Assert.AreEqual(1, processed.Count);
    }

    [TestMethod]
    public async Task ReattachedWatcherImportsReplayWrittenDuringOutage()
    {
        var missing = Path.Combine(root.FullName, "restored");
        var prepared = root.CreateSubdirectory("prepared");
        var name = "Direct Strike.SC2Replay";
        File.WriteAllText(Path.Combine(prepared.FullName, name), "replay");
        var config = new MauiConfigDto
        {
            ManualReplayFolders = [new() { Folder = missing, Active = true }], AutoDecode = true, ReplayStartName = "Direct Strike"
        };
        using var gate = new SemaphoreSlim(1, 1);
        var imported = new TaskCompletionSource<List<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var monitor = new MauiReplayMonitor(gate, () => Task.FromResult(config),
            (_, _) => Task.FromResult(new HashSet<string>()),
            paths => { imported.TrySetResult(paths); return Task.CompletedTask; });
        using var watcher = new WatchService(config.CreateScanner(), monitor.OnFileAsync, monitor.RecoverAsync,
            TimeSpan.FromMilliseconds(100));
        prepared.MoveTo(missing);
        var result = await imported.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(Path.Combine(missing, name), result.Single());
    }

    [TestMethod]
    public async Task WatcherRetriesMissingDirectoryAndSeesNestedRename()
    {
        var missing = Path.Combine(root.FullName, "Later");
        var scanner = new ReplayFileDiscovery([missing], "Direct Strike", [], [], []);
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var detected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = new WatchService(scanner, (path, _) =>
        {
            detected.TrySetResult(path);
            return Task.CompletedTask;
        }, (_, _) =>
        {
            recovered.TrySetResult();
            return Task.CompletedTask;
        }, TimeSpan.FromMilliseconds(100));
        var folder = Directory.CreateDirectory(Path.Combine(missing, "sub"));
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var temporary = Path.Combine(folder.FullName, "upload.tmp");
        var final = Path.Combine(folder.FullName, "Direct Strike.SC2Replay");
        await File.WriteAllTextAsync(temporary, "replay");
        File.Move(temporary, final);
        Assert.AreEqual(final, await detected.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
