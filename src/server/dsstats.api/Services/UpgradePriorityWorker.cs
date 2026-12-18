using dsstats.dbServices.Builds;

namespace dsstats.api.Services;

// Run independently so a first backfill cannot delay the rating and arcade jobs.
public sealed class UpgradePriorityWorker(IServiceScopeFactory scopes, ILogger<UpgradePriorityWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = DateTime.UtcNow;
            var next = now.Date.AddHours(3).AddMinutes(30);
            if (next <= now) next = next.AddDays(1);
            await Task.Delay(next - now, stoppingToken);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var builds = scope.ServiceProvider.GetRequiredService<BuildsService>();
                int days = await builds.RefreshUpgradePriorities(stoppingToken);
                logger.LogInformation("Updated upgrade rankings for {Days} days.", days);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Daily upgrade rankings refresh failed.");
            }
        }
    }
}
