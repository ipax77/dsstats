using dsstats.api.Services;
using dsstats.db;
using dsstats.dbServices;
using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace dsstats.tests;

[TestClass]
public sealed class ImportServiceDuplicatesTests
{
    [TestMethod]
    public async Task CatalogLookupsPreserveStoredNamesAndRawFilters()
    {
        await using var fixture = await Fixture.Create();
        var game = CreateReplay("Direct Strike", 800, 100);
        string[] names = ["MarineLightweight", "Marine", "FutureUnit"];
        game.Players[0].Spawns.Add(new()
        {
            Breakpoint = Breakpoint.All,
            Units = names.Select((name, i) => new UnitDto { Name = name, Count = i + 1 }).ToList()
        });
        var hash = game.ComputeHash();
        await fixture.Importer.InsertReplays([game]);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        var ids = await db.Units.ToDictionaryAsync(u => u.Name, u => u.UnitId);
        using var cache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
        var repository = new ReplayRepository(fixture.Factory, cache, NullLogger<ReplayRepository>.Instance);
        var saved = (await repository.GetReplayDetails(hash))!.Replay;
        var spawn = saved.Players.Single(p => p.GamePos == 1).Spawns.Single();
        var formation = new shared.Builder.BuildFormation(spawn, Commander.Terran, 1);
        CollectionAssert.AreEquivalent(names, formation.Units.Select(u => u.RawName).ToArray());
        Assert.AreEqual(2, formation.Units.Select(u => u.Unit.GroupId).Distinct().Count());
        async Task<int> Matching(string raw) => await repository.GetReplaysCount(new()
        {
            Filter = new() { PosFilters = [new() { GamePos = 1, UnitFilters = [new() { Name = raw, Count = 2 }] }] }
        });
        Assert.AreEqual(0, await Matching("MarineLightweight"));
        Assert.AreEqual(1, await Matching("Marine"));
        Assert.AreEqual(1, await Matching("FutureUnit"));
        await fixture.Importer.InsertReplays([game]);
        CollectionAssert.AreEquivalent(names.Select(n => ids[n]).ToArray(), await db.SpawnUnits.Select(u => u.UnitId).ToArrayAsync());
    }

    [TestMethod]
    [DataRow("mysql")]
    [DataRow("postgresql")]
    [DataRow("sqlite")]
    public void IdentityMigrationIsAdditiveAndReadQueriesTranslate(string provider)
    {
        var options = new DbContextOptionsBuilder<DsstatsContext>();
        if (provider == "mysql")
            options.UseMySql("Server=localhost;Database=dsstats", new MySqlServerVersion(new Version(8, 4, 0)),
                o => o.MigrationsAssembly("dsstats.migrations.mysql"));
        else if (provider == "postgresql")
            options.UseNpgsql("Host=localhost;Database=dsstats", o => o.MigrationsAssembly("dsstats.migrations.postgresql"));
        else
            options.UseSqlite("Filename=:memory:", o => o.MigrationsAssembly("dsstats.migrations.sqlite"));
        using var db = new DsstatsContext(options.Options);
        var sql = db.GetService<IMigrator>().GenerateScript("20261215091000_ArcadeReplaySummaries", "ReplayIdentity");
        var brawl = db.GetService<IMigrator>().GenerateScript("UpgradeImpactMonthly", "BrawlDetails");
        StringAssert.Contains(brawl, "ReplayBrawlModifiers");
        StringAssert.Contains(brawl, "ReplayPlayerAuras");
        Assert.IsFalse(brawl.Contains("DROP ") || brawl.Contains("ALTER TABLE") || brawl.Contains("UPDATE "));
        StringAssert.Contains(sql, "ReplayHashAliases");
        StringAssert.Contains(sql, "ReplayImportConflicts");
        StringAssert.Contains(sql, "IX_Replays_RegionId_RandomSeed_Gametime");
        Assert.IsFalse(sql.Contains("DROP ") || sql.Contains("ALTER TABLE") || sql.Contains("UPDATE "));
        StringAssert.Contains(ReplayDuplicateAudit.Project(db.ByReplayHash("test")).ToQueryString(), "ReplayHashAliases");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BrawlReimportsPreserveMultiplicityAndIdentity(bool server)
    {
        await using var fixture = await Fixture.Create(options: server ? new ReplayMatchingOptions() : null);
        ReplayDto Game(int seconds)
        {
            var game = CreateReplay("Direct Strike", seconds, 100);
            game.GameMode = GameMode.BrawlCommanders;
            foreach (var player in game.Players) player.Race = Commander.Artanis;
            return game;
        }
        var original = Game(800);
        var hash = original.ComputeHash();
        await fixture.Importer.InsertReplays([original]);
        var incoming = Game(800);
        incoming.BrawlModifiers = ["Aura", "Aura", "Aura", "NewModifier"];
        incoming.Players[0].AuraPicks = [new("Force", 500), new("Force", 600)];
        Assert.AreEqual(hash, incoming.ComputeHash());
        await fixture.Importer.InsertReplays([incoming]);
        await fixture.Importer.InsertReplays([incoming, original]);
        incoming.Players[0].AuraPicks!.Add(new("NewAura", 700));
        await fixture.Importer.InsertReplays([incoming]);
        var conflict = Game(800);
        conflict.BrawlModifiers = incoming.BrawlModifiers;
        conflict.Players[0].AuraPicks = [new("Fire", 500), new("Fire", 600), new("Future", 700)];
        await fixture.Importer.InsertReplays([conflict]);
        await fixture.Importer.InsertReplays([Game(900)]);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.AreEqual(1, await db.Replays.CountAsync());
        Assert.AreEqual(4, await db.ReplayBrawlModifiers.CountAsync());
        Assert.AreEqual(1, await db.ReplayPlayerAuras.CountAsync(x => x.UnknownName == "NewAura"));
        Assert.AreEqual(2, await db.ReplayPlayerAuras.CountAsync(x => x.AuraId == BrawlAura.Force));
        var repository = new ReplayRepository(fixture.Factory, Mock.Of<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
            NullLogger<ReplayRepository>.Instance);
        var saved = (await repository.GetReplayDetails(hash))!.Replay;
        CollectionAssert.AreEqual(incoming.BrawlModifiers, saved.BrawlModifiers);
        CollectionAssert.AreEqual(incoming.Players[0].AuraPicks, saved.Players[0].AuraPicks);
        Assert.IsNull(saved.Players[1].AuraPicks);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LongerReplayReplacementDeletesOldUpgradesAndPreservesOtherReplays(bool legacyLinks)
    {
        await using var fixture = await Fixture.Create(legacyLinks);
        var original = CreateReplay("Direct Strike", 800, 100);
        var unrelated = CreateReplay("Another match", 900, 300, dayOffset: 1);
        await fixture.Importer.InsertReplays([original, unrelated]);
        await fixture.AddLink(original.ComputeHash(), 1);
        var unrelatedLink = await fixture.AddLink(unrelated.ComputeHash(), 2);
        var oldUpgrades = await fixture.Upgrades(original.ComputeHash());
        var unrelatedUpgrades = await fixture.Upgrades(unrelated.ComputeHash());

        var replacement = CreateReplay("Direct Strike", 900, 200);
        await fixture.Importer.InsertReplays([replacement]);

        await fixture.AssertDeleted(oldUpgrades);
        CollectionAssert.AreEqual(unrelatedUpgrades, await fixture.Upgrades(unrelated.ComputeHash()));
        var replacementUpgrades = await fixture.Upgrades(replacement.ComputeHash());
        CollectionAssert.AreEquivalent(new[] { 201, 202, 203, 204, 301, 302, 303, 304 },
            replacementUpgrades.Select(x => x.Gameloop).ToArray());
        await fixture.AssertIntact(replays: 2, upgrades: 16);
        await fixture.AssertLinks(unrelatedLink);
    }

    [TestMethod]
    public async Task RecentDuplicateAuditLogsOneWarningSummaryEvenWithoutCandidates()
    {
        await using var fixture = await Fixture.Create();
        var logger = new Mock<ILogger<ImportService>>();
        var importer = fixture.WithOptions(new(), logger.Object);
        var replay = CreateReplay("Direct Strike", 800, 100);
        replay.Gametime = DateTime.UtcNow.AddMinutes(-3);
        await fixture.Importer.InsertReplays([replay]);

        await importer.AuditRecentDuplicates(default);

        var warning = logger.Invocations.Single(call => call.Method.Name == "Log"
            && Equals(call.Arguments[0], LogLevel.Warning));
        StringAssert.Contains(warning.Arguments[2].ToString()!, "Read-only replay audit [Entries, 1]");
    }

    [TestMethod]
    public async Task RepeatedAuditsLeaveBothRecordingsAndLinksUntouched()
    {
        await using var fixture = await Fixture.Create();
        var keeper = CreateReplay("Keeper", 900, 200);
        var duplicate = CreateReplay("Duplicate", 800, 100);
        keeper.Gametime = duplicate.Gametime = DateTime.UtcNow.AddMinutes(-3);
        await fixture.Importer.InsertReplays([keeper, duplicate]);
        var firstLink = await fixture.AddLink(keeper.ComputeHash(), 1);
        var secondLink = await fixture.AddLink(duplicate.ComputeHash(), 2);

        await fixture.Importer.AuditRecentDuplicates(default);
        await fixture.Importer.AuditRecentDuplicates(default);

        await fixture.AssertIntact(replays: 2, upgrades: 16);
        await fixture.AssertLinks(firstLink, secondLink);
    }

    [TestMethod]
    public async Task DuplicateOnlyBatchFillsMissingSeedAndLaterReplacementsKeepIt()
    {
        await using var fixture = await Fixture.Create();
        var original = CreateReplay("Direct Strike", 900, 100);
        await fixture.Importer.InsertReplays([original]);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        var before = await db.Replays.AsNoTracking().SingleAsync();
        Assert.IsNull(before.RandomSeed);

        var shorter = CreateReplay("Direct Strike", 800, 100);
        shorter.RandomSeed = uint.MaxValue;
        await fixture.Importer.InsertReplays([shorter]);
        var enriched = await db.Replays.AsNoTracking().SingleAsync();
        Assert.AreEqual(before.ReplayId, enriched.ReplayId);
        Assert.AreEqual(900, enriched.Duration);
        Assert.AreEqual((long)uint.MaxValue, enriched.RandomSeed);

        await fixture.Importer.InsertReplays([CreateReplay("Direct Strike", 950, 100)]);
        var replacement = await db.Replays.AsNoTracking().SingleAsync();
        Assert.AreEqual(950, replacement.Duration);
        Assert.AreEqual(enriched.RandomSeed, replacement.RandomSeed);
    }

    [TestMethod]
    public async Task SameBatchKeepsZeroSeedFromShorterReplay()
    {
        await using var fixture = await Fixture.Create();
        var shorter = CreateReplay("Direct Strike", 800, 100);
        shorter.RandomSeed = 0;
        await fixture.Importer.InsertReplays([shorter, CreateReplay("Direct Strike", 900, 100)]);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        var stored = await db.Replays.SingleAsync();
        Assert.AreEqual(900, stored.Duration);
        Assert.AreEqual(0L, stored.RandomSeed);
    }

    [TestMethod]
    [DataRow(800)]
    [DataRow(900)]
    public async Task IgnoredDuplicatePreservesStoredUpgrades(int incomingDuration)
    {
        await using var fixture = await Fixture.Create();
        var keeper = CreateReplay("Direct Strike", 900, 200);
        await fixture.Importer.InsertReplays([keeper]);
        var keeperUpgrades = await fixture.Upgrades(keeper.ComputeHash());

        await fixture.Importer.InsertReplays([CreateReplay("Direct Strike", incomingDuration, 100)]);

        CollectionAssert.AreEqual(keeperUpgrades, await fixture.Upgrades(keeper.ComputeHash()));
        await fixture.AssertIntact(replays: 1, upgrades: 8);
    }

    [TestMethod]
    public async Task HashTransitionDeduplicationDeletesDiscardedUpgrades()
    {
        await using var fixture = await Fixture.Create();
        var keeper = CreateReplay(string.Empty, 900, 200);
        var duplicate = CreateReplay("Legacy title", 800, 100);
        await fixture.Importer.InsertReplays([keeper, duplicate]);
        var keeperUpgrades = await fixture.Upgrades(keeper.ComputeHash());
        var duplicateUpgrades = await fixture.Upgrades(duplicate.ComputeHash());
        var transition = new TransitionService(fixture.Factory, NullLogger<TransitionService>.Instance);

        await transition.FixHashes();

        await fixture.AssertDeleted(duplicateUpgrades);
        // Hash repair can also rename the keeper's hash; its owned rows must remain unchanged.
        await using var context = await fixture.Factory.CreateDbContextAsync();
        var survivor = await context.Replays.SingleAsync();
        Assert.AreEqual(900, survivor.Duration);
        CollectionAssert.AreEqual(keeperUpgrades, await fixture.Upgrades(survivor.ReplayHash));
        await fixture.AssertIntact(replays: 1, upgrades: 8);
    }

    [TestMethod]
    public async Task ServerLogsOneWarningSummaryPerCommittedUploadIncludingRetries()
    {
        await using var fixture = await Fixture.Create();
        var logger = new Mock<ILogger<ImportService>>();
        var importer = fixture.WithOptions(new(), logger.Object);
        var first = CreateReplay("Direct Strike", 800, 100);
        var second = CreateReplay("Direct Strike", 900, 200, dayOffset: 1);
        var longer = CreateReplay("Direct Strike", 900, 200);

        await importer.ImportBatchAsync([new(first, null), new(second, null)], "upload/1", default);
        await importer.ImportBatchAsync([new(first, null), new(second, null)], "upload/2", default);
        await importer.ImportBatchAsync([new(longer, null)], "raw/3", default);

        var warnings = logger.Invocations
            .Where(call => call.Method.Name == "Log" && Equals(call.Arguments[0], LogLevel.Warning))
            .Select(call => call.Arguments[2].ToString()!).ToArray();
        Assert.AreEqual(3, warnings.Length);
        StringAssert.Contains(warnings[0], "upload/1 processed (recordings 2, new games 2, upgrades 0");
        StringAssert.Contains(warnings[1], "upload/2 unchanged (recordings 2)");
        StringAssert.Contains(warnings[2], "raw/3 processed (recordings 1, new games 0, upgrades 1");
    }

    [TestMethod]
    public async Task FailedServerUpgradeRollsBackChildrenAndAlias()
    {
        await using var fixture = await Fixture.Create(options: new(true));
        var original = CreateReplay("Direct Strike", 800, 100);
        var longer = CreateReplay("Direct Strike", 850, 200);
        original.RandomSeed = longer.RandomSeed = 42;
        longer.Gametime = original.Gametime.AddSeconds(-1);
        await fixture.Importer.InsertReplays([original]);
        var before = await fixture.Upgrades(original.ComputeHash());
        await using var db = await fixture.Factory.CreateDbContextAsync();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER BlockReplayUpdate BEFORE UPDATE ON Replays
            BEGIN SELECT RAISE(ABORT, 'Update blocked for rollback test'); END;
            """);

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => fixture.Importer.InsertReplays([longer]));
        CollectionAssert.AreEqual(before, await fixture.Upgrades(original.ComputeHash()));
        Assert.AreEqual(0, await db.ReplayHashAliases.CountAsync());
        Assert.AreEqual(800, (await db.Replays.SingleAsync()).Duration);
    }

    [TestMethod]
    [DataRow(800, true)]
    [DataRow(300, false)]
    public async Task ServerUpgradeRefreshesCombinedReplayWithoutAdvancingImportWatermark(int duration, bool alreadyRated)
    {
        await using var fixture = await Fixture.Create(options: new());
        var original = CreateReplay("Direct Strike", duration, 100);
        var longer = CreateReplay("Direct Strike", 900, 200);
        longer.Gametime = original.Gametime.AddSeconds(30);
        longer.WinnerTeam = 2;
        foreach (var player in longer.Players)
            player.Result = player.TeamId == 2 ? PlayerResult.Win : PlayerResult.Los;
        await fixture.Importer.InsertReplays([original]);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        var replay = await db.Replays.AsNoTracking().SingleAsync();
        var watermark = replay.Imported.AddDays(-1);
        db.CombinedReplays.Add(new() { ReplayId = replay.ReplayId + 1, Imported = watermark });
        if (alreadyRated)
            db.CombinedReplays.Add(new()
            {
                ReplayId = replay.ReplayId, Duration = duration, WinnerTeam = 1,
                Gametime = original.Gametime, Imported = watermark
            });
        await db.SaveChangesAsync();

        await fixture.Importer.InsertReplays([longer]);

        var combined = await db.CombinedReplays.AsNoTracking().SingleAsync(c => c.ReplayId == replay.ReplayId);
        Assert.AreEqual(longer.Duration, combined.Duration);
        Assert.AreEqual(longer.Gametime, combined.Gametime);
        Assert.AreEqual(longer.WinnerTeam, combined.WinnerTeam);
        Assert.AreEqual(longer.GameMode, combined.GameMode);
        Assert.AreEqual(longer.Players.Count, combined.PlayerCount);
        Assert.AreEqual(watermark, await db.CombinedReplays.MaxAsync(c => c.Imported));
        Assert.AreEqual(replay.Imported, await db.Replays.Select(r => r.Imported).SingleAsync());
    }

    [TestMethod]
    public async Task ServerUpgradeDeletesPlayerRatingsWithoutDatabaseCascades()
    {
        await using var fixture = await Fixture.Create(options: new());
        var original = CreateReplay("Direct Strike", 800, 100);
        var other = CreateReplay("Direct Strike", 800, 100, dayOffset: 1);
        await fixture.Importer.InsertReplays([original, other]);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        var replays = await db.Replays.Include(r => r.Players).OrderBy(r => r.Gametime).ToListAsync();
        foreach (var replay in replays)
            replay.Ratings.Add(new()
            {
                RatingType = RatingType.All,
                ReplayPlayerRatings = replay.Players.Select(p => new ReplayPlayerRating
                {
                    PlayerId = p.PlayerId, ReplayPlayerId = p.ReplayPlayerId, RatingType = RatingType.All
                }).ToList()
            });
        await db.SaveChangesAsync();
        // MySQL's CREATE TABLE LIKE staging tables have no foreign keys after publication.
        await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF;");
        await fixture.Importer.InsertReplays([CreateReplay("Direct Strike", 900, 200)]);

        Assert.AreEqual(replays[1].ReplayId, await db.ReplayRatings.Select(r => r.ReplayId).SingleAsync());
        CollectionAssert.AreEquivalent(replays[1].Players.Select(p => p.ReplayPlayerId).ToArray(),
            await db.ReplayPlayerRatings.Select(r => r.ReplayPlayerId).ToArrayAsync());
    }

    [TestMethod]
    [DataRow(-5_000_001, false)]
    [DataRow(-5_000_000, true)]
    [DataRow(-1, true)]
    [DataRow(0, true)]
    [DataRow(4_999_999, true)]
    [DataRow(5_000_000, false)]
    [DataRow(10_000_000, false)]
    public async Task LegacyRecordingMatchesRoundedSecondWithoutLosingEndTicks(int offsetTicks, bool matches)
    {
        await using var fixture = await Fixture.Create(options: new());
        var dto = CreateReplay("Direct Strike", 800, 100);
        dto.Gametime = dto.Gametime.AddSeconds(30);
        var storedTime = dto.Gametime;
        await fixture.Importer.InsertReplays([dto]);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        await db.ReplayRecordings.ExecuteDeleteAsync();

        dto.Gametime = storedTime.AddTicks(offsetTicks);
        dto.RecordingDurationMs = 804321;
        await fixture.Importer.InsertReplays([dto]);
        var replay = await db.Replays.SingleAsync();
        var recording = await db.ReplayRecordings.SingleAsync();
        Assert.AreEqual(storedTime, replay.Gametime);
        Assert.AreEqual(dto.Gametime.Ticks, recording.EndTicks);
        Assert.AreEqual(dto.RecordingDurationMs, recording.RecordingDurationMs);
        Assert.AreEqual(matches, recording.Selected);
        Assert.AreEqual(matches ? dto.RecordingDurationMs : null, replay.RecordingDurationMs);
    }

    [TestMethod]
    [DataRow(0, 0, 799, false)]
    [DataRow(100, 200, 800, false)]
    [DataRow(100, 100, 800, true)]
    [DataRow(0, 200, 800, true)]
    public async Task LegacySelectionRespectsGameplayLengthAndStoredFractionsEvenWithoutHeader(
        int storedMs, int incomingMs, int duration, bool matches)
    {
        await using var fixture = await Fixture.Create(options: new());
        var original = CreateReplay("Direct Strike", 800, 100);
        original.Gametime = original.Gametime.AddMilliseconds(storedMs);
        await fixture.Importer.InsertReplays([original]);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        await db.ReplayRecordings.ExecuteDeleteAsync();

        var incoming = CreateReplay("Direct Strike", duration, 100);
        incoming.Gametime = incoming.Gametime.AddMilliseconds(incomingMs);
        await fixture.Importer.InsertReplays([incoming]);
        Assert.AreEqual(matches, (await db.ReplayRecordings.SingleAsync()).Selected);
        Assert.IsNull((await db.Replays.SingleAsync()).RecordingDurationMs);
    }

    [TestMethod]
    public async Task RetryRepairsMissingSelectionAndKeepsItWhenAnotherRecordingArrives()
    {
        await using var fixture = await Fixture.Create(options: new());
        var dto = CreateReplay("Direct Strike", 800, 100);
        dto.Gametime = dto.Gametime.AddMilliseconds(120);
        dto.RecordingDurationMs = 803000;
        await fixture.Importer.InsertReplays([dto]);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        var storedTime = dto.Gametime.AddMilliseconds(-120);
        await db.Replays.ExecuteUpdateAsync(s => s.SetProperty(r => r.Gametime, storedTime)
            .SetProperty(r => r.RecordingDurationMs, (int?)null));
        await db.ReplayRecordings.ExecuteUpdateAsync(s => s.SetProperty(r => r.Selected, false));

        await fixture.Importer.InsertReplays([dto]);
        await fixture.Importer.InsertReplays([dto]);
        Assert.AreEqual(dto.RecordingDurationMs, await db.Replays.Select(r => r.RecordingDurationMs).SingleAsync());
        var originalTicks = dto.Gametime.Ticks;
        dto.Gametime = storedTime.AddMilliseconds(230);
        dto.RecordingDurationMs = 804000;
        await fixture.Importer.InsertReplays([dto]);
        Assert.AreEqual(2, await db.ReplayRecordings.CountAsync());
        Assert.AreEqual(originalTicks, (await db.ReplayRecordings.SingleAsync(r => r.Selected)).EndTicks);
        Assert.AreEqual(803000, (await db.Replays.SingleAsync()).RecordingDurationMs);
    }

    [TestMethod]
    public async Task LegacySelectionRequiresOneMatchingRecordingAcrossHistoryAndBatch()
    {
        await using var fixture = await Fixture.Create(options: new());
        var dto = CreateReplay("Direct Strike", 800, 100);
        await fixture.Importer.InsertReplays([dto]);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        await db.ReplayRecordings.ExecuteDeleteAsync();
        var second = CreateReplay("Direct Strike", 800, 100);
        second.Gametime = dto.Gametime.AddMilliseconds(300);
        dto.RecordingDurationMs = 803000;
        second.RecordingDurationMs = 804000;
        await fixture.Importer.InsertReplays([dto, second]);
        await fixture.Importer.InsertReplays([dto]);
        Assert.AreEqual(2, await db.ReplayRecordings.CountAsync());
        Assert.IsFalse(await db.ReplayRecordings.AnyAsync(r => r.Selected));
        Assert.IsNull((await db.Replays.SingleAsync()).RecordingDurationMs);
    }

    [TestMethod]
    public async Task ServerUpgradeAcceptsDelayedReplacementForLegacyPlayback()
    {
        await using var fixture = await Fixture.Create(options: new());
        var original = CreateReplay("Direct Strike", 800, 100);
        var longer = CreateReplay("Direct Strike", 900, 200);
        longer.Gametime = original.Gametime.AddSeconds(30);
        var oldPlayback = new SpawnPlaybackEncodedSidecar([1, 2], 2, 5, 1);
        var replacement = new SpawnPlaybackEncodedSidecar([3, 4], 2, 5, 1);
        await fixture.Importer.InsertReplayImports([new(original, oldPlayback)]);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        // Existing playback predates the recording history table.
        await db.ReplayRecordings.ExecuteDeleteAsync();
        await fixture.Importer.InsertReplays([longer]);
        async Task<byte[]> Playback() => await db.ReplaySpawnPlaybacks.Select(p => p.Payload).SingleAsync();
        CollectionAssert.AreEqual(oldPlayback.Payload, await Playback());

        await fixture.Importer.InsertReplayImports([new(longer, replacement)]);
        CollectionAssert.AreEqual(replacement.Payload, await Playback());
        Assert.AreEqual(longer.Duration, (await db.ReplayRecordings.SingleAsync(r => r.PlaybackSource)).Duration);
        await fixture.Importer.InsertReplayImports([new(original, oldPlayback)]);
        CollectionAssert.AreEqual(replacement.Payload, await Playback());
    }

    [TestMethod]
    public async Task ServerRetryPreservesMetadataRollbackForUploaderAndAlias()
    {
        await using var fixture = await Fixture.Create(options: new(MergeSeeded: true));
        var original = CreateReplay("Direct Strike", 800, 100);
        var alias = CreateReplay("Direct Strike", 750, 100);
        alias.Gametime = original.Gametime.AddSeconds(-1);
        original.RandomSeed = alias.RandomSeed = 42;
        await fixture.Importer.InsertReplays([original]);
        await fixture.Importer.InsertReplays([alias]);
        var service = new ReplayMetadataService(fixture.Factory, new(MetadataSync: true));
        var run = Guid.NewGuid();
        var update = new ReplayMetadataUpdate(original.ComputeHash(), original.Gametime, 42, 800000);
        Assert.AreEqual("synced", (await service.ApplyAsync(run, [update], default)).Single().Status);

        original.Players[0].IsUploader = true;
        await fixture.Importer.InsertReplays([original]);
        await fixture.Importer.InsertReplays([alias]);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.IsFalse(await db.ReplayMetadataAudits.AnyAsync(a => a.Superseded));
        var id = await db.Replays.Select(r => r.ReplayId).SingleAsync();
        Assert.AreEqual(id, await service.RestoreAsync(run, 0, default));
        var stored = await db.Replays.Include(r => r.Players).SingleAsync();
        Assert.IsNull(stored.GameStartTime);
        Assert.IsNull(stored.RecordingDurationMs);
        Assert.IsTrue(stored.Players.Single(p => p.GamePos == 1).IsUploader);
        Assert.AreEqual(id, await db.ReplayHashAliases.Select(a => a.ReplayId).SingleAsync());
        Assert.IsFalse(await db.ReplayRecordings.AnyAsync(r => r.RecordingDurationMs != null));
    }

    [TestMethod]
    public async Task ServerUpgradeProtectsReplacementRecordingFromMetadataRollback()
    {
        await using var fixture = await Fixture.Create(options: new());
        var original = CreateReplay("Direct Strike", 800, 100);
        await fixture.Importer.InsertReplays([original]);
        var service = new ReplayMetadataService(fixture.Factory, new(MetadataSync: true));
        var run = Guid.NewGuid();
        var update = new ReplayMetadataUpdate(original.ComputeHash(), original.Gametime, null, 900000);
        Assert.AreEqual("synced", (await service.ApplyAsync(run, [update], default)).Single().Status);

        // A different recording can have the same header length as the backfilled one.
        var longer = CreateReplay("Direct Strike", 900, 200);
        longer.Gametime = original.Gametime.AddSeconds(5);
        longer.RecordingDurationMs = 900000;
        await fixture.Importer.InsertReplays([longer]);

        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.IsTrue((await db.ReplayMetadataAudits.SingleAsync()).Superseded);
        Assert.AreEqual(0, await service.RestoreAsync(run, 0, default));
        Assert.AreEqual(900000, (await db.Replays.SingleAsync()).RecordingDurationMs);
        Assert.AreEqual(longer.Gametime.Ticks, (await db.ReplayRecordings.SingleAsync(r => r.Selected)).EndTicks);
    }

    [TestMethod]
    public async Task ServerUpgradeRetainsReferencesAndResolvesAliasesEvenAfterDisablingMerges()
    {
        await using var fixture = await Fixture.Create(options: new(true));
        var original = CreateReplay("Direct Strike", 800, 100);
        var longer = CreateReplay("Direct Strike", 900, 200);
        original.RandomSeed = longer.RandomSeed = 0;
        original.Players[0].IsUploader = longer.Players[1].IsUploader = true;
        longer.Gametime = original.Gametime.AddSeconds(-1);
        longer.Players[0].Spawns.Add(new() { Units = [new() { Name = "Marine", Count = 1, Positions = [10, 11] }] });
        var hash = original.ComputeHash();
        var alias = longer.ComputeHash();
        Assert.AreNotEqual(hash, alias);
        var payload = new SpawnPlaybackEncodedSidecar([1, 2, 3], 3, 5, 1);
        await fixture.Importer.InsertReplayImports([new(original, payload)]);
        var link = await fixture.AddLink(hash, 10);
        var before = await fixture.Upgrades(hash);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        int id = await db.Replays.Select(r => r.ReplayId).SingleAsync();
        db.ReplayObservers.Add(new() { ReplayId = id, PlayerIds = [10] });
        db.ReplayArcadeMatchExclusions.Add(new() { ReplayId = id, Reason = "manual" });
        db.ReplayUserRatingSummaries.Add(new() { ReplayId = id, VoteCount = 1, ScoreSum = 4 });
        db.ReplayRatings.Add(new() { ReplayId = id, RatingType = RatingType.All });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await fixture.Importer.InsertReplays([longer]);

        var stored = await db.Replays.AsNoTracking().Include(r => r.Players).SingleAsync();
        Assert.AreEqual(id, stored.ReplayId);
        Assert.AreEqual(hash, stored.ReplayHash);
        Assert.AreEqual(900, stored.Duration);
        Assert.AreEqual(2, stored.Players.Count(p => p.IsUploader));
        Assert.AreEqual(id, (await db.ReplayHashAliases.SingleAsync()).ReplayId);
        Assert.AreEqual(id, (await db.ReplayObservers.SingleAsync()).ReplayId);
        Assert.AreEqual(id, (await db.ReplayArcadeMatchExclusions.SingleAsync()).ReplayId);
        Assert.AreEqual(id, (await db.ReplayUserRatingSummaries.SingleAsync()).ReplayId);
        Assert.AreEqual(0, await db.ReplayRatings.CountAsync());
        await fixture.AssertLinks(link);
        await fixture.AssertDeleted(before);
        await fixture.AssertIntact(1, 8);

        var disabled = fixture.WithOptions(new());
        var report = await disabled.ImportBatchAsync([new(longer, null)], "retry", default);
        Assert.AreEqual(hash, report.CanonicalHashes[alias]);
        Assert.AreEqual(1, await db.ReplayHashAliases.CountAsync());
        db.ReplayRatings.Add(new() { ReplayId = id, RatingType = RatingType.All, AvgRating = 1100 });
        await db.SaveChangesAsync();
        var repository = new ReplayRepository(fixture.Factory, Mock.Of<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
            NullLogger<ReplayRepository>.Instance);
        var details = await repository.GetReplayDetails(alias);
        Assert.IsNotNull(details);
        Assert.AreEqual(hash, details.ReplayHash);
        Assert.AreEqual(1100, details.ReplayRatings.Single().AvgRating);
        Assert.AreEqual(1100, (await repository.GetReplayRatings(alias)).Single().AvgRating);
        Assert.AreEqual(1100, (await repository.GetReplayRating(alias))!.AvgRating);
        Assert.IsNotNull(await repository.GetReplaySpawnPositions(alias));
        CollectionAssert.AreEqual(payload.Payload, await repository.GetReplaySpawnPlayback(alias));
        var votes = new ReplayUserRatingService(fixture.Factory,
            Microsoft.Extensions.Options.Options.Create(new ReplayUserRatingOptions()), NullLogger<ReplayUserRatingService>.Instance);
        Assert.AreEqual(ReplayUserRatingSubmitStatus.Accepted, (await votes.SubmitRatingAsync(alias, "ip", 4)).Status);
        Assert.AreEqual(ReplayUserRatingSubmitStatus.CooldownActive, (await votes.SubmitRatingAsync(hash, "ip", 5)).Status);
        var next = CreateReplay("Direct Strike", 900, 200, dayOffset: 1);
        await disabled.InsertReplays([next]);
        Assert.AreEqual(next.ComputeHash(), (await repository.GetNextReplay(true, alias))!.ReplayHash);
    }

    [TestMethod]
    public async Task ConflictsStayIsolatedWithinBatchAndOnRetry()
    {
        await using var fixture = await Fixture.Create(options: new(true, true));
        var original = CreateReplay("Direct Strike", 800, 100);
        original.RandomSeed = 0;
        var conflicting = CreateReplay("Direct Strike", 900, 200);
        conflicting.Players[1].IsUploader = true;
        conflicting.RandomSeed = uint.MaxValue;
        var different = CreateReplay("Other", 800, 300, 1);
        var sidecar = new SpawnPlaybackEncodedSidecar([1, 2, 3], 3, 5, 1);
        List<ReplayImportDto> inputs = [new(original, null), new(conflicting, sidecar), new(different, null)];
        for (int i = 0; i < 2; i++)
        {
            var report = await fixture.Importer.ImportBatchAsync(inputs, "upload/123", default);
            Assert.AreEqual(1, report.Conflicts);
        }
        await using var db = await fixture.Factory.CreateDbContextAsync();
        var stored = await db.ByReplayHash(original.ComputeHash()).Include(r => r.Players).SingleAsync();
        Assert.AreEqual(0L, stored.RandomSeed);
        Assert.AreEqual(800, stored.Duration);
        Assert.IsFalse(stored.Players.Any(p => p.IsUploader));
        Assert.AreEqual(0, await db.ReplaySpawnPlaybacks.CountAsync());
        Assert.AreEqual("upload/123", (await db.ReplayImportConflicts.SingleAsync()).Source);
        await fixture.AssertIntact(2, 16);
    }

    [TestMethod]
    [DataRow(false, false, 2)]
    [DataRow(true, false, 2)]
    [DataRow(false, true, 1)]
    public async Task FallbackRequiresItsOwnSwitch(bool seeds, bool fallback, int count)
    {
        await using var fixture = await Fixture.Create(options: new(seeds, fallback));
        var a = CreateReplay("Direct Strike", 800, 100);
        var b = CreateReplay("Direct Strike", 810, 200);
        b.Gametime = a.Gametime.AddSeconds(-1);
        a.MiddleChanges = b.MiddleChanges = [1, 25, 45, 70];
        b.RandomSeed = 1234;
        await fixture.Importer.InsertReplays([a, b]);
        await fixture.Importer.InsertReplays([b, a]);
        await fixture.AssertIntact(count, count * 8);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.AreEqual(2 - count, await db.ReplayHashAliases.CountAsync());
        Assert.AreEqual(1, await db.Replays.CountAsync(r => r.RandomSeed == 1234));
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public async Task LegacyBuildFallbackPreservesStoredReplayAndRespectsSwitch(bool legacyFirst, bool merge)
    {
        await using var fixture = await Fixture.Create(options: new(MergeFallback: merge));
        var legacy = CreateReplay("Direct Strike", 800, 100);
        legacy.Version = "v2";
        legacy.BaseBuild = 0;
        var current = CreateReplay("Direct Strike", 800, 100);
        current.BaseBuild = 95841;
        current.Players[0].Race = Commander.Zerg;
        legacy.MiddleChanges = current.MiddleChanges = [1, 25, 45, 70];
        var (first, second) = legacyFirst ? (legacy, current) : (current, legacy);
        Assert.AreNotEqual(first.ComputeHash(), second.ComputeHash());

        await fixture.Importer.InsertReplays([first]);
        var report = await fixture.Importer.ImportBatchAsync([new(second, null)], "test", default);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.AreEqual(merge ? first.ComputeHash() : second.ComputeHash(), report.CanonicalHashes[second.ComputeHash()]);
        Assert.AreEqual(merge ? 1 : 2, await db.Replays.CountAsync());
        Assert.AreEqual(merge ? 1 : 0, await db.ReplayHashAliases.CountAsync());
        var stored = await db.Replays.SingleAsync(r => r.ReplayHash == first.ComputeHash());
        Assert.AreEqual(first.BaseBuild, stored.BaseBuild);
        Assert.AreEqual(first.Version, stored.Version);
        if (!merge)
        {
            var audit = new ReplayDuplicateAudit();
            await audit.ReadAsync(db, first.Gametime.Date, first.Gametime.Date.AddDays(1), default);
            Assert.AreEqual(1, audit.Counts["Fallback"]);
        }
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task LegacyTimingIsObservedButNeverMerged(bool legacyFirst, bool enableOtherRules)
    {
        await using var fixture = await Fixture.Create();
        var logger = new Mock<ILogger<ImportService>>();
        var importer = fixture.WithOptions(new(enableOtherRules, enableOtherRules), logger.Object);
        var legacy = CreateReplay("Direct Strike", 800, 100);
        legacy.Version = "v2";
        legacy.Gametime = legacy.Gametime.AddSeconds(-6);
        var current = CreateReplay("Direct Strike", 800, 100);
        current.BaseBuild = 95841;
        foreach (var replay in new[] { legacy, current })
        {
            replay.MiddleChanges = [1, 25, 45, 70];
            replay.Players[0].Refineries = [30, 180];
            replay.Players[2].TierUpgrades = [120, 300];
        }
        current.Players.Reverse();
        var (first, second) = legacyFirst ? (legacy, current) : (current, legacy);
        await importer.InsertReplays([first]);
        var report = await importer.ImportBatchAsync([new(second, null)], "test", default);
        Assert.IsTrue(logger.Invocations.Any(call => call.Method.Name == "Log"
            && call.Arguments[2]?.ToString()?.Contains("Replay candidate LegacyV2Timing") == true));
        Assert.AreEqual(second.ComputeHash(), report.CanonicalHashes[second.ComputeHash()]);
        await fixture.AssertIntact(2, 16);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.AreEqual(0, await db.ReplayHashAliases.CountAsync());

        var audit = new ReplayDuplicateAudit();
        await audit.ReadAsync(db, current.Gametime.Date, current.Gametime.Date.AddDays(1), default);
        Assert.AreEqual(1, audit.Counts["LegacyV2Timing"]);
        Assert.AreEqual(2, audit.Counts["Entries"]);
    }

    [TestMethod]
    public void CompetingMatchBeyondAuditBoundaryMakesLegacyTimingAmbiguous()
    {
        var current = CreateReplay("Direct Strike", 800, 100);
        current.BaseBuild = 95841;
        current.MiddleChanges = [1, 25, 45, 70];
        current.Players[0].Refineries = [30, 180];
        current.Players[1].TierUpgrades = [120, 300];
        var a = ReplayEvidence.From(current);
        var legacy = a with { Hash = "legacy", Build = null, End = a.End.AddSeconds(-5) };
        var later = a with { Hash = "later", End = a.End.AddSeconds(5) };
        var audit = new ReplayDuplicateAudit();
        audit.Compare([legacy, a, later], until: later.End);
        Assert.AreEqual(1, audit.Counts["Ambiguous"]);
        Assert.IsFalse(audit.Counts.ContainsKey("LegacyV2Timing"));
        Assert.IsFalse(audit.Counts.ContainsKey("Fallback"));
    }

    [TestMethod]
    public async Task LegacyAndModernCandidatesCannotBothClaimTheSameUpload()
    {
        await using var fixture = await Fixture.Create(options: new(MergeFallback: true));
        var legacy = CreateReplay("Direct Strike", 733, 100);
        legacy.Version = "v2";
        var modern = CreateReplay("Direct Strike", 733, 100);
        var upload = CreateReplay("Direct Strike", 733, 100);
        modern.BaseBuild = upload.BaseBuild = 92440;
        modern.Gametime = upload.Gametime.AddSeconds(-40);
        modern.Players[0].Race = upload.Players[0].Race = Commander.Zerg;
        legacy.MiddleChanges = modern.MiddleChanges = upload.MiddleChanges = [1, 25, 45, 70];

        await fixture.Importer.InsertReplays([legacy, modern]);
        await fixture.Importer.InsertReplays([upload]);
        await fixture.AssertIntact(3, 24);
    }

    [TestMethod]
    public async Task SeedlessRecordingCannotBridgeDistinctSeeds()
    {
        await using var fixture = await Fixture.Create(options: new(true, true));
        var a = CreateReplay("Direct Strike", 800, 100);
        var b = CreateReplay("Direct Strike", 810, 200);
        var c = CreateReplay("Direct Strike", 800, 300);
        a.RandomSeed = 10;
        c.RandomSeed = 11;
        a.MiddleChanges = b.MiddleChanges = c.MiddleChanges = [1, 25, 45, 70];
        b.Gametime = a.Gametime.AddSeconds(-1);
        c.Players[0].Race = Commander.Zerg;
        await fixture.Importer.InsertReplays([b, c, a]);
        await fixture.AssertIntact(3, 24);
    }

    [TestMethod]
    public async Task ConcurrentUploadsAndAliasesAreIdempotent()
    {
        await using var fixture = await Fixture.Create(options: new(true));
        var a = CreateReplay("Direct Strike", 800, 100);
        var b = CreateReplay("Direct Strike", 810, 200);
        b.Gametime = a.Gametime.AddSeconds(-1);
        a.RandomSeed = b.RandomSeed = 1234;
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => Task.Run(() =>
            fixture.Importer.InsertReplays([i % 2 == 0 ? a : b]))));
        await fixture.AssertIntact(1, 8);
        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.AreEqual(810, (await db.Replays.SingleAsync()).Duration);
        Assert.AreEqual(1, await db.ReplayHashAliases.CountAsync());
    }

    private sealed record UpgradeSnapshot(int Id, int? ReplayPlayerId, int UpgradeId, int Gameloop);

    private sealed class Fixture(SqliteConnection connection, ServiceProvider services) : IAsyncDisposable
    {
        public IDbContextFactory<DsstatsContext> Factory { get; } = services.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        public IImportService Importer { get; } = services.GetRequiredService<IImportService>();
        public ImportService WithOptions(ReplayMatchingOptions options, ILogger<ImportService>? logger = null)
            => ActivatorUtilities.CreateInstance<ImportService>(services, options, logger ?? NullLogger<ImportService>.Instance);

        public static async Task<Fixture> Create(bool legacyLinks = false, ReplayMatchingOptions? options = null)
        {
            var connection = new SqliteConnection("Filename=:memory:");
            await connection.OpenAsync();
            var registrations = new ServiceCollection();
            if (options != null) registrations.AddSingleton(options);
            var services = registrations.AddLogging()
                .AddDbContextFactory<DsstatsContext>(o => o.UseSqlite(connection,
                    options => options.MigrationsAssembly("dsstats.migrations.sqlite")))
                .AddSingleton(Mock.Of<IRatingService>())
                .AddSingleton<IImportService, ImportService>()
                .BuildServiceProvider();
            var fixture = new Fixture(connection, services);
            await using var context = await fixture.Factory.CreateDbContextAsync();
            await context.Database.MigrateAsync();
            if (legacyLinks)
            {
                await context.GetService<IMigrator>().MigrateAsync("20261205212145_PlayerReplayCounts");
                // Exercise legacy links with the current replay schema.
                await context.Database.ExecuteSqlRawAsync("""
                    ALTER TABLE Replays ADD COLUMN RandomSeed INTEGER NULL;
                    ALTER TABLE Replays ADD COLUMN RecordingDurationMs INTEGER NULL;
                    ALTER TABLE Replays ADD COLUMN GameStartTime TEXT NULL;
                    ALTER TABLE Replays ADD COLUMN GameStartTimeSource INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE Replays ADD COLUMN GameStartHash TEXT NULL;
                    """);
            }
            return fixture;
        }

        public async Task<UpgradeSnapshot[]> Upgrades(string replayHash)
        {
            await using var context = await Factory.CreateDbContextAsync();
            var upgrades = await context.ReplayPlayers.Where(p => p.Replay!.ReplayHash == replayHash)
                .SelectMany(p => p.Upgrades).OrderBy(u => u.PlayerUpgradeId)
                .Select(u => new UpgradeSnapshot(u.PlayerUpgradeId, EF.Property<int?>(u, "ReplayPlayerId"), u.UpgradeId, u.Gameloop))
                .ToArrayAsync();
            Assert.HasCount(8, upgrades);
            return upgrades;
        }

        public async Task<int> AddLink(string replayHash, int arcadeId)
        {
            await using var context = await Factory.CreateDbContextAsync();
            var replayId = await context.Replays.Where(x => x.ReplayHash == replayHash)
                .Select(x => x.ReplayId).SingleAsync();
            context.ArcadeReplays.Add(new() { ArcadeReplayId = arcadeId, BnetRecordId = arcadeId });
            var link = new ReplayArcadeMatch { ReplayId = replayId, ArcadeReplayId = arcadeId };
            context.ReplayArcadeMatches.Add(link);
            await context.SaveChangesAsync();
            return link.ReplayArcadeMatchId;
        }

        public async Task AssertLinks(params int[] expected)
        {
            await using var context = await Factory.CreateDbContextAsync();
            CollectionAssert.AreEquivalent(expected,
                await context.ReplayArcadeMatches.Select(x => x.ReplayArcadeMatchId).ToArrayAsync());
        }

        public async Task AssertDeleted(UpgradeSnapshot[] deleted)
        {
            await using var context = await Factory.CreateDbContextAsync();
            var ids = deleted.Select(x => x.Id).ToArray();
            Assert.AreEqual(0, await context.PlayerUpgrades.CountAsync(u => ids.Contains(u.PlayerUpgradeId)),
                "Discarded upgrades must be deleted, not detached from their replay players.");
        }

        public async Task AssertIntact(int replays, int upgrades)
        {
            await using var context = await Factory.CreateDbContextAsync();
            Assert.AreEqual(replays, await context.Replays.CountAsync());
            Assert.AreEqual(replays * 4, await context.ReplayPlayers.CountAsync());
            Assert.AreEqual(upgrades, await context.PlayerUpgrades.CountAsync());
            Assert.AreEqual(0, await context.PlayerUpgrades.CountAsync(u =>
                !context.ReplayPlayers.Any(p => p.ReplayPlayerId == EF.Property<int?>(u, "ReplayPlayerId"))),
                "Every surviving upgrade must still belong to a replay player.");
            Assert.AreEqual(2, await context.Upgrades.CountAsync(), "Shared upgrade definitions must survive deduplication.");
        }

        public async ValueTask DisposeAsync()
        {
            await services.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private static ReplayDto CreateReplay(string title, int duration, int upgradeGameloop, int dayOffset = 0) => new()
    {
        Title = title,
        Version = "5.0.14",
        GameMode = GameMode.Standard,
        RegionId = 1,
        Gametime = new DateTime(2026, 5, 23, 12, 0, 0, DateTimeKind.Utc).AddDays(dayOffset),
        Duration = duration,
        WinnerTeam = 1,
        Players = Enumerable.Range(1, 4).Select(pos => new ReplayPlayerDto
        {
            Name = $"Player{pos}",
            Race = Commander.Terran,
            SelectedRace = Commander.Terran,
            GamePos = pos,
            TeamId = pos <= 2 ? 1 : 2,
            Result = pos <= 2 ? PlayerResult.Win : PlayerResult.Los,
            Duration = duration,
            Player = new() { Name = $"Player{pos}", ToonId = new() { Region = 1, Realm = 1, Id = pos } },
            Upgrades =
            [
                new() { Name = "TerranInfantryWeaponsLevel1", Gameloop = upgradeGameloop + pos },
                new() { Name = "TerranInfantryArmorsLevel1", Gameloop = upgradeGameloop + pos + 100 }
            ]
        }).ToList()
    };
}
