using dsstats.api.Services;
using dsstats.db;
using dsstats.dbServices;
using dsstats.parser;
using dsstats.ratings;
using dsstats.shared;
using dsstats.shared.Interfaces;
using dsstats.web.Components.Pages;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using System.Diagnostics;
using System.Text.Json;

namespace dsstats.tests;

public sealed partial class SpawnPlaybackUploadServiceTests
{
    private static ReplayDto Recording(int seconds, int offset = 0)
    {
        var replay = CreateMatchRecording(true, seconds < 900);
        replay.Gametime = new DateTime(2026, 5, 23, 23, 50, 0, DateTimeKind.Utc).AddSeconds(seconds + offset);
        replay.RecordingDurationMs = seconds * 1000;
        return replay;
    }

    [TestMethod]
    public void SharedReplayPrerender_IsBoundToOnePageLoadAndDigest()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new SharedReplayPrerender(cache);
        var digest = new string('a', 64);
        var first = new ReplayDetails { PublicMatchDigest = digest };
        var second = new ReplayDetails { PublicMatchDigest = digest };
        var firstKey = store.Store(first)!.Value;
        var secondKey = store.Store(second)!.Value;

        Assert.AreNotEqual(firstKey, secondKey);
        Assert.IsNull(store.Take(firstKey, new string('b', 64)));
        Assert.AreSame(first, store.Take(firstKey, digest));
        Assert.IsNull(store.Take(firstKey, digest));
        Assert.AreSame(second, store.Take(secondKey, digest));
        Assert.IsNull(store.Store(new ReplayDetails()));
    }

    private sealed class PrerenderClock : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }

    [TestMethod]
    public async Task SharedReplayPrerender_ExpiresAndAllowsOnlyOneConcurrentTake()
    {
        var clock = new PrerenderClock();
        using var cache = new MemoryCache(new MemoryCacheOptions { Clock = clock });
        var store = new SharedReplayPrerender(cache);
        var digest = new string('a', 64);
        var details = new ReplayDetails { PublicMatchDigest = digest };
        var key = store.Store(details)!.Value;
        var takes = await Task.WhenAll(Task.Run(() => store.Take(key, digest)), Task.Run(() => store.Take(key, digest)));
        Assert.AreSame(details, takes.Single(x => x != null));

        key = store.Store(details)!.Value;
        clock.UtcNow = clock.UtcNow.AddSeconds(30);
        Assert.IsNull(store.Take(key, digest));
    }

    [TestMethod]
    public void MatchV1UsesFixedBytesAcrossRecordings()
    {
        var dto = Recording(600);
        dto.RandomSeed = 0;
        const string digest = "83f1db797032fed1e81f8148a79ba2be49285fd09ee84b51a59ff4b0f4617535";
        Assert.AreEqual("647373746174732f6d617463682f76310000000100000007000000000000000000000006" +
            "000000010000000100000001000000010000000100000002000000010000000100000003" +
            "000000010000000100000004000000010000000100000005000000010000000100000006",
            Convert.ToHexStringLower(MatchHashV1.Encode(1, dto.GameMode, dto.Title, 0, dto.Players.Select(p => p.Player.ToonId))!));
        Assert.AreEqual(digest, MatchHashV1.Compute(dto));
        Assert.AreEqual("https://dsstats.pax77.org/r/v1/" + digest, MatchHashV1.Url("https://dsstats.pax77.org/", digest));
        var full = Recording(1100);
        full.RandomSeed = 0;
        full.Players.Reverse();
        full.Players[0].IsUploader = true;
        Assert.AreEqual(digest, MatchHashV1.Compute(JsonSerializer.Deserialize<ReplayDto>(JsonSerializer.Serialize(full))!));
        full.RandomSeed = uint.MaxValue;
        Assert.AreEqual("6164863a100d6e01d7588d998012235c674d119fb91e083b8be78cb51fdf9e72", MatchHashV1.Compute(full));
        full.RandomSeed = null;
        Assert.IsNull(MatchHashV1.Compute(full));
        full.RandomSeed = 0;
        full.Players[0].Player = full.Players[1].Player;
        Assert.IsNull(MatchHashV1.Compute(full));
        full.Players.RemoveAt(0);
        Assert.IsNull(MatchHashV1.Compute(full));
    }

    [TestMethod]
    public void DelayedExit11317UsesHeaderClockOnlyForVerifiedSpeed()
    {
        var end = new DateTimeOffset(2026, 12, 16, 17, 9, 23, TimeSpan.FromHours(1)).UtcDateTime;
        var ms = ReplayTiming.HeaderMilliseconds(14198, 4, 95841);
        Assert.AreEqual(633839, ms);
        Assert.AreEqual(new DateTime(2026, 12, 16, 15, 58, 49, 161, DateTimeKind.Utc), ReplayTiming.HeaderStart(end, 448, ms));
        Assert.AreEqual(end.AddSeconds(-452), ReplayTiming.LegacyStart(end, 448, winnerTeam: 2));
        Assert.IsNull(ReplayTiming.HeaderMilliseconds(14198, 3, 95841));
        Assert.IsNull(ReplayTiming.HeaderMilliseconds(-1, 4, 95841));
        Assert.IsNull(ReplayTiming.HeaderStart(end, 448, 12000));
        var a = ReplayEvidence.From(Recording(600));
        var b = ReplayEvidence.From(Recording(1200, 15));
        Assert.IsTrue(ReplayDuplicateMatcher.CompareHeaders(a, b, new()).IsCandidate());
        Assert.IsFalse(ReplayDuplicateMatcher.CompareHeaders(a, ReplayEvidence.From(Recording(1200, 16)), new()).IsCandidate());
    }

    [TestMethod]
    [DataRow(0, 0)]
    [DataRow(1, 4)]
    [DataRow(2, 4)]
    public void LegacyStartCorrectsOnlyTheFallbackAndPreservesRecordingIdentity(int winnerTeam, int correction)
    {
        var dto = Recording(600);
        dto.WinnerTeam = winnerTeam;
        dto.Gametime = dto.Gametime.AddMilliseconds(125);
        var header = ReplayEvidence.From(dto);
        dto.RecordingDurationMs = null;
        var legacy = ReplayEvidence.From(dto);

        Assert.AreEqual(header.Hash, legacy.Hash);
        Assert.AreEqual(header.End, legacy.End);
        Assert.AreEqual(600, legacy.Duration);
        Assert.AreEqual(GameStartTimeSource.LegacyDuration, legacy.StartSource);
        Assert.AreEqual(dto.Gametime.AddSeconds(-600 - correction), legacy.Start);
        Assert.AreEqual(GameStartTimeSource.ReplayHeader, header.StartSource);
        Assert.AreEqual(dto.Gametime.AddSeconds(-600), header.Start);
        Assert.AreEqual(-(double)correction, new ReplayTimingPolicy().Measure(legacy, header).Delta);
    }

    [TestMethod]
    public void LegacyStartValidatesGameplayDurationBeforeApplyingCorrection()
    {
        var end = new DateTime(2026, 5, 24, 0, 0, 0, DateTimeKind.Unspecified);
        Assert.IsNull(ReplayTiming.LegacyStart(end, -1, winnerTeam: 1));
        Assert.IsNull(ReplayTiming.LegacyStart(end, 0, winnerTeam: 1));
        Assert.IsNull(ReplayTiming.LegacyStart(end, 43201, winnerTeam: 1));
        Assert.IsNull(ReplayTiming.LegacyStart(new DateTime(2009, 12, 31), 600, winnerTeam: 1));
        var start = ReplayTiming.LegacyStart(end, 43200, winnerTeam: 1);
        Assert.AreEqual(new DateTime(2026, 5, 23, 11, 59, 56, DateTimeKind.Utc), start);
        Assert.AreEqual(DateTimeKind.Utc, start?.Kind);
    }

    [TestMethod]
    [DeploymentItem("testdata/Direct Strike (10912).SC2Replay")]
    public async Task MetadataReaderMatchesFullRawDecode()
    {
        const string file = "Direct Strike (10912).SC2Replay";
        var raw = await DsstatsParser.GetSc2Replay(file);
        var dto = DsstatsParser.ParseReplay(raw!);
        var digest = MatchHashV1.Compute(dto);
        var ms = dto.RecordingDurationMs;
        Assert.IsNotNull(ms, $"speed {raw!.Details?.GameSpeed}/{raw.Initdata?.GameDescription.GameSpeed} build {raw.Header?.BaseBuild}");
        Assert.AreEqual("341dbd75eec95723414645e5dd172bebcea72d69ec17f60ff404ad44d16e1891", digest);
        dto.RandomSeed = dto.RecordingDurationMs = null;
        await using var stream = File.OpenRead(file);
        Assert.AreEqual("enriched", await ReplayMetadataReader.EnrichAsync(stream, dto, default));
        Assert.AreEqual(digest, MatchHashV1.Compute(dto));
        Assert.AreEqual(ms, dto.RecordingDurationMs);
    }

    [TestMethod]
    public async Task BurstSurvivesWorkerRestartAndDelayedExit()
    {
        var directory = CreateTempDirectory();
        await using var services = BuildServiceProvider(out var connection, new(MergeHeaders: true));
        await using var keepAlive = connection;
        var importer = services.GetRequiredService<IImportService>();
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await using var fixture = await UploadFixture.Create(directory, importer, factory);
        using var worker = new UploadProcessingService(NullLogger<UploadProcessingService>.Instance, factory, fixture.UploadChannel, importer);
        try
        {
            var hashes = new HashSet<string>();
            foreach (int i in Enumerable.Range(1, 8))
            {
                var dto = Recording(i == 1 ? 600 : i == 8 ? 1200 : 900);
                hashes.Add(await UploadRecording(fixture.UploadService, dto, i, TimeSpan.FromHours(i - 5)));
                Assert.IsTrue(fixture.UploadChannel.Reader.TryRead(out _));
            }
            Assert.HasCount(3, hashes);
            await worker.StartAsync(default);
            await using var db = await factory.CreateDbContextAsync();
            for (int i = 0; i < 200 && await db.UploadJobs.CountAsync(j => j.FinishedAt != null) < 8; i++)
                await Task.Delay(50);
            Assert.AreEqual(8, await db.UploadJobs.CountAsync(j => j.FinishedAt != null && j.Error == null));
            var stored = await db.Replays.Include(r => r.Players).Include(r => r.SpawnPlayback).SingleAsync();
            Assert.AreEqual(900, stored.Duration);
            Assert.IsTrue(stored.Players.All(p => p.IsUploader));
            Assert.AreEqual(2, await db.ReplayHashAliases.CountAsync());
            Assert.AreEqual(3, await db.ReplayRecordings.CountAsync());
            Assert.AreEqual(20160, SpawnPlaybackSidecarCodec.Decode(stored.SpawnPlayback!.Payload, stored.SpawnPlayback.Compression).DurationGameloop);
            Assert.AreEqual(MatchHashV1.Compute(Recording(600)), (await db.ReplayShares.SingleAsync()).Digest);
        }
        finally
        {
            await worker.StopAsync(default);
            DeleteTempDirectory(directory);
        }
    }

    [TestMethod]
    public async Task GroupCollisionAndRejectedClaimUseIndependentEvidence()
    {
        await using var services = BuildServiceProvider(out var connection, new(MergeHeaders: true));
        await using var keepAlive = connection;
        var importer = services.GetRequiredService<IImportService>();
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var repository = new ReplayRepository(factory, cache, NullLogger<ReplayRepository>.Instance);
        var games = new[] { Recording(1200), Recording(600), Recording(900) };
        var digest = MatchHashV1.Compute(games[0])!;
        Assert.IsNull(await repository.GetSharedReplay(1, digest));
        var report = await importer.ImportBatchAsync(games.Select(g => new ReplayImportDto(g, null)).ToList(), "batch", default);
        var canonical = games.Select(r => r.ComputeHash()).Order(StringComparer.Ordinal).First();
        Assert.IsTrue(report.CanonicalHashes.Values.All(h => h == canonical));
        var shared = await repository.GetSharedReplay(1, digest);
        Assert.AreEqual(canonical, shared!.ReplayHash);
        Assert.AreEqual(digest, shared.PublicMatchDigest);
        Assert.AreEqual(digest, (await repository.GetReplayDetails(games[0].ComputeHash()))!.PublicMatchDigest);
        var rejected = Recording(600);
        rejected.RandomSeed = 33;
        Assert.AreEqual(1, (await importer.ImportBatchAsync([new(rejected, null)], "rejected", default)).Conflicts);
        Assert.IsNotNull(await repository.GetSharedReplay(1, digest));
        await importer.ImportBatchAsync([new(Recording(900, 3600), null)], "rematch", default);
        Assert.IsNull(await repository.GetSharedReplay(1, digest));
        await using var db = await factory.CreateDbContextAsync();
        Assert.AreEqual(2, await db.Replays.CountAsync());
        Assert.IsTrue((await db.ReplayShares.SingleAsync()).Ambiguous);
        Assert.AreEqual(1, await db.ReplayShareConflicts.CountAsync());
        Assert.IsNull((await repository.GetReplayDetails(canonical))!.PublicMatchDigest);
    }

    [TestMethod]
    public async Task ReplayDetailsDistinguishLocalUploadFromPublicVisibility()
    {
        await using var services = BuildServiceProvider(out var connection, new(MergeHeaders: true));
        await using var keepAlive = connection;
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var repository = new ReplayRepository(factory, cache, NullLogger<ReplayRepository>.Instance);
        var game = Recording(900);
        var digest = MatchHashV1.Compute(game)!;
        await services.GetRequiredService<IImportService>().ImportBatchAsync([new(game, null)], "batch", default);
        await using var db = await factory.CreateDbContextAsync();
        var replay = await db.Replays.SingleAsync();
        replay.Uploaded = false;
        var session = new InHouseGameSessionSimplified
        {
            CreatedBy = new InHouseUser { DisplayName = "Host" },
            ReplayIds = [replay.ReplayId]
        };
        db.InHouseGameSessions.Add(session);
        await db.SaveChangesAsync();

        var local = await repository.GetLatestReplay();
        Assert.IsFalse(local!.LocalUploadAccepted);
        Assert.IsNull(local.PublicMatchDigest);
        Assert.IsNull(await repository.GetSharedReplay(1, digest));
        replay.Uploaded = true;
        await db.SaveChangesAsync();
        local = await repository.GetLatestReplay();
        Assert.IsTrue(local!.LocalUploadAccepted);
        Assert.IsNull(local.PublicMatchDigest);
        Assert.IsFalse(JsonSerializer.Deserialize<ReplayDetails>(JsonSerializer.Serialize(local))!.LocalUploadAccepted);

        session.ClosedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        Assert.AreEqual(digest, (await repository.GetReplayDetails(replay.ReplayHash))!.PublicMatchDigest);
    }

    [TestMethod]
    public async Task MetadataSyncBatchesLegacyAndRecordedGames()
    {
        await using var schema = BuildServiceProvider(out var connection);
        await using var keepAlive = connection;
        await VerifyMetadataBatch(o => o.UseSqlite(connection));
    }

    [TestMethod]
    [TestCategory("LocalMySql")]
    [DoNotParallelize]
    public async Task MetadataSyncBatchesMySqlLookups()
    {
        var connection = Environment.GetEnvironmentVariable("DSS_REPLAY_TEST_MYSQL");
        if (connection == null) Assert.Inconclusive("Set DSS_REPLAY_TEST_MYSQL to a disposable migrated loopback replay_test database.");
        var cs = new MySqlConnector.MySqlConnectionStringBuilder(connection);
        Assert.AreEqual("127.0.0.1", cs.Server);
        Assert.AreEqual("replay_test", cs.Database);
        await VerifyMetadataBatch(o => o.UseMySql(connection, new MySqlServerVersion(new Version(8, 4, 0))));
    }

    private static async Task VerifyMetadataBatch(Action<DbContextOptionsBuilder> configure)
    {
        List<string> reads = [];
        await using var services = new ServiceCollection().AddLogging()
            .AddDbContextFactory<DsstatsContext>(o =>
            {
                configure(o);
                o.LogTo((id, _) => id == RelationalEventId.CommandExecuted, e =>
                {
                    var sql = ((CommandExecutedEventData)e).Command.CommandText;
                    if (sql.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)) reads.Add(sql);
                });
            })
            .AddSingleton(Mock.Of<IRatingService>())
            .AddSingleton(new ReplayMatchingOptions(MetadataSync: true))
            .AddSingleton<IImportService, ImportService>().BuildServiceProvider();
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        var sync = new ReplayMetadataService(factory, new(MetadataSync: true));
        int seed = Random.Shared.Next(1, int.MaxValue / 2);
        var games = Enumerable.Range(0, 50).Select(i =>
        {
            var game = Recording(900, 600 * i);
            foreach (var player in game.Players) player.Player.ToonId.Id += seed;
            game.RandomSeed = null;
            game.RecordingDurationMs = null;
            return game;
        }).ToList();
        await services.GetRequiredService<IImportService>().ImportBatchAsync(
            games.Select(g => new ReplayImportDto(g, null)).ToList(), "fixture", default);
        var items = games.Select((g, i) => new ReplayMetadataUpdate(g.ComputeHash(), g.Gametime, seed + i, 900000)).ToList();
        await using var db = await factory.CreateDbContextAsync();
        var legacy = items.Take(25).Select(i => i.Hash).ToArray();
        await db.ReplayRecordings.Where(r => legacy.Contains(r.Hash)).ExecuteDeleteAsync();

        var run = Guid.NewGuid();
        foreach (var expected in new[] { "synced", "unchanged" })
        {
            reads.Clear();
            var watch = Stopwatch.StartNew();
            var results = await sync.ApplyAsync(run, items, default);
            Console.WriteLine($"{expected}: {watch.Elapsed.TotalMilliseconds:F0} ms, {reads.Count} reads");
            CollectionAssert.AreEqual(items.Select(i => i.Hash).ToArray(), results.Select(r => r.Hash).ToArray());
            Assert.IsTrue(results.All(r => r.Status == expected));
            Assert.IsLessThanOrEqualTo(10, reads.Count);
            // Resolve aliases before loading player rosters to avoid MySQL's dependent subquery.
            Assert.IsFalse(reads.Any(s => s.Contains("ReplayHashAliases") && s.Contains("ReplayPlayers")));
        }
        Assert.AreEqual(50, await db.ReplayMetadataAudits.CountAsync(a => a.RunId == run && a.Status == "synced"));
        var ids = db.ReplayMetadataAudits.Where(a => a.RunId == run).Select(a => a.ReplayId);
        Assert.AreEqual(50, await db.ReplayShares.CountAsync(s => ids.Contains(s.ReplayId) && !s.Ambiguous));
    }

    [TestMethod]
    public async Task MetadataBatchChecksClaimsInOrderAndSkipsUnknownRecordings()
    {
        await using var services = BuildServiceProvider(out var connection, new());
        await using var keepAlive = connection;
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        var first = Recording(900);
        var second = Recording(900, 3600);
        first.RandomSeed = second.RandomSeed = null;
        await services.GetRequiredService<IImportService>().ImportBatchAsync(
            [new(first, null), new(second, null)], "fixture", default);
        var sync = new ReplayMetadataService(factory, new(MetadataSync: true));
        var results = await sync.ApplyAsync(Guid.NewGuid(), [
            new("unknown", first.Gametime, 0, null),
            new(second.ComputeHash(), second.Gametime, 0, null),
            new(first.ComputeHash(), first.Gametime, 0, null)
        ], default);
        CollectionAssert.AreEqual(new[] { "skipped", "synced", "conflict" }, results.Select(r => r.Status).ToArray());
        await using var db = await factory.CreateDbContextAsync();
        var owner = await db.Replays.SingleAsync(r => r.RandomSeed == 0);
        Assert.AreEqual(second.ComputeHash(), owner.ReplayHash);
        Assert.AreEqual(owner.ReplayId, (await db.ReplayShares.SingleAsync()).ReplayId);
    }

    [TestMethod]
    public async Task LegacyWinnerKeepsShortHeaderAndMetadataSyncVerifiesAliasEnd()
    {
        await using var services = BuildServiceProvider(out var connection, new(MergeSeeded: true, MetadataSync: true));
        await using var keepAlive = connection;
        var importer = services.GetRequiredService<IImportService>();
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        var shortGame = Recording(600);
        var full = Recording(900);
        full.RecordingDurationMs = null;
        full.GameStartTime = DateTime.UtcNow;
        full.GameStartTimeSource = GameStartTimeSource.ReplayHeader;
        await importer.ImportBatchAsync([new(shortGame, null)], "first", default);
        await importer.ImportBatchAsync([new(full, null)], "winner", default);
        await using var db = await factory.CreateDbContextAsync();
        var replay = await db.Replays.AsNoTracking().SingleAsync();
        Assert.AreEqual(shortGame.ComputeHash(), replay.GameStartHash);
        Assert.AreEqual(shortGame.Gametime.AddSeconds(-600), replay.GameStartTime);
        Assert.IsNull(replay.RecordingDurationMs);
        var sync = new ReplayMetadataService(factory, new(MetadataSync: true));
        var run = Guid.NewGuid();
        var claim = new ReplayMetadataUpdate(full.ComputeHash(), full.Gametime, full.RandomSeed, 900000);
        async Task<string> Apply(ReplayMetadataUpdate input) => (await sync.ApplyAsync(run, [input], default)).Single().Status;
        Assert.AreEqual("skipped", await Apply(claim with { Gametime = shortGame.Gametime }));
        Assert.AreEqual("conflict", await Apply(claim with { RandomSeed = 123 }));
        Assert.AreEqual("synced", await Apply(claim));
        Assert.AreEqual("unchanged", await Apply(claim));
        Assert.AreEqual(900000, (await db.Replays.AsNoTracking().SingleAsync()).RecordingDurationMs);
        Assert.AreEqual(replay.ReplayId, await sync.RestoreAsync(run, 0, default));
        Assert.IsNull((await db.Replays.AsNoTracking().SingleAsync()).RecordingDurationMs);
        Assert.AreEqual(0, await sync.RestoreAsync(run, 0, default));
    }

    [TestMethod]
    public async Task CompetingStoredPartnersNeverCreateThirdGame()
    {
        await using var services = BuildServiceProvider(out var connection, new());
        await using var keepAlive = connection;
        var importer = services.GetRequiredService<IImportService>();
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await importer.ImportBatchAsync([new(Recording(600), null), new(Recording(900), null)], "observe", default);
        var enabled = ActivatorUtilities.CreateInstance<ImportService>(services, new ReplayMatchingOptions(MergeHeaders: true));
        var result = await enabled.ImportBatchAsync([new(Recording(1200), null)], "claim", default);
        Assert.IsEmpty(result.CanonicalHashes);
        await using var db = await factory.CreateDbContextAsync();
        Assert.AreEqual(2, await db.Replays.CountAsync());
        Assert.AreEqual(2, await db.ReplayImportConflicts.CountAsync(c => c.Reason == "Ambiguous"));
        Assert.AreEqual(0, await db.ReplayHashAliases.CountAsync());
    }

    [TestMethod]
    public async Task RepeatedSeedRequiresWholeStartRangeAndConsistentTeamSlots()
    {
        await using var services = BuildServiceProvider(out var connection, new(MergeHeaders: true));
        await using var keepAlive = connection;
        var importer = services.GetRequiredService<IImportService>();
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await importer.ImportBatchAsync([new(Recording(900, 10), null), new(Recording(600), null),
            new(Recording(1200, 20), null)], "chain", default);
        await using var db = await factory.CreateDbContextAsync();
        Assert.AreEqual(3, await db.Replays.CountAsync());
        var invalid = Recording(600);
        invalid.Players[0].TeamId = 2;
        var claim = await importer.ImportBatchAsync([new(invalid, null)], "swapped", default);
        Assert.AreEqual(1, claim.Conflicts);
        Assert.IsEmpty(claim.CanonicalHashes);
    }

    [TestMethod]
    public async Task MetadataMustNotDisableAnExistingShareOrReplaceSeedZero()
    {
        await using var services = BuildServiceProvider(out var connection, new());
        await using var keepAlive = connection;
        var importer = services.GetRequiredService<IImportService>();
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        var first = Recording(900);
        first.RandomSeed = 0;
        var second = Recording(900, 3600);
        second.RandomSeed = null;
        await importer.ImportBatchAsync([new(first, null), new(second, null)], "initial", default);
        var sync = new ReplayMetadataService(factory, new(MetadataSync: true));
        var result = await sync.ApplyAsync(Guid.NewGuid(), [
            new(first.ComputeHash(), first.Gametime, 2, null), new(second.ComputeHash(), second.Gametime, 0, null)
        ], default);
        Assert.IsTrue(result.All(r => r.Status == "conflict"));
        await using var db = await factory.CreateDbContextAsync();
        Assert.IsFalse((await db.ReplayShares.SingleAsync()).Ambiguous);
        Assert.AreEqual(1, await db.Replays.CountAsync(r => r.RandomSeed == null));
        Assert.AreEqual(1, await db.Replays.CountAsync(r => r.RandomSeed == 0));
    }

    [TestMethod]
    public async Task ShareHistoryIsRepeatableAndDetectsUnmappedCollisions()
    {
        await using var services = BuildServiceProvider(out var connection, new());
        await using var keepAlive = connection;
        var importer = services.GetRequiredService<IImportService>();
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await importer.ImportBatchAsync([new(Recording(900), null), new(Recording(900, 3600), null)], "inhouse/1", default);
        var service = new ReplayMetadataService(factory, new());
        await using var db = await factory.CreateDbContextAsync();
        Assert.AreEqual(0, await db.ReplayShares.CountAsync());
        var audit = await service.SharePageAsync(0, false, default);
        Assert.AreEqual(1, audit.Collisions);
        Assert.AreEqual(0, await db.ReplayShares.CountAsync());
        var first = await service.SharePageAsync(0, true, default);
        Assert.AreEqual(2, first.Changes);
        Assert.AreEqual(0, (await service.SharePageAsync(0, true, default)).Changes);
        Assert.AreEqual(0, (await service.SharePageAsync(first.LastId, true, default)).LastId);
        Assert.IsTrue((await db.ReplayShares.SingleAsync()).Ambiguous);
    }

    [TestMethod]
    [TestCategory("LocalMySql")]
    public async Task IndependentMySqlWorkersSerializeNegativeReadsAndAliasClaims()
    {
        var connection = Environment.GetEnvironmentVariable("DSS_REPLAY_TEST_MYSQL");
        if (connection == null) Assert.Inconclusive("Set DSS_REPLAY_TEST_MYSQL to a disposable migrated loopback replay_test database.");
        var cs = new MySqlConnector.MySqlConnectionStringBuilder(connection);
        Assert.AreEqual("127.0.0.1", cs.Server);
        Assert.AreEqual("replay_test", cs.Database);
        ServiceProvider Instance() => new ServiceCollection().AddLogging()
            .AddDbContextFactory<DsstatsContext>(o => o.UseMySql(connection, new MySqlServerVersion(new Version(8, 4, 0))))
            .AddSingleton(sp => Ratings(sp.GetRequiredService<IDbContextFactory<DsstatsContext>>()))
            .AddSingleton<IRatingService>(sp => sp.GetRequiredService<RatingService>())
            .AddSingleton(new ReplayMatchingOptions(MergeHeaders: true))
            .AddSingleton<IImportService, ImportService>().BuildServiceProvider();
        await using var a = Instance();
        await using var b = Instance();
        var factory = a.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        var first = a.GetRequiredService<IImportService>();
        var second = b.GetRequiredService<IImportService>();
        var seed = Random.Shared.Next(1, int.MaxValue / 2);
        var start = DateTime.UtcNow.AddMinutes(-20);
        ReplayDto Create(int i)
        {
            var seconds = i switch { 1 => 600, 7 => 1200, _ => 900 };
            var dto = Recording(seconds);
            dto.Gametime = start.AddSeconds(seconds);
            dto.RandomSeed = seed;
            foreach (var p in dto.Players)
            {
                p.Player.ToonId.Id += seed;
                p.IsUploader = p.GamePos == i;
            }
            return dto;
        }
        var inputs = Enumerable.Range(1, 8).Select(Create).ToList();
        var watch = Stopwatch.StartNew();
        var imports = inputs.Select((dto, i) => (i % 2 == 0 ? first : second)
            .ImportBatchAsync([new(dto, null)], $"race/{i}", default)).ToArray();
        await Task.WhenAll(imports);
        Console.WriteLine($"Eight imports and preliminary ratings: {watch.Elapsed.TotalMilliseconds:F0} ms");
        await using var db = await factory.CreateDbContextAsync();
        var game = await db.Replays.Include(r => r.Players).SingleAsync(r => r.RandomSeed == seed);
        Assert.IsTrue(game.Players.All(p => p.IsUploader));
        Assert.AreEqual(900, game.Duration);
        Assert.AreEqual(2, await db.ReplayRatings.CountAsync(r => r.ReplayId == game.ReplayId));
        Assert.AreEqual(1, await db.ReplayShares.CountAsync(s => s.ReplayId == game.ReplayId && !s.Ambiguous));
        foreach (var hash in inputs.Select(d => d.ComputeHash()).Distinct())
            Assert.AreEqual(game.ReplayId, await db.ReplayIdsForHash(hash).SingleAsync());
    }

    private static RatingService Ratings(IDbContextFactory<DsstatsContext> factory) =>
        new(factory, Mock.Of<IDbContextFactory<StagingDsstatsContext>>(), Options.Create(new ImportOptions()), NullLogger<RatingService>.Instance);

    [TestMethod]
    public async Task RatingRecoveryCoalescesUpgradesAndIgnoresRetries()
    {
        await using var services = BuildServiceProvider(out var connection, new(MergeHeaders: true));
        await using var keepAlive = connection;
        var importer = services.GetRequiredService<IImportService>();
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        var start = DateTime.UtcNow.AddMinutes(-20);
        var shortGame = Recording(600);
        shortGame.Gametime = start.AddSeconds(600);
        var full = Recording(900);
        full.Gametime = start.AddSeconds(900);
        await importer.ImportBatchAsync([new(shortGame, null)], "first", default);
        await importer.ImportBatchAsync([new(full, null)], "upgrade", default);
        await using var db = await factory.CreateDbContextAsync();
        Assert.AreEqual(1, await db.ReplayRatingQueue.CountAsync());
        await Ratings(factory).ProcessPendingRatings(null, default);
        Assert.AreEqual(0, await db.ReplayRatingQueue.CountAsync());
        Assert.AreEqual(2, await db.ReplayRatings.CountAsync());
        var baseline = Recording(900);
        baseline.RandomSeed = 42;
        baseline.Gametime = full.Gametime.AddMinutes(-60);
        await importer.ImportBatchAsync([new(baseline, null)], "full-only", default);
        await Ratings(factory).ProcessPendingRatings(null, default);
        var ratings = await db.ReplayRatings.Include(r => r.ReplayPlayerRatings).OrderBy(r => r.RatingType).ToListAsync();
        Assert.HasCount(4, ratings);
        foreach (var group in ratings.GroupBy(r => r.RatingType))
        {
            var pair = group.ToList();
            Assert.HasCount(2, pair);
            Assert.AreEqual(pair[0].LeaverType, pair[1].LeaverType);
            CollectionAssert.AreEqual(pair[0].ReplayPlayerRatings.OrderBy(r => r.PlayerId).Select(r => r.RatingDelta).ToArray(),
                pair[1].ReplayPlayerRatings.OrderBy(r => r.PlayerId).Select(r => r.RatingDelta).ToArray());
        }
        await importer.ImportBatchAsync([new(shortGame, null)], "retry", default);
        Assert.AreEqual(0, await db.ReplayRatingQueue.CountAsync());
        Assert.AreEqual(4, await db.ReplayRatings.CountAsync());
    }

    [TestMethod]
    public async Task VerifiedArcadeStartCanBeRestoredWithoutChangingTheReplay()
    {
        await using var services = BuildServiceProvider(out var connection, new());
        await using var keepAlive = connection;
        var factory = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        var dto = Recording(900);
        dto.RecordingDurationMs = null;
        await services.GetRequiredService<IImportService>().ImportBatchAsync([new(dto, null)], "legacy", default);
        await using var db = await factory.CreateDbContextAsync();
        var replay = await db.Replays.AsNoTracking()
            .Include(r => r.Players).ThenInclude(p => p.Player).SingleAsync();
        Assert.IsNull(replay.GameStartTime);
        var fallback = replay.ToDto();
        Assert.AreEqual(GameStartTimeSource.LegacyDuration, fallback.GameStartTimeSource);
        Assert.AreEqual(dto.Gametime.AddSeconds(-904), fallback.GameStartTime);
        var arcade = new ArcadeReplay
        {
            RegionId = dto.RegionId, GameMode = dto.GameMode, CreatedAt = dto.Gametime.AddMinutes(-20),
            PlayerCount = 6, Imported = DateTime.UtcNow, Duration = dto.Duration, WinnerTeam = 1,
            Summary = new() { Hash = new byte[32], DurationSeconds = dto.Duration,
                EndedAt = dto.Gametime, RandomSeed = dto.RandomSeed },
            Players = replay.Players.Select(p => new ArcadeReplayPlayer
                { PlayerId = p.PlayerId, SlotNumber = p.GamePos, Team = p.TeamId }).ToList()
        };
        db.ArcadeReplays.Add(arcade);
        await db.SaveChangesAsync();
        db.ReplayArcadeMatches.Add(new() { ReplayId = replay.ReplayId, ArcadeReplayId = arcade.ArcadeReplayId, MatchTime = DateTime.UtcNow });
        await db.SaveChangesAsync();
        var run = Guid.NewGuid();
        var service = new ReplayMetadataService(factory, new(MetadataSync: true));
        Assert.AreEqual(1, (await service.ArcadePageAsync(run, 0, default)).Changed);
        Assert.AreEqual(0, (await service.ArcadePageAsync(run, 0, default)).Changed);
        var enriched = await db.Replays.AsNoTracking().SingleAsync();
        Assert.AreEqual(GameStartTimeSource.ArcadeSummary, enriched.GameStartTimeSource);
        Assert.AreEqual(dto.Gametime.AddSeconds(-900), enriched.GameStartTime);
        Assert.AreEqual(enriched.GameStartTime, enriched.ToDto().GameStartTime);
        Assert.AreEqual(replay.ReplayId, await service.RestoreAsync(run, 0, default));
        Assert.IsNull((await db.Replays.AsNoTracking().SingleAsync()).GameStartTime);
    }
}
