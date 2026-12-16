using dsstats.api.Services;
using dsstats.db;
using dsstats.dbServices;
using dsstats.shared;
using dsstats.shared.Interfaces;
using dsstats.shared.Upload;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Threading.Channels;

namespace dsstats.tests;

[TestClass]
public sealed partial class SpawnPlaybackUploadServiceTests
{
    private static readonly JsonSerializerOptions UploadJsonOptions = new(JsonSerializerDefaults.Web);

    [TestMethod]
    public async Task SaveReplay_StampsApiDecoderVersion()
    {
        var tempDirectory = CreateTempDirectory();
        await using var fixture = await UploadFixture.Create(tempDirectory, Mock.Of<IImportService>());
        try
        {
            var result = await fixture.UploadService.SaveReplay(
                Guid.NewGuid(),
                CreateFormFile("replay", [1, 2, 3, 4]));

            Assert.IsTrue(result.Success, result.Error);
            await using var context = await fixture.ContextFactory.CreateDbContextAsync();
            var dbJob = await context.ReplayUploadJobs.SingleAsync();
            var apiVersion = ReplayDecoderVersion.GetReleaseVersion(typeof(UploadService).Assembly);
            Assert.AreEqual(
                ReplayDecoderVersion.Format(ReplayDecoderSource.Api, apiVersion),
                dbJob.Version);
            Assert.AreEqual(ReplayDecoderSource.Api, dbJob.DecoderSource);
            Assert.AreEqual(apiVersion.ToString(3), dbJob.DecoderVersion);
        }
        finally
        {
            DeleteTempDirectory(tempDirectory);
        }
    }

    [TestMethod]
    public async Task ProcessSpawnPlaybackUploadAsync_SingleReplayStoresPackageAndQueuesJob()
    {
        var tempDirectory = CreateTempDirectory();
        await using var fixture = await UploadFixture.Create(tempDirectory, Mock.Of<IImportService>());
        try
        {
            var replay = CreateReplay("Direct Strike", 900);
            var sidecarPayload = new byte[] { 1, 2, 3, 4 };

            var result = await fixture.UploadService.ProcessSpawnPlaybackUploadAsync(
                JsonSerializer.Serialize(replay, UploadJsonOptions),
                CreateFormFile("sidecar", sidecarPayload),
                SpawnPlaybackSidecarCodec.FormatVersion,
                SpawnPlaybackCompression.GZip,
                sidecarPayload.Length,
                uncompressedLength: 16,
                unitCount: 1,
                CancellationToken.None);

            Assert.IsTrue(result.Success, result.Error);
            Assert.AreEqual(replay.ComputeHash(), result.ReplayHash);

            Assert.IsTrue(await fixture.UploadChannel.Reader.WaitToReadAsync(CancellationToken.None));
            Assert.IsTrue(fixture.UploadChannel.Reader.TryRead(out var queuedJob));
            Assert.IsTrue(Directory.Exists(queuedJob.BlobFilePath));
            Assert.IsTrue(File.Exists(Path.Combine(queuedJob.BlobFilePath, "request.json.gz")));
            Assert.IsTrue(File.Exists(Path.Combine(queuedJob.BlobFilePath, "manifest.json")));
            Assert.AreEqual(1, Directory.GetFiles(queuedJob.BlobFilePath, "*.sidecar").Length);

            await using var context = await fixture.ContextFactory.CreateDbContextAsync();
            var dbJob = await context.UploadJobs.SingleAsync();
            Assert.AreEqual(queuedJob.UploadJobId, dbJob.UploadJobId);
            Assert.AreEqual(string.Empty, dbJob.Version);
            Assert.AreEqual(ReplayDecoderSource.Maui, dbJob.DecoderSource);
            Assert.AreEqual(ReplayDecoderVersion.UnknownVersion, dbJob.DecoderVersion);
            Assert.IsNull(dbJob.FinishedAt);
            Assert.AreEqual(string.Empty, dbJob.Error);
        }
        finally
        {
            DeleteTempDirectory(tempDirectory);
        }
    }

    [TestMethod]
    public async Task ProcessSpawnPlaybackUploadAsync_SingleReplayRejectsInvalidRequestsWithoutQueueing()
    {
        var tempDirectory = CreateTempDirectory();
        await using var fixture = await UploadFixture.Create(tempDirectory, Mock.Of<IImportService>());
        try
        {
            var replay = CreateReplay("Direct Strike", 900);
            var replayJson = JsonSerializer.Serialize(replay, UploadJsonOptions);
            var sidecar = CreateFormFile("sidecar", [1, 2, 3, 4]);

            var invalidReplay = await fixture.UploadService.ProcessSpawnPlaybackUploadAsync(
                "{",
                sidecar,
                SpawnPlaybackSidecarCodec.FormatVersion,
                SpawnPlaybackCompression.GZip,
                compressedLength: 4,
                uncompressedLength: 16,
                unitCount: 1,
                CancellationToken.None);
            Assert.IsFalse(invalidReplay.Success);
            Assert.AreEqual("Invalid replay payload.", invalidReplay.Error);

            var mismatchedLength = await fixture.UploadService.ProcessSpawnPlaybackUploadAsync(
                replayJson,
                sidecar,
                SpawnPlaybackSidecarCodec.FormatVersion,
                SpawnPlaybackCompression.GZip,
                compressedLength: 5,
                uncompressedLength: 16,
                unitCount: 1,
                CancellationToken.None);
            Assert.IsFalse(mismatchedLength.Success);
            Assert.AreEqual("Sidecar compressed length does not match payload length.", mismatchedLength.Error);

            var invalidMetadata = await fixture.UploadService.ProcessSpawnPlaybackUploadAsync(
                replayJson,
                sidecar,
                formatVersion: 0,
                compression: SpawnPlaybackCompression.GZip,
                compressedLength: 4,
                uncompressedLength: 16,
                unitCount: 1,
                CancellationToken.None);
            Assert.IsFalse(invalidMetadata.Success);
            Assert.AreEqual("Invalid sidecar metadata.", invalidMetadata.Error);

            var unsupportedCompression = await fixture.UploadService.ProcessSpawnPlaybackUploadAsync(
                replayJson,
                sidecar,
                SpawnPlaybackSidecarCodec.FormatVersion,
                (SpawnPlaybackCompression)255,
                compressedLength: 4,
                uncompressedLength: 16,
                unitCount: 1,
                CancellationToken.None);
            Assert.IsFalse(unsupportedCompression.Success);
            Assert.AreEqual("Unsupported sidecar compression.", unsupportedCompression.Error);

            await using var context = await fixture.ContextFactory.CreateDbContextAsync();
            Assert.AreEqual(0, await context.UploadJobs.CountAsync());
            Assert.IsFalse(fixture.UploadChannel.Reader.TryRead(out _));
        }
        finally
        {
            DeleteTempDirectory(tempDirectory);
        }
    }

    [TestMethod]
    public async Task ProcessSpawnPlaybackUploadAsync_StoresPackageAndQueuesJob()
    {
        var tempDirectory = CreateTempDirectory();
        await using var fixture = await UploadFixture.Create(tempDirectory, Mock.Of<IImportService>());
        try
        {
            var replay = CreateReplay("Direct Strike", 900);
            var sidecarPayload = new byte[] { 1, 2, 3, 4 };
            var request = CreateUploadRequestFile(CreateUploadRequest(replay));
            var manifest = CreateManifestJson(replay, sidecarPayload.Length);
            var files = CreateFormFiles(request, CreateFormFile("sidecar-0", sidecarPayload));

            var result = await fixture.UploadService.ProcessSpawnPlaybackUploadAsync(
                request,
                manifest,
                files,
                CancellationToken.None);

            Assert.IsTrue(result.Success, result.Error);
            CollectionAssert.AreEqual(new[] { replay.ComputeHash() }, result.ReplayHashes);

            Assert.IsTrue(await fixture.UploadChannel.Reader.WaitToReadAsync(CancellationToken.None));
            Assert.IsTrue(fixture.UploadChannel.Reader.TryRead(out var queuedJob));
            Assert.IsTrue(Directory.Exists(queuedJob.BlobFilePath));
            Assert.IsTrue(File.Exists(Path.Combine(queuedJob.BlobFilePath, "request.json.gz")));
            Assert.IsTrue(File.Exists(Path.Combine(queuedJob.BlobFilePath, "manifest.json")));
            Assert.AreEqual(1, Directory.GetFiles(queuedJob.BlobFilePath, "*.sidecar").Length);

            await using var context = await fixture.ContextFactory.CreateDbContextAsync();
            var dbJob = await context.UploadJobs.SingleAsync();
            Assert.AreEqual(queuedJob.UploadJobId, dbJob.UploadJobId);
            Assert.AreEqual("test", dbJob.Version);
            Assert.AreEqual(ReplayDecoderSource.Maui, dbJob.DecoderSource);
            Assert.AreEqual("test", dbJob.DecoderVersion);
            Assert.IsNull(dbJob.FinishedAt);
            Assert.AreEqual(string.Empty, dbJob.Error);
        }
        finally
        {
            DeleteTempDirectory(tempDirectory);
        }
    }

    [TestMethod]
    public async Task ProcessSpawnPlaybackUploadAsync_RejectsInvalidRequestsWithoutQueueing()
    {
        var tempDirectory = CreateTempDirectory();
        await using var fixture = await UploadFixture.Create(tempDirectory, Mock.Of<IImportService>());
        try
        {
            var replay = CreateReplay("Direct Strike", 900);
            var validRequest = CreateUploadRequestFile(CreateUploadRequest(replay));
            var validManifest = CreateManifestJson(replay, 4);
            var validFiles = CreateFormFiles(validRequest, CreateFormFile("sidecar-0", [1, 2, 3, 4]));

            var missingRequest = await fixture.UploadService.ProcessSpawnPlaybackUploadAsync(
                null,
                validManifest,
                new FormFileCollection(),
                CancellationToken.None);
            Assert.IsFalse(missingRequest.Success);
            Assert.AreEqual("Invalid replay payload.", missingRequest.Error);

            var invalidGzip = await fixture.UploadService.ProcessSpawnPlaybackUploadAsync(
                CreateFormFile("request", [1, 2, 3]),
                validManifest,
                validFiles,
                CancellationToken.None);
            Assert.IsFalse(invalidGzip.Success);
            Assert.AreEqual("Invalid replay payload gzip stream.", invalidGzip.Error);

            var missingManifest = await fixture.UploadService.ProcessSpawnPlaybackUploadAsync(
                validRequest,
                null,
                validFiles,
                CancellationToken.None);
            Assert.IsFalse(missingManifest.Success);
            Assert.AreEqual("Missing sidecar manifest.", missingManifest.Error);

            var duplicatePayload = await fixture.UploadService.ProcessSpawnPlaybackUploadAsync(
                CreateUploadRequestFile(CreateUploadRequest(replay)),
                validManifest,
                CreateFormFiles(
                    CreateUploadRequestFile(CreateUploadRequest(replay)),
                    CreateFormFile("sidecar-0", [1]),
                    CreateFormFile("sidecar-0", [2])),
                CancellationToken.None);
            Assert.IsFalse(duplicatePayload.Success);
            Assert.AreEqual("Duplicate sidecar payload.", duplicatePayload.Error);

            await using var context = await fixture.ContextFactory.CreateDbContextAsync();
            Assert.AreEqual(0, await context.UploadJobs.CountAsync());
            Assert.IsFalse(fixture.UploadChannel.Reader.TryRead(out _));
        }
        finally
        {
            DeleteTempDirectory(tempDirectory);
        }
    }

    [TestMethod]
    public async Task UploadProcessingService_ImportsDirectoryBackedSpawnPlaybackBatchPackage()
    {
        var tempDirectory = CreateTempDirectory();
        await using var serviceProvider = BuildServiceProvider(out var connection);
        await using var fixture = await UploadFixture.Create(
            tempDirectory,
            serviceProvider.GetRequiredService<IImportService>(),
            serviceProvider.GetRequiredService<IDbContextFactory<DsstatsContext>>());
        var worker = new UploadProcessingService(
            NullLogger<UploadProcessingService>.Instance,
            fixture.ContextFactory,
            fixture.UploadChannel,
            serviceProvider.GetRequiredService<IImportService>());

        try
        {
            var replay = CreateReplay("Direct Strike", 900);
            replay.RandomSeed = uint.MaxValue;
            var sidecarPayload = new byte[] { 5, 6, 7, 8 };
            var request = CreateUploadRequestFile(CreateUploadRequest(replay));
            var manifest = CreateManifestJson(replay, sidecarPayload.Length);

            var result = await fixture.UploadService.ProcessSpawnPlaybackUploadAsync(
                request,
                manifest,
                CreateFormFiles(request, CreateFormFile("sidecar-0", sidecarPayload)),
                CancellationToken.None);
            Assert.IsTrue(result.Success, result.Error);

            Assert.IsTrue(fixture.UploadChannel.Reader.TryRead(out _));
            await worker.StartAsync(CancellationToken.None);

            var job = await WaitForFinishedJob(fixture.ContextFactory);
            Assert.IsNull(job.Error);

            await using var context = await fixture.ContextFactory.CreateDbContextAsync();
            Assert.AreEqual(replay.RandomSeed, (await context.Replays.SingleAsync()).RandomSeed);
            var stored = await context.ReplaySpawnPlaybacks.SingleAsync();
            CollectionAssert.AreEqual(sidecarPayload, stored.Payload);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
            await connection.DisposeAsync();
            DeleteTempDirectory(tempDirectory);
        }
    }

    [TestMethod]
    public async Task UploadProcessingService_ImportsDirectoryBackedSingleSpawnPlaybackPackage()
    {
        var tempDirectory = CreateTempDirectory();
        await using var serviceProvider = BuildServiceProvider(out var connection);
        await using var fixture = await UploadFixture.Create(
            tempDirectory,
            serviceProvider.GetRequiredService<IImportService>(),
            serviceProvider.GetRequiredService<IDbContextFactory<DsstatsContext>>());
        var worker = new UploadProcessingService(
            NullLogger<UploadProcessingService>.Instance,
            fixture.ContextFactory,
            fixture.UploadChannel,
            serviceProvider.GetRequiredService<IImportService>());

        try
        {
            var replay = CreateReplay("Direct Strike", 900);
            var sidecarPayload = new byte[] { 5, 6, 7, 8 };

            var result = await fixture.UploadService.ProcessSpawnPlaybackUploadAsync(
                JsonSerializer.Serialize(replay, UploadJsonOptions),
                CreateFormFile("sidecar", sidecarPayload),
                SpawnPlaybackSidecarCodec.FormatVersion,
                SpawnPlaybackCompression.GZip,
                sidecarPayload.Length,
                uncompressedLength: 16,
                unitCount: 1,
                CancellationToken.None);
            Assert.IsTrue(result.Success, result.Error);

            Assert.IsTrue(fixture.UploadChannel.Reader.TryRead(out _));
            await worker.StartAsync(CancellationToken.None);

            var job = await WaitForFinishedJob(fixture.ContextFactory);
            Assert.IsNull(job.Error);

            await using var context = await fixture.ContextFactory.CreateDbContextAsync();
            Assert.AreEqual(1, await context.Replays.CountAsync());
            var stored = await context.ReplaySpawnPlaybacks.SingleAsync();
            CollectionAssert.AreEqual(sidecarPayload, stored.Payload);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
            await connection.DisposeAsync();
            DeleteTempDirectory(tempDirectory);
        }
    }

    [TestMethod]
    public Task SixPlayersAndTwoObserversInDifferentTimeZonesStoreOneReplay()
        => VerifyMatchUploads(new(), earlyLeaver: false, leaverFirst: false);

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task SeededUploadsKeepOneCompleteReplayWhenPlayerLeavesFiveMinutesEarly(bool leaverFirst)
        => VerifyMatchUploads(new(MergeSeeded: true), earlyLeaver: true, leaverFirst);

    private static async Task VerifyMatchUploads(ReplayMatchingOptions matching, bool earlyLeaver, bool leaverFirst)
    {
        var tempDirectory = CreateTempDirectory();
        await using var services = BuildServiceProvider(out var connection, matching);
        await using var keepAlive = connection;
        var importer = services.GetRequiredService<IImportService>();
        await using var fixture = await UploadFixture.Create(tempDirectory, importer,
            services.GetRequiredService<IDbContextFactory<DsstatsContext>>());
        using var worker = new UploadProcessingService(NullLogger<UploadProcessingService>.Instance,
            fixture.ContextFactory, fixture.UploadChannel, importer);
        try
        {
            // Toon 1 is the potential leaver. Toons 7 and 8 only observe.
            int[] order = leaverFirst ? [1, 7, 2, 3, 4, 5, 6, 8] : [7, 2, 3, 4, 5, 6, 8, 1];
            double[] utcOffsetHours = [-8, -5, 0, 1, 5.5, 9, 10, -3];
            List<string> hashes = [];
            int lastJobId = 0;
            foreach (var toon in order)
            {
                var replay = CreateMatchRecording(earlyLeaver, truncated: earlyLeaver && toon == 1);
                hashes.Add(await UploadRecording(fixture.UploadService, replay, toon, TimeSpan.FromHours(utcOffsetHours[toon - 1])));

                if (hashes.Count == 1)
                {
                    // The worker requeues unfinished jobs on startup.
                    Assert.IsTrue(fixture.UploadChannel.Reader.TryRead(out _));
                    await worker.StartAsync(default);
                }
                var job = await WaitForFinishedJob(fixture.ContextFactory, lastJobId);
                Assert.IsNull(job.Error, job.Error);
                lastJobId = job.UploadJobId;
            }

            await using var db = await fixture.ContextFactory.CreateDbContextAsync();
            var jobs = await db.UploadJobs.ToListAsync();
            Assert.HasCount(8, jobs);
            Assert.AreEqual(8, jobs.Select(j => j.PlayerIds.Single()).Distinct().Count());
            Assert.AreEqual(0, await db.ReplayImportConflicts.CountAsync());
            Assert.AreEqual(earlyLeaver ? 2 : 1, hashes.Distinct().Count());
            Assert.AreEqual(1, await db.Replays.CountAsync());
            var stored = await db.Replays.Include(r => r.Players).Include(r => r.SpawnPlayback).SingleAsync();
            var full = CreateMatchRecording(earlyLeaver, truncated: false);
            Assert.AreEqual(hashes[0], stored.ReplayHash);
            Assert.AreEqual(full.Gametime, stored.Gametime);
            Assert.AreEqual(full.Duration, stored.Duration);
            Assert.AreEqual(full.WinnerTeam, stored.WinnerTeam);
            CollectionAssert.AreEqual(full.MiddleChanges, stored.MiddleChanges);
            CollectionAssert.AreEquivalent(full.Players.Select(p => p.Name).ToArray(),
                stored.Players.Select(p => p.Name).ToArray());
            Assert.IsTrue(stored.Players.All(p => p.IsUploader));
            Assert.AreEqual(earlyLeaver ? 600 : 900, stored.Players.Single(p => p.GamePos == 1).Duration);
            Assert.IsNotNull(stored.SpawnPlayback);
            var playback = SpawnPlaybackSidecarCodec.Decode(stored.SpawnPlayback.Payload, stored.SpawnPlayback.Compression);
            Assert.AreEqual((int)(full.Duration * 22.4), playback.DurationGameloop);
            CollectionAssert.AreEquivalent(hashes.Where(h => h != stored.ReplayHash).Distinct().ToArray(),
                await db.ReplayHashAliases.Where(a => a.ReplayId == stored.ReplayId).Select(a => a.Hash).ToArrayAsync());
        }
        finally
        {
            await worker.StopAsync(default);
            DeleteTempDirectory(tempDirectory);
        }
    }

    private static async Task<string> UploadRecording(UploadService service, ReplayDto replay, int toon, TimeSpan offset)
    {
        var uploader = new RequestNames
        {
            Name = toon <= 6 ? $"Player{toon}" : $"Observer{toon}",
            RegionId = 1, RealmId = 1, ToonId = toon
        };
        replay.SetUploader([uploader.ToToonIdDto()]);
        var request = CreateUploadRequestFile(new()
        {
            AppGuid = Guid.NewGuid(),
            AppVersion = "ma3.2.0",
            RequestNames = [uploader],
            Replays = [replay]
        }, offset);
        var playback = SpawnPlaybackSidecarCodec.EncodeWithMetadata(new(
            DurationGameloop: (int)(replay.Duration * 22.4),
            StepGameloops: 112,
            Players: [new(2, [new(1, "Marine", 3, 1120, 165, 174, null, null, null, [])])],
            Snapshots: []));
        var result = await service.ProcessSpawnPlaybackUploadAsync(
            request, CreateManifestJson(replay, playback),
            CreateFormFiles(request, CreateFormFile("sidecar-0", playback.Payload)), default);
        Assert.IsTrue(result.Success, result.Error);
        var hash = result.ReplayHashes.Single();
        Assert.AreEqual(replay.ComputeHash(), hash);
        return hash;
    }

    private static ReplayDto CreateMatchRecording(bool earlyLeaver, bool truncated)
    {
        var replay = CreateReplay("Direct Strike", truncated ? 600 : 900);
        replay.RandomSeed = 123456;
        replay.BaseBuild = 95841;
        replay.Gametime = new DateTime(2026, 5, 23, 23, 50, 0, DateTimeKind.Utc).AddSeconds(replay.Duration);
        replay.MiddleChanges = truncated ? [1, 1120, 4500, 9000] : [1, 1120, 4500, 9000, 18000];
        replay.WinnerTeam = truncated ? 0 : 1;
        replay.Players = Enumerable.Range(1, 6).Select(CreatePlayer).ToList();
        foreach (var player in replay.Players)
        {
            player.TeamId = player.GamePos <= 3 ? 1 : 2;
            player.Duration = earlyLeaver && player.GamePos == 1 ? 600 : replay.Duration;
            player.Result = truncated ? PlayerResult.None : player.TeamId == 1 ? PlayerResult.Win : PlayerResult.Los;
        }
        return replay;
    }

    private static ServiceProvider BuildServiceProvider(out SqliteConnection connection, ReplayMatchingOptions? matching = null)
    {
        var services = new ServiceCollection();
        // Keep the database alive while the worker and polling contexts open independent connections.
        var connectionString = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        var localConnection = new SqliteConnection(connectionString);
        localConnection.Open();
        connection = localConnection;

        services.AddDbContextFactory<DsstatsContext>(o => o.UseSqlite(connectionString, options =>
        {
            options.MigrationsAssembly("dsstats.migrations.sqlite");
        }));
        services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContext());
        services.AddSingleton(Mock.Of<IRatingService>());
        if (matching != null) services.AddSingleton(matching);
        services.AddSingleton<IImportService, ImportService>();
        services.AddLogging();

        var serviceProvider = services.BuildServiceProvider();
        using var scope = serviceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DsstatsContext>();
        context.Database.EnsureDeleted();
        context.Database.Migrate();
        return serviceProvider;
    }

    private static async Task<UploadJob> WaitForFinishedJob(IDbContextFactory<DsstatsContext> contextFactory, int afterJobId = 0)
    {
        for (var i = 0; i < 100; i++)
        {
            await using var context = await contextFactory.CreateDbContextAsync();
            var job = await context.UploadJobs.SingleOrDefaultAsync(j => j.UploadJobId > afterJobId);
            if (job?.FinishedAt is not null)
            {
                return job;
            }

            await Task.Delay(50);
        }

        Assert.Fail("Timed out waiting for upload job to finish.");
        throw new UnreachableException();
    }

    private static UploadRequestDto CreateUploadRequest(ReplayDto replay)
    {
        return new()
        {
            AppGuid = Guid.NewGuid(),
            AppVersion = "test",
            Replays = [replay],
        };
    }

    private static ReplayDto CreateReplay(string title, int duration)
    {
        return new()
        {
            Title = title,
            Version = "5.0.14",
            GameMode = GameMode.Standard,
            RegionId = 1,
            Gametime = new DateTime(2026, 5, 23, 12, 0, 0, DateTimeKind.Utc),
            Duration = duration,
            WinnerTeam = 1,
            Players =
            [
                CreatePlayer(1),
                CreatePlayer(2),
                CreatePlayer(3),
                CreatePlayer(4)
            ]
        };
    }

    private static ReplayPlayerDto CreatePlayer(int gamePos)
    {
        return new()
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
                    Id = gamePos
                }
            }
        };
    }

    private static string CreateManifestJson(ReplayDto replay, int payloadLength)
        => CreateManifestJson(replay, new SpawnPlaybackEncodedSidecar([], payloadLength, 16, 1,
            Compression: SpawnPlaybackCompression.GZip));

    private static string CreateManifestJson(ReplayDto replay, SpawnPlaybackEncodedSidecar playback)
    {
        SpawnPlaybackUploadManifestEntryDto[] manifest =
        [
            new()
            {
                ReplayHash = replay.ComputeHash(),
                PartName = "sidecar-0",
                FormatVersion = playback.FormatVersion,
                Compression = playback.Compression,
                CompressedLength = playback.CompressedLength,
                UncompressedLength = playback.UncompressedLength,
                UnitCount = playback.UnitCount,
            }
        ];
        return JsonSerializer.Serialize(manifest, UploadJsonOptions);
    }

    private static IFormFile CreateUploadRequestFile(UploadRequestDto request, TimeSpan? offset = null)
    {
        var json = JsonSerializer.SerializeToNode(request, UploadJsonOptions)!;
        if (offset.HasValue)
        {
            // Preserve the uploader's actual UTC offset on the wire, including across midnight.
            json["replays"]![0]!["gametime"] = new DateTimeOffset(request.Replays.Single().Gametime).ToOffset(offset.Value);
        }
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            JsonSerializer.Serialize(gzip, json, UploadJsonOptions);
        }

        return CreateFormFile("request", compressed.ToArray(), "request.json.gz");
    }

    private static FormFileCollection CreateFormFiles(IFormFile request, params IFormFile[] sidecars)
    {
        var files = new FormFileCollection
        {
            request
        };

        foreach (var sidecar in sidecars)
        {
            files.Add(sidecar);
        }

        return files;
    }

    private static IFormFile CreateFormFile(string name, byte[] content, string? fileName = null)
    {
        return new FormFile(new MemoryStream(content), 0, content.Length, name, fileName ?? name)
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/octet-stream",
        };
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "dsstats-upload-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private sealed class UploadFixture : IAsyncDisposable
    {
        private readonly ServiceProvider? serviceProvider;

        private UploadFixture(
            string tempDirectory,
            IImportService importService,
            IDbContextFactory<DsstatsContext> contextFactory,
            ServiceProvider? serviceProvider)
        {
            this.serviceProvider = serviceProvider;
            ContextFactory = contextFactory;
            UploadChannel = Channel.CreateUnbounded<UploadJob>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
            });
            ReplayChannel = Channel.CreateUnbounded<ReplayUploadJob>();
            UploadService = new(
                ContextFactory,
                UploadChannel,
                ReplayChannel,
                importService,
                Options.Create(new UploadStorageOptions
                {
                    BlobBaseDir = tempDirectory,
                    ReplayBaseDir = tempDirectory,
                }),
                NullLogger<UploadService>.Instance);
        }

        public IDbContextFactory<DsstatsContext> ContextFactory { get; }
        public Channel<UploadJob> UploadChannel { get; }
        public Channel<ReplayUploadJob> ReplayChannel { get; }
        public UploadService UploadService { get; }

        public static async Task<UploadFixture> Create(
            string tempDirectory,
            IImportService importService,
            IDbContextFactory<DsstatsContext>? contextFactory = null)
        {
            if (contextFactory is not null)
            {
                return new(tempDirectory, importService, contextFactory, null);
            }

            var services = new ServiceCollection();
            var connection = new SqliteConnection("Filename=:memory:");
            await connection.OpenAsync();
            services.AddSingleton(connection);
            services.AddDbContextFactory<DsstatsContext>(o => o.UseSqlite(connection, options =>
            {
                options.MigrationsAssembly("dsstats.migrations.sqlite");
            }));

            var serviceProvider = services.BuildServiceProvider();
            var factory = serviceProvider.GetRequiredService<IDbContextFactory<DsstatsContext>>();
            await using var context = await factory.CreateDbContextAsync();
            await context.Database.EnsureDeletedAsync();
            await context.Database.MigrateAsync();
            return new(tempDirectory, importService, factory, serviceProvider);
        }

        public async ValueTask DisposeAsync()
        {
            if (serviceProvider is not null)
            {
                var connection = serviceProvider.GetRequiredService<SqliteConnection>();
                await connection.DisposeAsync();
                await serviceProvider.DisposeAsync();
            }
        }
    }
}
