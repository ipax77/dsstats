using dsstats.maui.Services.Models;
using dsstats.shared.Upload;
using s2protocol.NET;

namespace dsstats.maui.Services;

public sealed partial class DsstatsService(IServiceScopeFactory scopeFactory, IHttpClientFactory httpClientFactory,
    MauiReplayMetadata metadata) : IDisposable
{
    internal static readonly Version CurrentVersion =
        ReplayDecoderVersion.GetReleaseVersion(typeof(DsstatsService).Assembly);
    internal static readonly string CurrentVersionText = CurrentVersion.ToString();
    internal static readonly string UploadVersion =
        ReplayDecoderVersion.Format(ReplayDecoderSource.Maui, CurrentVersion);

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

    #region Public API

    public List<ReplayError> GetReplayErrors()
    {
        return _replayErrors.ToList();
    }

    public async Task StartImportAsync(
        ImportState importState, DecodeStatus? decodeStatus = null)
    {
        if (!await _runGate.WaitAsync(0))
            throw new InvalidOperationException("Import already running.");
        try { await RunImportAsync(importState, decodeStatus); }
        finally { _runGate.Release(); }
    }

    private async Task RunImportAsync(ImportState importState, DecodeStatus? decodeStatus)
    {
        importState.Start();
        importState.UpdateProgress(
            new ImportProgress(0, 0, 0, 0, 0, UploadStatus.None, TimeSpan.Zero, ImportStatus.Running));

        var progress = new Progress<ImportProgress>(importState.UpdateProgress);

        var importToken = importState.Token;

        try
        {
            await Task.Run(async () =>
            {
                var status = decodeStatus ?? await GetDecodeStatus(importToken).ConfigureAwait(false);
                await DecodeAndImportAsync(status, progress, importToken).ConfigureAwait(false);
                await StartUpload(importState, false, importToken).ConfigureAwait(false);
            }, importToken).ConfigureAwait(false);
        }
        finally
        {
            var final = importState.Progress;

            var summary =
                $"{final.Decoded:N0} replays decoded " +
                $"in {FormatDuration(final.Elapsed)}";

            importState.UpdateProgress(final with
            {
                ImportStatus = ImportStatus.Completed,
                Message = summary
            });
            importState.Complete();
            var status = await GetDecodeStatus(default, true).ConfigureAwait(false);
            importState.SetDecodeStatus(status);
        }
    }

    private static string FormatDuration(TimeSpan elapsed)
    {
        if (elapsed.TotalHours >= 1)
            return elapsed.ToString(@"h\:mm\:ss");

        if (elapsed.TotalMinutes >= 1)
            return elapsed.ToString(@"m\:ss");

        return $"{elapsed.TotalSeconds:N0}s";
    }

    #endregion

    public void Dispose()
    {
        WatchService?.Dispose();
    }
}
