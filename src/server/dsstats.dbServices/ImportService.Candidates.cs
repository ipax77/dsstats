using Microsoft.Extensions.Logging;

namespace dsstats.dbServices;

public partial class ImportService
{
    public async Task AuditRecentDuplicates(CancellationToken token)
    {
        await using var db = await contextFactory.CreateDbContextAsync(token);
        var report = new ReplayDuplicateAudit(Timing);
        var now = DateTime.UtcNow;
        await report.ReadAsync(db, now.AddHours(-25), now, token);
        logger.LogInformation("Read-only replay audit {Counts} {Examples}",
            string.Join(", ", report.Counts), string.Join(", ", report.Examples));
    }
}
