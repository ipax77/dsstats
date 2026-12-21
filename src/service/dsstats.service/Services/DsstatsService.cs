using dsstats.db;
using dsstats.decode.Discovery;
using dsstats.dbServices;
using dsstats.parser;
using dsstats.service.Models;
using dsstats.shared;
using dsstats.shared.Upload;
using Microsoft.Extensions.Options;
using s2protocol.NET;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Threading.Channels;

namespace dsstats.service.Services;

internal sealed partial class DsstatsService(IServiceScopeFactory scopeFactory,
                                    IHttpClientFactory httpClientFactory,
                                    IOptions<DsstatsConfig> dsstatsConfig,
                                    ILogger<DsstatsService> logger) : IDisposable
{
    private const int ImportBatchSize = 25;
    private const int DecodeBacklogCapacity = 4;
    private const int MaxDecodeParallelism = 4;

    public static readonly string appFolder = DsstatsServicePaths.AppFolder;

    private static readonly string configFile = DsstatsServicePaths.ConfigFile;
    private readonly ReplayDecoder _replayDecoder = new();
    private readonly ReplayDecoderOptions _decoderOptions = new()
    {
        Initdata = true,
        Details = true,
        Metadata = true,
        GameEvents = true,
        MessageEvents = false,
        TrackerEvents = true,
        AttributeEvents = false,
    };
    private readonly SemaphoreSlim _dbSemaphore = new(1, 1);
    private int _startupLogged;
    internal static readonly Version CurrentVersion =
        ReplayDecoderVersion.GetReleaseVersion(typeof(DsstatsService).Assembly);
    internal static readonly string UploadVersion =
        ReplayDecoderVersion.Format(ReplayDecoderSource.Service, CurrentVersion);

    public async Task StartImportAsync(CancellationToken token)
    {
        var config = await GetConfig(token);
        if (!config.AutoDecode)
        {
            logger.LogWarning("Auto decode is disabled in {ConfigFile}.", configFile);
            return;
        }

        try
        {
            await DiscoverProfiles(config, token);
            LogStartupStateOnce(config);
            var discovery = await GetToDoReplayPaths(config, token);
            foreach (var issue in discovery.Issues)
                logger.LogWarning("Cannot scan {Path}: {Reason}", issue.Path, issue.Reason);
            if (discovery.ReplayPaths.Count == 0)
            {
                // Re-enabled profiles and earlier upload failures may have pending rows.
                if (config.UploadCredential) await Upload(config, token);
                return;
            }
            Stopwatch sw = Stopwatch.StartNew();
            var channel = Channel.CreateBounded<ReplayImportDto>(
            new BoundedChannelOptions(DecodeBacklogCapacity)
            {
                SingleWriter = false,
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait
            });

            var decodeTask = DecodeToChannelAsync(config, discovery.ReplayPaths, channel.Writer, token);
            var importTask = ImportFromChannelAsync(channel.Reader, token);

            await Task.WhenAll(decodeTask, importTask);
            var importedCount = await importTask;

            var uploadedCount = await Upload(config, token);
            sw.Stop();
            logger.LogWarning(
                "Decoded {DecodedCount} replay(s), imported {ImportedCount}, uploaded {UploadedCount} in {Elapsed}.",
                discovery.ReplayPaths.Count,
                importedCount,
                uploadedCount,
                sw.Elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            logger.LogError("Failed decoding replays: {error}", ex.Message);
        }
    }

    private async Task DecodeToChannelAsync(
        AppOptions config,
        IReadOnlyCollection<string> replayPaths,
        ChannelWriter<ReplayImportDto> writer,
        CancellationToken ct)
    {
        try
        {
            var uploaders = GetToonIds(config);
            var decodeDegree = GetDecodeDegreeOfParallelism(config);
            await Parallel.ForEachAsync(
                replayPaths,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = decodeDegree,
                    CancellationToken = ct
                },
                async (replayPath, token) =>
                {
                    var result = await DecodeReplayImportAsync(replayPath, uploaders, token);
                    if (result.Import is null)
                    {
                        logger.LogWarning("Failed decoding replay {replay}: {error}", replayPath, result.Error);
                        return;
                    }

                    await writer.WriteAsync(result.Import, token);
                });
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private async Task<DecodeReplayResult> DecodeReplayImportAsync(
        string replayPath,
        List<ToonIdDto> uploaders,
        CancellationToken ct)
    {
        try
        {
            var sc2Replay = await _replayDecoder.DecodeAsync(replayPath, _decoderOptions, ct);
            if (sc2Replay is null)
            {
                return new(null, "failed decoding");
            }

            var replayImport = DsstatsParser.ParseReplayImport(
                sc2Replay,
                spawnPlaybackEncoder: sidecar => SpawnPlaybackSidecarCodec.EncodeWithMetadata(
                    sidecar,
                    CompressionLevel.Fastest));

            replayImport.Replay.FileName = replayPath;
            replayImport.Replay.SetUploader(uploaders);
            return new(replayImport, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new(null, ex.Message);
        }
    }

    private async Task<int> ImportFromChannelAsync(
        ChannelReader<ReplayImportDto> reader,
        CancellationToken ct)
    {
        var batch = new List<ReplayImportDto>(ImportBatchSize);
        var importedCount = 0;

        try
        {
            await foreach (var replayImport in reader.ReadAllAsync(ct))
            {
                batch.Add(replayImport);

                if (batch.Count >= ImportBatchSize)
                {
                    await ImportBatchAsync(batch, ct);
                    importedCount += batch.Count;
                    batch.Clear();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // fall through to final flush
        }
        finally
        {
            if (batch.Count > 0)
            {
                await ImportBatchAsync(batch, CancellationToken.None);
                importedCount += batch.Count;
            }
        }

        return importedCount;
    }

    private async Task ImportBatchAsync(
        List<ReplayImportDto> batch,
        CancellationToken ct)
    {
        await _dbSemaphore.WaitAsync(ct);
        try
        {
            using var scope = scopeFactory.CreateScope();
            var importService = scope.ServiceProvider.GetRequiredService<IImportService>();
            await importService.InsertReplayImports(batch);
        }
        finally
        {
            _dbSemaphore.Release();
        }
    }

    internal async Task<ReplayDiscoveryResult> GetToDoReplayPaths(AppOptions config, CancellationToken ct)
    {
        return await DiscoverReplayPaths(
            config,
            dsstatsConfig.Value.BatchSize,
            GetExistingReplayPaths,
            ct);
    }

    private async Task<HashSet<string>> GetExistingReplayPaths(IReadOnlyCollection<string> replayPaths, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DsstatsContext>();
        return await context.GetExistingReplayPathsAsync(replayPaths, ct).ConfigureAwait(false);
    }

    internal static Task<ReplayDiscoveryResult> DiscoverReplayPaths(
        AppOptions config, int batchSize,
        Func<IReadOnlyCollection<string>, CancellationToken, Task<HashSet<string>>> getExistingReplayPaths,
        CancellationToken ct)
    {
        return CreateScanner(config).ScanAsync(Math.Max(1, batchSize), getExistingReplayPaths, ct);
    }

    internal static ReplayFileDiscovery CreateScanner(AppOptions config)
    {
        var excluded = config.IgnoreProfiles.Select(p => p.PlayerId).ToHashSet();
        return new ReplayFileDiscovery(GetReplayFolders(config), config.ReplayStartName, config.IgnoreReplays,
            config.Sc2Profiles.Where(p => excluded.Contains(p.PlayerId)).Concat(config.IgnoreProfiles).Select(p => p.Folder),
            excluded.Select(id => new ToonIdRec(id.RegionId, id.RealmId, id.ToonId)));
    }

    private static int GetDecodeDegreeOfParallelism(AppOptions config)
    {
        var configuredCores = config.CPUCores <= 0
            ? Environment.ProcessorCount
            : config.CPUCores;

        var coreLimit = Math.Max(1, Math.Min(Environment.ProcessorCount - 1, MaxDecodeParallelism));
        return Math.Max(1, Math.Min(configuredCores, coreLimit));
    }

    public void Dispose()
    {
        _dbSemaphore.Dispose();
        configSemaphore.Dispose();
    }

    private void LogStartupStateOnce(AppOptions config)
    {
        if (Interlocked.Exchange(ref _startupLogged, 1) != 0)
        {
            return;
        }

        logger.LogWarning(
            "Dsstats service {Version} ready. Profiles: {ProfileCount}.",
            CurrentVersion.ToString(),
            config.Sc2Profiles.Count);
    }

    private sealed record DecodeReplayResult(ReplayImportDto? Import, string? Error);
}
