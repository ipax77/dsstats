using dsstats.dbServices;
using dsstats.shared.Interfaces;
using sc2arcade.crawler;

namespace dsstats.api.Services;

public class ArcadeJobService(
    IServiceScopeFactory scopeFactory,
    IImportService importService,
    IRatingService ratingService,
    ILogger<ArcadeJobService> logger,
    IConfiguration configuration)
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    public bool IsRunning => _lock.CurrentCount == 0;
    private bool CrawlEnabled => configuration.GetValue("SC2Arcade:CrawlEnabled", true);

    public bool TryStartCrawl(out string? reason)
    {
        if (!CrawlEnabled)
        {
            reason = "crawling disabled";
            return false;
        }

        var started = TryStartJob(() => CrawlAsync(CancellationToken.None), "Manual Arcade crawl");
        reason = started ? null : "already running";
        return started;
    }

    /// <summary>
    /// Starts explicit historical matching followed by ratings/counts publication.
    /// Reserves the shared job lock before returning, so concurrent admin triggers
    /// cannot both report that they started. Completion/failure is logged.
    /// </summary>
    public bool TryStartMatchRecovery() => TryStartJob(RunMatchRecoveryAsync, "Arcade match recovery");

    public bool TryStartFullRatingCalculation() => TryStartJob(ratingService.CreateRatings, "Full rating calculation");

    private bool TryStartJob(Func<Task> run, string jobName)
    {
        if (!_lock.Wait(0))
        {
            return false;
        }

        _ = RunJobAsync(run, jobName);
        return true;
    }

    private async Task RunJobAsync(Func<Task> run, string jobName)
    {
        try
        {
            logger.LogInformation("{JobName} started.", jobName);
            await run();
            logger.LogInformation("{JobName} completed.", jobName);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{JobName} failed.", jobName);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task CrawlAsync(CancellationToken token)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var crawler = scope.ServiceProvider.GetRequiredService<ICrawlerService>();
        await crawler.GetLobbyHistory(DateTime.UtcNow.Date.AddDays(-5), token);
    }

    private async Task RunMatchRecoveryAsync()
    {
        await ratingService.FindSc2ArcadeMatches();
        logger.LogInformation("Historical matching completed; rebuilding ratings and replay counts.");
        await ratingService.CreateRatings();
    }

    /// <summary>
    /// Runs the full 3 AM arcade import pipeline.
    /// Returns false immediately if the job is already running.
    /// </summary>
    public async Task<bool> RunAsync(CancellationToken token = default)
    {
        if (!await _lock.WaitAsync(0, token))
        {
            logger.LogWarning("Arcade job is already running – ignoring trigger.");
            return false;
        }

        try
        {
            logger.LogInformation("Arcade job started.");
            if (CrawlEnabled)
            {
                await CrawlAsync(token);
            }
            else
            {
                logger.LogInformation("SC2Arcade crawling disabled by configuration; continuing maintenance.");
            }

            await importService.AuditRecentDuplicates(token);
            await importService.FixPlayerNames();

            await ratingService.CreateRatings();

            logger.LogInformation("Arcade job completed.");
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            logger.LogInformation("Arcade job was cancelled.");
            return false;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Arcade job failed.");
            return false;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> RunCalcAsync(CancellationToken token = default)
    {
        if (!await _lock.WaitAsync(0, token))
        {
            logger.LogWarning("Arcade job is already running – ignoring trigger.");
            return false;
        }

        try
        {
            logger.LogInformation("Arcade job started.");
            await importService.AuditRecentDuplicates(token);
            await importService.FixPlayerNames();

            await ratingService.CreateRatings();

            logger.LogInformation("Arcade job completed.");
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            logger.LogInformation("Arcade job was cancelled.");
            return false;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Arcade job failed.");
            return false;
        }
        finally
        {
            _lock.Release();
        }
    }
}
