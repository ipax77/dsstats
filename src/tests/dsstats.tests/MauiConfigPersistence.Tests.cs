using dsstats.db;
using dsstats.maui.Services;
using dsstats.shared;
using dsstats.shared.Maui;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace dsstats.tests;

[TestClass]
public sealed class MauiConfigPersistenceTests
{
    [TestMethod]
    public async Task ExistingSessionDefaultsToDefaultAndRemembersExplicitAll()
    {
        await using var fixture = await SqliteFixture.Create("20261207000001_DecoderRatingCollections");
        await using (var context = fixture.CreateContext())
        {
            await context.Database.ExecuteSqlRawAsync("""
                INSERT INTO MauiConfig (AppGuid, AutoDecode, CPUCores, CheckForUpdates, Culture, IgnoreReplays,
                    ReplayStartName, SessionWindowGameMode, SessionWindowHours, SessionWindowInitialized,
                    SessionWindowMode, SessionWindowReplayCount, UploadAskTime, UploadCredential, Version)
                VALUES ('00000000-0000-0000-0000-000000000001', 0, 2, 0, 'en', '[]',
                    'Direct Strike', 7, 12, 1, 1, 30, '2026-01-01', 1, '3.0.6')
                """);
            await context.Database.MigrateAsync();
        }

        var dto = await LoadConfig(fixture);
        var settings = dto.GetSessionSettings();
        Assert.AreEqual(new SessionWindowSettings { Mode = SessionWindowMode.Count, GameMode = GameMode.Standard,
            Hours = 12, ReplayCount = 30 }, settings);
        await using (var context = fixture.CreateContext())
        {
            var entity = await context.MauiConfig.SingleAsync();
            entity.SetSessionSettings(settings with { RatingMode = SessionRatingMode.All });
            await context.SaveChangesAsync();
        }
        Assert.AreEqual(settings with { RatingMode = SessionRatingMode.All }, (await LoadConfig(fixture)).GetSessionSettings());

        await using var rollback = fixture.CreateContext();
        await rollback.Database.MigrateAsync("20261207000001_DecoderRatingCollections");
        Assert.AreEqual(0, await rollback.Database.SqlQueryRaw<int>(
            """SELECT COUNT(*) AS Value FROM pragma_table_info('MauiConfig') WHERE name = 'SessionRatingMode'""").SingleAsync());
    }

    [TestMethod]
    public async Task SaveConfig_PreservesMultipleManualReplayFolders()
    {
        await using var fixture = await SqliteFixture.Create();
        var dto = CreateConfig(
            manualFolders:
            [
                CreateManualFolder(@"C:\Replays\Alpha"),
                CreateManualFolder(@"C:\Replays\Bravo"),
            ]);

        await SaveConfig(fixture, dto);

        Assert.AreEqual(2, dto.ManualReplayFolders.Count(folder => folder.MauiReplayFolderId > 0));
        Assert.AreNotEqual(
            dto.ManualReplayFolders[0].MauiReplayFolderId,
            dto.ManualReplayFolders[1].MauiReplayFolderId);
        var savedFolderIds = dto.ManualReplayFolders
            .Select(folder => folder.MauiReplayFolderId)
            .ToArray();

        var reloaded = await LoadConfig(fixture);
        Assert.AreEqual(0, reloaded.Sc2Profiles.Count);
        Assert.AreEqual(2, reloaded.ManualReplayFolders.Count);
        CollectionAssert.AreEquivalent(
            new[] { @"C:\Replays\Alpha", @"C:\Replays\Bravo" },
            reloaded.ManualReplayFolders.Select(folder => folder.Folder).ToArray());

        await SaveConfig(fixture, dto);

        reloaded = await LoadConfig(fixture);
        Assert.AreEqual(2, reloaded.ManualReplayFolders.Count);
        CollectionAssert.AreEquivalent(
            savedFolderIds,
            reloaded.ManualReplayFolders.Select(folder => folder.MauiReplayFolderId).ToArray());
    }

    [TestMethod]
    public async Task SaveConfig_RemovesOnlyMissingManualReplayFolder()
    {
        await using var fixture = await SqliteFixture.Create();
        var dto = CreateConfig(
            manualFolders:
            [
                CreateManualFolder(@"C:\Replays\Alpha"),
                CreateManualFolder(@"C:\Replays\Bravo"),
            ]);

        await SaveConfig(fixture, dto);

        var removedFolderId = dto.ManualReplayFolders[0].MauiReplayFolderId;
        var remainingFolderId = dto.ManualReplayFolders[1].MauiReplayFolderId;
        dto.ManualReplayFolders.RemoveAt(0);
        await SaveConfig(fixture, dto);

        var reloaded = await LoadConfig(fixture);
        Assert.AreEqual(1, reloaded.ManualReplayFolders.Count);
        Assert.AreEqual(@"C:\Replays\Bravo", reloaded.ManualReplayFolders[0].Folder);
        Assert.AreEqual(remainingFolderId, reloaded.ManualReplayFolders[0].MauiReplayFolderId);
        Assert.AreNotEqual(removedFolderId, reloaded.ManualReplayFolders[0].MauiReplayFolderId);
    }

    [TestMethod]
    public async Task SaveConfig_NormalizesAndDeduplicatesManualReplayFolders()
    {
        await using var fixture = await SqliteFixture.Create();
        var folder = Path.Combine(Path.GetTempPath(), "dsstats-folder-normalize");
        var duplicateFolder = folder + Path.DirectorySeparatorChar;
        var dto = CreateConfig(
            manualFolders:
            [
                CreateManualFolder($" {folder} "),
                CreateManualFolder(duplicateFolder),
            ]);

        await SaveConfig(fixture, dto);

        var expectedFolder = MauiConfigPersistence.NormalizeFolderPath(folder);
        var reloaded = await LoadConfig(fixture);
        Assert.AreEqual(1, reloaded.ManualReplayFolders.Count);
        Assert.AreEqual(expectedFolder, reloaded.ManualReplayFolders[0].Folder);
        Assert.AreEqual(expectedFolder, dto.ManualReplayFolders[0].Folder);
    }

    [TestMethod]
    public async Task SaveConfig_NormalizesAndDeduplicatesIgnoredReplays()
    {
        await using var fixture = await SqliteFixture.Create();
        var replayPath = Path.Combine(Path.GetTempPath(), "dsstats-ignored", "Direct Strike 3817.SC2Replay");
        var dto = CreateConfig();
        dto.IgnoreReplays =
        [
            $" {replayPath} ",
            replayPath.ToUpperInvariant(),
        ];

        await SaveConfig(fixture, dto);

        var expectedReplayPath = MauiConfigPersistence.NormalizeReplayPath(replayPath);
        var reloaded = await LoadConfig(fixture);
        Assert.AreEqual(1, reloaded.IgnoreReplays.Length);
        Assert.AreEqual(expectedReplayPath, reloaded.IgnoreReplays[0]);
        Assert.AreEqual(expectedReplayPath, dto.IgnoreReplays[0]);
    }

    [TestMethod]
    public void DuplicateReplayPathDetector_FindsReplayAlreadyImportedFromAnotherPath()
    {
        var duplicatePath = Path.Combine(Path.GetTempPath(), "dsstats-manual", "Direct Strike 3817.SC2Replay");
        var import = CreateReplayImport(duplicatePath, duration: 900);
        var replayHash = import.Replay.ComputeHash();

        var duplicatePaths = MauiDuplicateReplayPathDetector.GetDuplicateReplayPaths(
            [import],
            new HashSet<string>([replayHash], StringComparer.OrdinalIgnoreCase),
            []);

        CollectionAssert.AreEqual(
            new[] { MauiConfigPersistence.NormalizeReplayPath(duplicatePath) },
            duplicatePaths);
    }

    [TestMethod]
    public void DuplicateReplayPathDetector_FindsNonKeeperDuplicateInsideBatch()
    {
        var keeperPath = Path.Combine(Path.GetTempPath(), "dsstats-manual", "Direct Strike keeper.SC2Replay");
        var duplicatePath = Path.Combine(Path.GetTempPath(), "dsstats-manual", "Direct Strike duplicate.SC2Replay");
        var keeper = CreateReplayImport(keeperPath, duration: 900);
        var duplicate = CreateReplayImport(duplicatePath, duration: 800);

        var duplicatePaths = MauiDuplicateReplayPathDetector.GetDuplicateReplayPaths(
            [keeper, duplicate],
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            []);

        CollectionAssert.AreEqual(
            new[] { MauiConfigPersistence.NormalizeReplayPath(duplicatePath) },
            duplicatePaths);
    }

    [TestMethod]
    public void DuplicateReplayPathDetector_SkipsAlreadyIgnoredDuplicatePath()
    {
        var duplicatePath = Path.Combine(Path.GetTempPath(), "dsstats-manual", "Direct Strike ignored.SC2Replay");
        var import = CreateReplayImport(duplicatePath, duration: 900);
        var replayHash = import.Replay.ComputeHash();

        var duplicatePaths = MauiDuplicateReplayPathDetector.GetDuplicateReplayPaths(
            [import],
            new HashSet<string>([replayHash], StringComparer.OrdinalIgnoreCase),
            [duplicatePath.ToUpperInvariant()]);

        Assert.AreEqual(0, duplicatePaths.Length);
    }

    [TestMethod]
    public async Task SaveConfig_PreservesDetectedManualReplayFolderProfile()
    {
        await using var fixture = await SqliteFixture.Create();
        var dto = CreateConfig(
            manualFolders:
            [
                CreateManualFolder(@"C:\Replays\Alpha"),
            ]);

        await SaveConfig(fixture, dto);
        await using (var context = fixture.CreateContext())
        {
            var folder = await context.ManualReplayFolders.SingleAsync();
            MauiConfigPersistence.SetDetectedProfile(
                folder,
                "Alpha",
                new() { Region = 1, Realm = 1, Id = 123 },
                DateTime.UtcNow,
                replayCount: 2);
            await context.SaveChangesAsync();
        }

        var reloaded = await LoadConfig(fixture);
        await SaveConfig(fixture, reloaded);

        reloaded = await LoadConfig(fixture);
        var detectedFolder = reloaded.ManualReplayFolders.Single();
        Assert.AreEqual("Alpha", detectedFolder.DetectedName);
        Assert.IsNotNull(detectedFolder.DetectedToonId);
        Assert.AreEqual(123, detectedFolder.DetectedToonId.Id);
        Assert.AreEqual(2, detectedFolder.DetectedReplayCount);
    }

    [TestMethod]
    public async Task SaveConfig_ClearsDetectedManualReplayFolderProfileWhenFolderChanges()
    {
        await using var fixture = await SqliteFixture.Create();
        var dto = CreateConfig(
            manualFolders:
            [
                CreateManualFolder(@"C:\Replays\Alpha"),
            ]);

        await SaveConfig(fixture, dto);
        await using (var context = fixture.CreateContext())
        {
            var folder = await context.ManualReplayFolders.SingleAsync();
            MauiConfigPersistence.SetDetectedProfile(
                folder,
                "Alpha",
                new() { Region = 1, Realm = 1, Id = 123 },
                DateTime.UtcNow,
                replayCount: 2);
            await context.SaveChangesAsync();
        }

        var reloaded = await LoadConfig(fixture);
        reloaded.ManualReplayFolders[0].Folder = @"C:\Replays\Bravo";
        await SaveConfig(fixture, reloaded);

        reloaded = await LoadConfig(fixture);
        var changedFolder = reloaded.ManualReplayFolders.Single();
        Assert.AreEqual(@"C:\Replays\Bravo", changedFolder.Folder);
        Assert.IsNull(changedFolder.DetectedName);
        Assert.IsNull(changedFolder.DetectedToonId);
        Assert.AreEqual(0, changedFolder.DetectedReplayCount);
    }

    [TestMethod]
    public async Task DetectProfileCandidate_UsesStrongestRecentToonIdInsideManualFolder()
    {
        await using var fixture = await SqliteFixture.Create();
        var folder = MauiConfigPersistence.NormalizeFolderPath(
            Path.Combine(Path.GetTempPath(), "dsstats-manual-detect"));
        var prefixSiblingFolder = folder + "-sibling";

        await using (var context = fixture.CreateContext())
        {
            var alpha = CreatePlayer("Alpha", region: 1, realm: 1, id: 123);
            var bravo = CreatePlayer("Bravo", region: 1, realm: 1, id: 456);
            var ignored = CreatePlayer("Ignored", region: 1, realm: 1, id: 789);
            context.Players.AddRange(alpha, bravo, ignored);

            context.Replays.AddRange(
                CreateReplay(Path.Combine(folder, "Direct Strike (3).SC2Replay"), DateTime.UtcNow.AddMinutes(-1), alpha),
                CreateReplay(Path.Combine(folder, "Direct Strike (2).SC2Replay"), DateTime.UtcNow.AddMinutes(-2), alpha),
                CreateReplay(Path.Combine(folder, "Direct Strike (1).SC2Replay"), DateTime.UtcNow.AddMinutes(-3), bravo),
                CreateReplay(Path.Combine(prefixSiblingFolder, "Direct Strike (9).SC2Replay"), DateTime.UtcNow, ignored));
            await context.SaveChangesAsync();
        }

        await using (var context = fixture.CreateContext())
        {
            var candidate = await MauiManualReplayFolderDetection.DetectProfileCandidate(context, folder);

            Assert.IsNotNull(candidate);
            Assert.AreEqual("Alpha", candidate.Name);
            Assert.AreEqual(123, candidate.ToonId.Id);
            Assert.AreEqual(2, candidate.ReplayCount);
        }
    }

    [TestMethod]
    public void IsPathInFolder_RejectsSiblingPathWithSamePrefix()
    {
        var folder = MauiConfigPersistence.NormalizeFolderPath(
            Path.Combine(Path.GetTempPath(), "dsstats-prefix"));
        var inside = Path.Combine(folder, "Direct Strike.SC2Replay");
        var sibling = Path.Combine(folder + "-sibling", "Direct Strike.SC2Replay");

        Assert.IsTrue(MauiManualReplayFolderDetection.IsPathInFolder(inside, folder));
        Assert.IsFalse(MauiManualReplayFolderDetection.IsPathInFolder(sibling, folder));
    }

    [TestMethod]
    public async Task UploadResolvesPreviouslyUnnamedProfilesByFullIdentity()
    {
        await using var fixture = await SqliteFixture.Create();
        await using var db = fixture.CreateContext();
        db.Players.AddRange(CreatePlayer("Local", 2, 1, 123), CreatePlayer("Other", 1, 1, 123));
        await db.SaveChangesAsync();
        var names = await db.GetUploadNamesAsync([
            (new ToonIdRec(2, 1, 123), ""),
            (new ToonIdRec(2, 1, 123), ""),
            (new ToonIdRec(1, 1, 123), "Renamed"),
            (new ToonIdRec(3, 1, 123), "")
        ], CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "Local", "Renamed" }, names.Select(n => n.Name).ToArray());
    }

    [TestMethod]
    public async Task RemovingExactMultiplayerPathPreservesSiblingAndOtherLocations()
    {
        await using var fixture = await SqliteFixture.Create();
        var path = Path.Combine(Path.GetTempPath(), "selected", "Replays", "Multiplayer");
        var sibling = path + "-Archive";
        var profile = CreateEntityProfile("Old", path, false, 1, 1, 1);
        profile.AdditionalFolders = [sibling];
        var dto = CreateConfig([profile.ToDto()]);
        dto.Sc2Directories = [path, sibling];
        await SaveConfig(fixture, dto);
        MauiConfigPersistence.RemoveSc2Directory(dto, path.ToUpperInvariant() + Path.DirectorySeparatorChar);
        MauiConfigPersistence.RefreshDiscoveredProfileDtos(dto, []);
        await SaveConfig(fixture, dto);
        var saved = await LoadConfig(fixture);
        Assert.AreEqual(sibling, saved.Sc2Directories.Single());
        Assert.AreEqual(sibling, saved.Sc2Profiles.Single().ReplayFolders().Single());
        Assert.IsFalse(saved.Sc2Profiles.Single().Active);
        MauiConfigPersistence.RemoveSc2Directory(saved, sibling);
        await SaveConfig(fixture, saved);
        Assert.IsEmpty((await LoadConfig(fixture)).Sc2Profiles);
    }

    [TestMethod]
    public async Task BackgroundIgnoreDoesNotRestoreRemovedProfilesOrOverwriteNewerPreferences()
    {
        await using var fixture = await SqliteFixture.Create();
        var root = Path.Combine(Path.GetTempPath(), "profile");
        var obsolete = CreateEntityProfile("Old", Path.Combine(root, "Multiplayer"), true, 1, 1, 1);
        var start = CreateConfig([obsolete.ToDto()]);
        start.Sc2Directories = [root];
        await SaveConfig(fixture, start);
        var before = await LoadConfig(fixture);
        var edited = await LoadConfig(fixture);
        MauiConfigPersistence.RemoveSc2Directory(edited, root);
        edited.UploadCredential = false;
        edited.IgnoreReplays = [Path.Combine(root, "A.SC2Replay")];
        await SaveConfig(fixture, edited);
        await using (var context = fixture.CreateContext())
        {
            var current = await context.MauiConfig.Include(c => c.Sc2Profiles).SingleAsync();
            var path = Path.Combine(before.Sc2Profiles.Single().Folder, "B.SC2Replay");
            MauiConfigPersistence.AddIgnoredReplays(current, [path, path.ToUpperInvariant()]);
            await context.SaveChangesAsync();
        }
        var result = await LoadConfig(fixture);
        Assert.IsEmpty(result.Sc2Directories);
        Assert.IsEmpty(result.Sc2Profiles);
        Assert.IsFalse(result.UploadCredential);
        Assert.AreEqual(2, result.IgnoreReplays.Length);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PendingUploadFiltersByFolderFileAndUploaderWithoutStarvingOlderRows(bool service)
    {
        await using var fixture = await SqliteFixture.Create();
        await using var db = fixture.CreateContext();
        var root = Path.Combine(Path.GetTempPath(), "archive");
        var folder = Path.Combine(root, "profile");
        var ignored = Path.Combine(root, "ignored.SC2Replay");
        var now = DateTime.UtcNow;
        var player = CreatePlayer("Disabled", 2, 1, 42);
        var other = CreatePlayer("Active", 1, 1, 42);
        var eligible = CreateReplay(Path.Combine(root, "old.SC2Replay"), now.AddDays(-1), player, other);
        eligible.Players.Last().IsUploader = true;
        var byIdentity = CreateReplay(Path.Combine(root, "renamed.SC2Replay"), now, player);
        byIdentity.Players.Single().IsUploader = true;
        var byPath = CreateReplay(Path.Combine(root, "2-S2-1-42", "game.SC2Replay"), now);
        var byName = CreateReplay(ignored, now);
        db.Replays.AddRange(byIdentity, byPath, byName, eligible);
        for (int i = 0; i < 251; i++)
            db.Replays.Add(CreateReplay(Path.Combine(folder, $"{i}.SC2Replay"), now.AddMinutes(1)));
        await db.SaveChangesAsync();

        var maui = CreateConfig([CreateEntityProfile("Disabled", folder, false, 2, 1, 42).ToDto()]);
        maui.IgnoreReplays = [ignored.ToUpperInvariant()];
        var options = new dsstats.service.Models.AppOptions
        {
            IgnoreProfiles = [new() { Folder = folder, PlayerId = new(42, 1, 2) }],
            IgnoreReplays = [ignored.ToUpperInvariant()]
        };
        async Task<List<int>> Batch()
        {
            var scanner = service ? dsstats.service.Services.DsstatsService.CreateScanner(options) : maui.CreateScanner();
            return await db.GetPendingUploadIdsAsync(scanner.IsReplayExcluded, scanner.ExcludedIds, default);
        }
        Assert.AreEqual(eligible.ReplayId, (await Batch()).Single());
        Assert.AreEqual(255, await db.Replays.CountAsync(r => !r.Uploaded));
        options.IgnoreProfiles.Clear();
        maui.Sc2Profiles.Single().Active = true;
        var first = await Batch();
        Assert.AreEqual(250, first.Count);
        await db.Replays.Where(r => first.Contains(r.ReplayId)).ExecuteUpdateAsync(s => s.SetProperty(r => r.Uploaded, true));
        var remaining = await Batch();
        Assert.IsTrue(remaining.Contains(byIdentity.ReplayId));
        Assert.IsTrue(remaining.Contains(byPath.ReplayId));
        Assert.IsFalse(remaining.Contains(byName.ReplayId));
        options.IgnoreReplays.Clear();
        maui.IgnoreReplays = [];
        Assert.IsTrue((await Batch()).Contains(byName.ReplayId));
    }

    [TestMethod]
    public async Task MissingProfilesSurviveAndRescanPersistsRenamesNewAccountsAndFolders()
    {
        await using var fixture = await SqliteFixture.Create();
        var original = CreateEntityProfile("Old", @"C:\Old", false, 1, 1, 123);
        await SaveConfig(fixture, CreateConfig([original.ToDto()]));
        await using (var context = fixture.CreateContext())
        {
            var entity = await context.MauiConfig.Include(c => c.Sc2Profiles).SingleAsync();
            Assert.IsFalse(MauiConfigPersistence.RefreshDiscoveredProfiles(entity, [], context));
            await context.SaveChangesAsync();
            Assert.AreEqual(0, entity.GetToonIdDtos().Count);
        }
        var dto = await LoadConfig(fixture);
        Assert.IsFalse(dto.Sc2Profiles.Single().Active);
        MauiConfigPersistence.RefreshDiscoveredProfileDtos(dto, []);
        Assert.AreEqual(1, dto.Sc2Profiles.Count);
        dto.Sc2Directories = [@"D:\Custom", @"d:\custom\"];
        var renamed = CreateEntityProfile("New", @"D:\New", true, 1, 1, 123);
        renamed.AdditionalFolders = [@"C:\Old"];
        var discovered = Enumerable.Range(1, 150)
            .Select(i => CreateEntityProfile("P" + i, @"C:\Replays\" + i, true, 2, 1, i))
            .Append(renamed).ToList();
        MauiConfigPersistence.RefreshDiscoveredProfileDtos(dto, discovered);
        await SaveConfig(fixture, dto);
        var saved = await LoadConfig(fixture);
        Assert.AreEqual(151, saved.Sc2Profiles.Count);
        Assert.AreEqual(1, saved.Sc2Directories.Length);
        var prior = saved.Sc2Profiles.Single(p => p.ToonId.Region == 1);
        Assert.IsFalse(prior.Active);
        Assert.AreEqual("New", prior.Name);
        CollectionAssert.AreEqual(new[] { @"D:\New", @"C:\Old" }, prior.ReplayFolders().ToArray());
        var missing = saved.Sc2Profiles.First(p => p.ToonId.Region == 2);
        saved.Sc2Profiles.Remove(missing);
        saved.RemovedProfiles.Add(missing.ToonId);
        await SaveConfig(fixture, saved);
        Assert.AreEqual(150, (await LoadConfig(fixture)).Sc2Profiles.Count);
    }

    [TestMethod]
    public async Task RefreshDiscoveredProfiles_UpsertsByToonIdAndPreservesActive()
    {
        await using var fixture = await SqliteFixture.Create();
        await using var context = fixture.CreateContext();
        var config = new MauiConfig
        {
            Sc2Profiles =
            [
                CreateEntityProfile("Existing", @"C:\Old", active: false, region: 1, realm: 1, id: 123),
            ]
        };
        context.MauiConfig.Add(config);
        await context.SaveChangesAsync();

        var changed = MauiConfigPersistence.RefreshDiscoveredProfiles(
            config,
            [
                CreateEntityProfile("Existing Updated", @"C:\New", active: true, region: 1, realm: 1, id: 123),
                CreateEntityProfile("Fresh", @"C:\Fresh", active: true, region: 1, realm: 1, id: 456),
            ],
            context);
        await context.SaveChangesAsync();

        Assert.IsTrue(changed);

        var reloaded = await LoadConfig(fixture);
        Assert.AreEqual(2, reloaded.Sc2Profiles.Count);
        var existing = reloaded.Sc2Profiles.Single(profile => profile.ToonId.Id == 123);
        Assert.AreEqual("Existing Updated", existing.Name);
        Assert.AreEqual(@"C:\New", existing.Folder);
        Assert.IsFalse(existing.Active);
        Assert.IsTrue(reloaded.Sc2Profiles.Single(profile => profile.ToonId.Id == 456).Active);
    }

    [TestMethod]
    public async Task RefreshDiscoveredProfiles_MigratesInvalidProfilesToManualReplayFolders()
    {
        await using var fixture = await SqliteFixture.Create();
        await using var context = fixture.CreateContext();
        var config = new MauiConfig
        {
            Sc2Profiles =
            [
                CreateEntityProfile("Manual", $" {Path.Combine(Path.GetTempPath(), "dsstats-manual")}\\", active: false, region: 0, realm: 0, id: 0),
                CreateEntityProfile("Known", @"C:\Known", active: true, region: 1, realm: 1, id: 123),
            ]
        };
        context.MauiConfig.Add(config);
        await context.SaveChangesAsync();

        var changed = MauiConfigPersistence.RefreshDiscoveredProfiles(
            config,
            [CreateEntityProfile("Known", @"C:\Known", active: true, region: 1, realm: 1, id: 123)],
            context);
        await context.SaveChangesAsync();

        Assert.IsTrue(changed);

        var reloaded = await LoadConfig(fixture);
        Assert.AreEqual(1, reloaded.Sc2Profiles.Count);
        Assert.AreEqual(123, reloaded.Sc2Profiles[0].ToonId.Id);
        Assert.AreEqual(1, reloaded.ManualReplayFolders.Count);
        Assert.AreEqual(
            MauiConfigPersistence.NormalizeFolderPath(Path.Combine(Path.GetTempPath(), "dsstats-manual")),
            reloaded.ManualReplayFolders[0].Folder);
        Assert.IsFalse(reloaded.ManualReplayFolders[0].Active);
    }

    private static async Task SaveConfig(SqliteFixture fixture, MauiConfigDto dto)
    {
        await using var context = fixture.CreateContext();
        var config = await context.MauiConfig
            .Include(entity => entity.Sc2Profiles)
            .Include(entity => entity.ManualReplayFolders)
            .FirstOrDefaultAsync();

        if (config is null)
        {
            config = new MauiConfig();
            var assignments = MauiConfigPersistence.ApplyConfig(config, dto, context);
            context.MauiConfig.Add(config);
            await context.SaveChangesAsync();
            MauiConfigPersistence.SyncGeneratedManualReplayFolderIds(assignments);
            return;
        }

        var folderIdAssignments = MauiConfigPersistence.ApplyConfig(config, dto, context);
        await context.SaveChangesAsync();
        MauiConfigPersistence.SyncGeneratedManualReplayFolderIds(folderIdAssignments);
    }

    private static async Task<MauiConfigDto> LoadConfig(SqliteFixture fixture)
    {
        await using var context = fixture.CreateContext();
        var config = await context.MauiConfig
            .Include(entity => entity.Sc2Profiles)
            .Include(entity => entity.ManualReplayFolders)
            .AsNoTracking()
            .SingleAsync();

        return config.ToDto();
    }

    private static MauiConfigDto CreateConfig(
        Sc2ProfileDto[]? sc2Profiles = null,
        MauiReplayFolderDto[]? manualFolders = null)
        => new()
        {
            Version = "3.0.6",
            CPUCores = 2,
            AutoDecode = true,
            CheckForUpdates = true,
            ReplayStartName = "Direct Strike",
            Culture = "en",
            Sc2Profiles = sc2Profiles?.ToList() ?? [],
            ManualReplayFolders = manualFolders?.ToList() ?? [],
        };

    private static ReplayImportDto CreateReplayImport(string fileName, int duration)
        => new(
            new ReplayDto
            {
                FileName = fileName,
                Title = "Direct Strike",
                Version = "5.0.14",
                GameMode = GameMode.Standard,
                RegionId = 1,
                Gametime = new DateTime(2026, 6, 16, 12, 0, 0, DateTimeKind.Utc),
                Duration = duration,
                WinnerTeam = 1,
                Players =
                [
                    CreateReplayImportPlayer(1),
                    CreateReplayImportPlayer(2),
                    CreateReplayImportPlayer(3),
                    CreateReplayImportPlayer(4),
                ],
            },
            null);

    private static ReplayPlayerDto CreateReplayImportPlayer(int gamePos)
        => new()
        {
            Name = $"Player{gamePos}",
            Race = Commander.Terran,
            SelectedRace = Commander.Terran,
            GamePos = gamePos,
            TeamId = gamePos <= 2 ? 1 : 2,
            Result = gamePos <= 2 ? PlayerResult.Win : PlayerResult.Los,
            Duration = 900,
            Player = new()
            {
                Name = $"Player{gamePos}",
                ToonId = new()
                {
                    Region = 1,
                    Realm = 1,
                    Id = gamePos,
                }
            }
        };

    private static MauiReplayFolderDto CreateManualFolder(string folder)
        => new()
        {
            Folder = folder,
            Active = true,
        };

    private static Sc2Profile CreateEntityProfile(
        string name,
        string folder,
        bool active,
        int region,
        int realm,
        int id)
        => new()
        {
            Name = name,
            Folder = folder,
            Active = active,
            ToonId = new()
            {
                Region = region,
                Realm = realm,
                Id = id,
            }
        };

    private static Player CreatePlayer(
        string name,
        int region,
        int realm,
        int id)
        => new()
        {
            Name = name,
            ToonId = new()
            {
                Region = region,
                Realm = realm,
                Id = id,
            }
        };

    private static Replay CreateReplay(
        string fileName,
        DateTime gametime,
        params Player[] players)
        => new()
        {
            FileName = fileName,
            Title = "Direct Strike",
            Version = "5.0",
            Gametime = gametime,
            ReplayHash = Guid.NewGuid().ToString("N"),
            CompatHash = Guid.NewGuid().ToString("N"),
            PlayerCount = players.Length,
            Players = players
                .Select((player, index) => new ReplayPlayer
                {
                    Name = player.Name,
                    Player = player,
                    TeamId = index % 2 + 1,
                    GamePos = index + 1,
                })
                .ToList(),
        };

    private sealed class SqliteFixture : IAsyncDisposable
    {
        private readonly SqliteConnection connection;
        private readonly DbContextOptions<DsstatsContext> options;

        private SqliteFixture(SqliteConnection connection, DbContextOptions<DsstatsContext> options)
        {
            this.connection = connection;
            this.options = options;
        }

        public static async Task<SqliteFixture> Create(string? migration = null)
        {
            var connection = new SqliteConnection("Filename=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<DsstatsContext>()
                .UseSqlite(connection, sqlite => sqlite.MigrationsAssembly("dsstats.migrations.sqlite"))
                .Options;

            await using var context = new DsstatsContext(options);
            await context.Database.MigrateAsync(migration);

            return new SqliteFixture(connection, options);
        }

        public DsstatsContext CreateContext() => new(options);

        public async ValueTask DisposeAsync()
        {
            await connection.DisposeAsync();
        }
    }
}
