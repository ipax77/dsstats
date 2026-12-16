using dsstats.shared.Interfaces;

namespace dsstats.api.Services;

public sealed class ReplayRatingRecovery(IRatingService ratings) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            await ratings.ProcessPendingRatings(null, stoppingToken);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
