using dsstats.db;
using dsstats.maui.Services;
using dsstats.parser;
using dsstats.shared;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;

namespace dsstats.tests;

[TestClass]
public sealed class MauiDatabaseTests
{
    [TestMethod]
    public void OverridesAreFilenamesAndCannotSelectTheSameDatabase()
    {
        var debug = new MauiDatabase("data", true, "local.db", "live.db");
        var release = new MauiDatabase("data", false, "local.db", "live.db");
        Assert.AreEqual(Path.Combine("data", "local.db"), new SqliteConnectionStringBuilder(debug.ConnectionString).DataSource);
        Assert.AreEqual(Path.Combine("data", "live.db"), new SqliteConnectionStringBuilder(release.ConnectionString).DataSource);
        Assert.Throws<InvalidOperationException>(() => new MauiDatabase("data", true, "DSSTATS4.DB"));
        Assert.Throws<ArgumentException>(() => new MauiDatabase("data", true, "../live.db"));
    }

    [TestMethod]
    public async Task DebugAndReleaseHaveIndependentFilesWithTheSameSchema()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var debug = new MauiDatabase(folder.FullName, true);
            var release = new MauiDatabase(folder.FullName, false);
            Assert.AreEqual("dsstats4.dev.db", debug.FileName);
            Assert.AreEqual("dsstats4.db", release.FileName);
            await using var live = Open(release);
            await live.Database.MigrateAsync();
            live.Add(new Replay { ReplayHash = "game" });
            await live.SaveChangesAsync();

            await using var dev = Open(debug);
            await dev.Database.MigrateAsync();
            CollectionAssert.AreEqual((await live.Database.GetAppliedMigrationsAsync()).ToArray(),
                (await dev.Database.GetAppliedMigrationsAsync()).ToArray());
            Assert.AreEqual(0, await dev.Replays.CountAsync());
            dev.Add(new Replay { ReplayHash = "game", Uploaded = true, RandomSeed = 42 });
            await dev.SaveChangesAsync();
            var untouched = await live.Replays.AsNoTracking().SingleAsync();
            Assert.IsFalse(untouched.Uploaded);
            Assert.IsNull(untouched.RandomSeed);
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        static DsstatsContext Open(MauiDatabase database)
        {
            var connection = new SqliteConnectionStringBuilder(database.ConnectionString) { Pooling = false };
            return new(new DbContextOptionsBuilder<DsstatsContext>().UseSqlite(connection.ToString(),
                o => o.MigrationsAssembly("dsstats.migrations.sqlite")).Options);
        }
    }
}

[TestClass]
[DeploymentItem("testdata/Direct Strike (10912).SC2Replay")]
public sealed class MauiReplayMetadataTests
{
    private readonly SqliteConnection connection = new("Filename=:memory:");
    private ServiceProvider services = null!;
    private DsstatsContext db = null!;
    private MauiReplayMetadata local = null!;
    private Replay replay = null!;
    private ReplayDto original = null!;
    private MauiConfig config = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        await connection.OpenAsync();
        services = new ServiceCollection().AddDbContextFactory<DsstatsContext>(options =>
            options.UseSqlite(connection, o => o.MigrationsAssembly("dsstats.migrations.sqlite"))).BuildServiceProvider();
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        db = await factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
        local = new(factory);
        var path = Path.GetFullPath("Direct Strike (10912).SC2Replay");
        original = DsstatsParser.ParseReplay((await DsstatsParser.GetSc2Replay(path))!);
        original.FileName = path;
        replay = original.ToEntity();
        replay.RandomSeed = replay.RecordingDurationMs = null;
        replay.GameStartTime = null;
        replay.GameStartTimeSource = GameStartTimeSource.Unknown;
        replay.GameStartHash = null;
        foreach (var player in replay.Players)
        {
            player.Spawns.Clear();
            player.Upgrades.Clear();
        }
        config = new() { UploadCredential = true };
        db.AddRange(replay, config);
        await db.SaveChangesAsync();
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await db.DisposeAsync();
        await services.DisposeAsync();
        await connection.DisposeAsync();
    }

    [TestMethod]
    public async Task BrawlBackfillKeepsUploadAndSeedState()
    {
        Assert.AreEqual(GameMode.BrawlCommanders, original.GameMode);
        Assert.AreEqual(4, original.BrawlModifiers!.Count(m => m == "Aura"));
        replay.BrawlModifiers = [];
        foreach (var p in replay.Players) p.AuraPicks = [];
        replay.RandomSeed = original.RandomSeed;
        replay.RecordingDurationMs = original.RecordingDurationMs;
        replay.Uploaded = true;
        await db.SaveChangesAsync();
        int id = replay.ReplayId;
        CollectionAssert.AreEqual(new[] { id }, (await local.InventoryAsync(default, brawl: true)).Eligible);
        Assert.AreEqual("enriched", await local.EnrichAsync(id, default, brawl: true));
        Assert.IsEmpty((await local.InventoryAsync(default, brawl: true)).Eligible);
        Assert.AreEqual("unchanged", await local.EnrichAsync(id, default, brawl: true));
        Assert.AreEqual(0, await db.ReplayMetadataAudits.CountAsync());
        var saved = await db.Replays.AsNoTracking().Include(r => r.Players).ThenInclude(p => p.Player).SingleAsync();
        await db.LoadBrawlAsync([saved], default);
        Assert.IsTrue(saved.Uploaded);
        Assert.AreEqual(original.RandomSeed, saved.RandomSeed);
        CollectionAssert.AreEqual(original.BrawlModifiers, saved.ModifierNames());
        foreach (var p in saved.Players)
        {
            var expected = original.Players.Single(x => x.GamePos == p.GamePos);
            CollectionAssert.AreEqual(expected.AuraPicks, p.OrderedPicks());
        }
    }

    [TestMethod]
    public async Task BackfillPreservesIdentityAndOnlyAnAcceptedUploadEnablesSharing()
    {
        var before = await local.InventoryAsync(default);
        Assert.HasCount(1, before.Eligible);
        Assert.AreEqual(0, before.Uploaded);
        var id = replay.ReplayId;
        Assert.AreEqual("enriched", await local.EnrichAsync(id, default));
        Assert.AreEqual("unchanged", await local.EnrichAsync(id, default));
        var after = await local.InventoryAsync(default);
        Assert.IsEmpty(after.Pending);
        Assert.IsEmpty(after.Eligible);
        var stored = await db.Replays.AsNoTracking().Include(r => r.Players).ThenInclude(p => p.Player).SingleAsync();
        Assert.AreEqual(replay.ReplayHash, stored.ReplayHash);
        Assert.AreEqual(replay.Gametime, stored.Gametime);
        Assert.AreEqual(original.RecordingDurationMs, stored.RecordingDurationMs);
        Assert.AreEqual(original.RandomSeed, stored.RandomSeed);
        Assert.AreEqual(original.GameStartTime, stored.GameStartTime);
        Assert.AreEqual(GameStartTimeSource.ReplayHeader, stored.GameStartTimeSource);
        Assert.AreEqual(MatchHashV1.Compute(original), MatchHashV1.Compute(stored.ToDto()));
        Assert.IsFalse(await local.CanShareAsync(stored.ReplayHash));
        await local.AcceptAsync([stored], [id], default);
        Assert.IsTrue(await local.CanShareAsync(stored.ReplayHash));
        Assert.IsTrue(await db.Replays.AsNoTracking().AnyAsync(r => r.ReplayId == id && r.Uploaded));
        Assert.AreEqual(0, await db.ReplayMetadataAudits.CountAsync());
    }

    [TestMethod]
    public async Task SyncRequiresConsentAndRetriesOnlyUnconfirmedMetadata()
    {
        replay.Uploaded = true;
        await db.SaveChangesAsync();
        var id = replay.ReplayId;
        Assert.AreEqual(1, (await local.InventoryAsync(default)).Uploaded);
        Assert.AreEqual("enriched", await local.EnrichAsync(id, default));
        var pending = (await local.InventoryAsync(default)).Pending;
        Assert.HasCount(1, pending);
        Assert.IsFalse(await local.CanShareAsync(replay.ReplayHash));

        var progress = new MetadataProgress();
        var handler = new MockSync();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5279") };
        config.UploadCredential = false;
        await db.SaveChangesAsync();
        await local.SyncAsync(client, pending, progress, default);
        Assert.AreEqual(0, handler.Requests);
        config.UploadCredential = true;
        await db.SaveChangesAsync();
        await local.SyncAsync(client, pending, progress, default);
        Assert.AreEqual(1, progress.Failed);
        Assert.HasCount(1, (await local.InventoryAsync(default)).Pending);
        Assert.AreEqual($"/api10/upload/metadata/{progress.RunId}", handler.Path);
        Assert.AreEqual(DateTimeKind.Utc, handler.Item!.Gametime.Kind);
        Assert.AreEqual(original.RandomSeed, handler.Item.RandomSeed);
        Assert.AreEqual(replay.ReplayHash, handler.Item.Hash);
        handler.Status = "unchanged";
        await local.SyncAsync(client, pending, progress, default);
        Assert.AreEqual(1, progress.Synced);
        Assert.IsEmpty((await local.InventoryAsync(default)).Pending);
        Assert.IsTrue(await local.CanShareAsync(replay.ReplayHash));
    }

    [TestMethod]
    public async Task DisabledProfileMetadataStaysPendingUntilReenabled()
    {
        replay.Uploaded = true;
        await db.SaveChangesAsync();
        Assert.AreEqual("enriched", await local.EnrichAsync(replay.ReplayId, default));
        var pending = (await local.InventoryAsync(default)).Pending;
        Assert.HasCount(1, pending);
        var profile = new Sc2Profile
        {
            Folder = Path.GetDirectoryName(replay.FileName!)!, Active = false,
            ToonId = new() { Region = 2, Realm = 1, Id = 42 }
        };
        config.Sc2Profiles.Add(profile);
        await db.SaveChangesAsync();
        var handler = new MockSync { Status = "synced" };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5279") };
        var progress = new MetadataProgress();
        await local.SyncAsync(client, pending, progress, default);
        Assert.AreEqual(0, handler.Requests);
        profile.Active = true;
        await db.SaveChangesAsync();
        await local.SyncAsync(client, pending, progress, default);
        Assert.AreEqual(1, progress.Synced);
    }

    [TestMethod]
    public async Task BackfillDuringUploadRequiresConfirmationAndRejectsConflicts()
    {
        var id = replay.ReplayId;
        Assert.AreEqual("enriched", await local.EnrichAsync(id, default));
        await local.AcceptAsync([replay], [id], default);
        var pending = (await local.InventoryAsync(default)).Pending;
        Assert.HasCount(1, pending);
        var progress = new MetadataProgress();
        using var client = new HttpClient(new MockSync { Status = "conflict" }) { BaseAddress = new Uri("http://localhost:5279") };
        await local.SyncAsync(client, pending, progress, default);
        Assert.AreEqual(1, progress.Conflicts);
        Assert.IsEmpty((await local.InventoryAsync(default)).Pending);
        Assert.IsFalse(await local.CanShareAsync(replay.ReplayHash));
    }

    [TestMethod]
    public async Task MovedFilesUseOnlyTheSelectedFolderAndKeepTheSavedPath()
    {
        var folder = Path.GetDirectoryName(original.FileName)!;
        replay.FileName = Path.Combine(folder, "old-location", Path.GetFileName(original.FileName));
        await db.SaveChangesAsync();
        Assert.AreEqual("skipped", await local.EnrichAsync(replay.ReplayId, default));
        config.IgnoreReplays = [original.FileName];
        await db.SaveChangesAsync();
        Assert.AreEqual("skipped", await local.EnrichAsync(replay.ReplayId, default, folder));
        config.IgnoreReplays = [];
        await db.SaveChangesAsync();
        Assert.AreEqual("enriched", await local.EnrichAsync(replay.ReplayId, default, folder));
        var stored = await db.Replays.AsNoTracking().SingleAsync();
        Assert.AreEqual(replay.FileName, stored.FileName);
        Assert.AreEqual(original.RandomSeed, stored.RandomSeed);
    }

    [TestMethod]
    public async Task SkipsIgnoredMissingAndMismatchedFilesAndPreservesConflictingSeed()
    {
        var id = replay.ReplayId;
        config.IgnoreReplays = [replay.FileName!];
        await db.SaveChangesAsync();
        Assert.IsEmpty((await local.InventoryAsync(default)).Eligible);
        Assert.AreEqual("skipped", await local.EnrichAsync(id, default));
        config.IgnoreReplays = [];
        replay.FileName += ".missing.SC2Replay";
        await db.SaveChangesAsync();
        Assert.AreEqual("skipped", await local.EnrichAsync(id, default));
        replay.FileName = original.FileName;
        replay.Gametime = original.Gametime.AddMinutes(1);
        await db.SaveChangesAsync();
        Assert.AreEqual("skipped", await local.EnrichAsync(id, default));
        replay.Gametime = original.Gametime;
        replay.RandomSeed = original.RandomSeed ^ 1;
        await db.SaveChangesAsync();
        Assert.AreEqual("conflict", await local.EnrichAsync(id, default));
        var stored = await db.Replays.AsNoTracking().SingleAsync();
        Assert.AreEqual(replay.RandomSeed, stored.RandomSeed);
        Assert.IsNull(stored.RecordingDurationMs);
    }

    private sealed class MockSync : HttpMessageHandler
    {
        public int Requests;
        public string? Status, Path;
        public ReplayMetadataUpdate? Item;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            Path = request.RequestUri!.AbsolutePath;
            Item = (await request.Content!.ReadFromJsonAsync<ReplayMetadataUpdate[]>(token))!.Single();
            ReplayMetadataResult[] results = Status == null ? [] : [new(Item.Hash, Status)];
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(results) };
        }
    }
}
