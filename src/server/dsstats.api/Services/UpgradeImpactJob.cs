using dsstats.db;
using dsstats.dbServices.Builds;
using Microsoft.EntityFrameworkCore;

namespace dsstats.api.Services;

// One reservation covers both the durable opt-in and the background calculation.
// The request token must not cancel an accepted job when the admin disconnects.
public sealed class UpgradeImpactJob(
    IServiceScopeFactory scopes,
    IDbContextFactory<DsstatsContext> factory,
    ILogger<UpgradeImpactJob> logger) : IHostedService, IDisposable
{
    private readonly SemaphoreSlim reservation = new(1, 1);
    private readonly CancellationTokenSource stopping = new();
    internal Task Completion { get; private set; } = Task.CompletedTask;

    public Task StartAsync(CancellationToken token) => Task.CompletedTask;

    public async Task<bool> TryStartAsync(bool manual, CancellationToken token)
    {
        if (!await reservation.WaitAsync(0, token)) return false;
        bool started = false;
        try
        {
            if (stopping.IsCancellationRequested) return false;
            await using (var db = await factory.CreateDbContextAsync(token))
            {
                if (!await db.UpgradeImpactActivations.AnyAsync(token))
                {
                    if (!manual) return false;
                    db.UpgradeImpactActivations.Add(new() { StartedUtc = DateTime.UtcNow });
                    await db.SaveChangesAsync(token);
                }
            }

            Completion = Task.Run(RunAsync);
            started = true;
            return true;
        }
        finally
        {
            if (!started) reservation.Release();
        }
    }

    private async Task RunAsync()
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<BuildsService>();
            int months = await service.RefreshUpgradePriorities(stopping.Token);
            logger.LogInformation("Published {Count} months of Upgrade Impact.", months);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            logger.LogInformation("Upgrade Impact refresh stopped. Completed months are saved.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Upgrade Impact refresh failed. Unfinished months will be retried.");
        }
        finally
        {
            reservation.Release();
        }
    }

    public async Task StopAsync(CancellationToken token)
    {
        await stopping.CancelAsync();
        await reservation.WaitAsync(token);
        reservation.Release();
    }

    public void Dispose()
    {
        stopping.Dispose();
        reservation.Dispose();
    }
}
