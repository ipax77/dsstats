using dsstats.db;
using dsstats.dbServices;
using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;

namespace dsstats.inspect;

// Compare separate processes to keep peak memory and EF warm-up comparable.
// Use only an isolated in-memory database, never a configured connection.
internal static class ImportBenchmark
{
    public static async Task<int> RunAsync(string root, bool server, int limit, CancellationToken token)
    {
        if (limit > 5000) throw new ArgumentOutOfRangeException(nameof(limit), "Use at most 5,000 recordings per in-memory run.");
        var files = Directory.EnumerateFiles(root, "*.json.gz", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).ToArray();
        List<ReplayDto> sample = [];
        foreach (var path in files)
        {
            var (_, replays) = await DuplicateInspection.ReadAsync(path, token);
            sample.AddRange(replays.Where(r => r.IsValid()).Take(limit - sample.Count));
            if (sample.Count == limit) break;
        }
        if (sample.Count == 0) throw new InvalidDataException("No valid replays found.");
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(token);
        int commands = 0;
        var services = new ServiceCollection().AddLogging()
            .AddDbContextFactory<DsstatsContext>(o => o.UseSqlite(connection)
                .LogTo((id, _) => id == RelationalEventId.CommandExecuted, _ => commands++))
            .AddSingleton<IRatingService, NoRatings>()
            .AddSingleton<IImportService, ImportService>();
        if (server) services.AddSingleton(new ReplayMatchingOptions(true, true));
        await using var provider = services.BuildServiceProvider();
        await using var db = await provider.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync(token);
        await db.Database.EnsureCreatedAsync(token);
        var importer = provider.GetRequiredService<IImportService>();
        foreach (var pass in new[] { "initial", "repeat" })
        {
            commands = 0;
            var watch = Stopwatch.StartNew();
            foreach (var batch in sample.Chunk(50))
            {
                token.ThrowIfCancellationRequested();
                await importer.InsertReplays(batch.ToList());
            }
            watch.Stop();
            Console.WriteLine($"{pass} inputs={sample.Count} commands={commands} seconds={watch.Elapsed.TotalSeconds:F2} " +
                $"entries/s={sample.Count / watch.Elapsed.TotalSeconds:F1} peakMiB={Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} " +
                $"rows={await db.Replays.CountAsync(token)} aliases={await db.ReplayHashAliases.CountAsync(token)}");
        }
        return 0;
    }

    private sealed class NoRatings : IRatingService
    {
        public Task CreateRatings() => Task.CompletedTask;
        public Task ContinueRatings() => Task.CompletedTask;
        public Task PreRatings(List<int> replayIds) => Task.CompletedTask;
        public Task PreRatings(List<ReplayCalcDto> replays) => Task.CompletedTask;
        public Task ContinueFindSc2ArcadeMatches(DateTime? lastCheckTime = null) => Task.CompletedTask;
        public Task FindSc2ArcadeMatches() => Task.CompletedTask;
        public Task MatchWithNewArcadeReplays(DateTime? arcadeImportedAfter = null) => Task.CompletedTask;
        public Task MatchNewDsstatsReplays(DateTime? dsstatsImportedAfter = null) => Task.CompletedTask;
    }
}
