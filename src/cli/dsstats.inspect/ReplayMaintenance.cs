using dsstats.db;
using dsstats.dbServices;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace dsstats.inspect;

internal static class ReplayMaintenance
{
    public static async Task<int> RunAsync(string[] args, CancellationToken token)
    {
        if (args is not [("audit" or "shares" or "arcade" or "restore" or "raw"), var run, var checkpoint, ..]
            || !Guid.TryParse(run, out var runId) || runId == Guid.Empty || !int.TryParse(checkpoint, out var last) || last < 0
            || args.Length != (args[0] == "raw" ? 4 : 3))
            throw new ArgumentException("Expected audit|shares|arcade|restore|raw RUN_GUID LAST_ID [RAW_DIRECTORY]");
        var connection = Environment.GetEnvironmentVariable("DSS_REPLAY_MAINTENANCE_CONNECTION")
            ?? throw new InvalidOperationException("Set DSS_REPLAY_MAINTENANCE_CONNECTION explicitly.");
        await using var services = new ServiceCollection().AddDbContextFactory<DsstatsContext>(o =>
            o.UseMySql(connection, new MySqlServerVersion(new Version(8, 4, 0)))).BuildServiceProvider();
        var service = new ReplayMetadataService(services.GetRequiredService<IDbContextFactory<DsstatsContext>>(),
            new(MetadataSync: true));
        if (args[0] == "raw")
        {
            // Stage the small original-file inventory by stable replay ID before writing.
            await using var db = await services.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContextAsync(token);
            var claims = new List<(int Id, ReplayMetadataUpdate Item)>();
            foreach (var file in Directory.EnumerateFiles(args[3], "*.SC2Replay", SearchOption.AllDirectories))
            {
                var (_, replays) = await DuplicateInspection.ReadAsync(file, token);
                var dto = replays.Single();
                var hash = dto.ComputeHash();
                var id = await db.ReplayIdsForHash(hash).SingleOrDefaultAsync(token);
                if (id > last) claims.Add((id, new(hash, ReplayEvidence.Utc(dto.Gametime), dto.RandomSeed, dto.RecordingDurationMs)));
            }
            foreach (var group in claims.OrderBy(c => c.Id).GroupBy(c => c.Id))
            {
                foreach (var batch in group.Chunk(50))
                {
                    var results = await service.ApplyAsync(runId, batch.Select(c => c.Item).ToList(), token);
                    foreach (var result in results) Console.WriteLine($"{result.Hash} {result.Status}");
                }
                Console.WriteLine($"run={runId} lastId={group.Key}");
                await Task.Delay(100, token);
            }
            return 0;
        }
        while (!token.IsCancellationRequested)
        {
            int changes = 0, eligible = 0, collisions = 0;
            switch (args[0])
            {
                case "restore": last = await service.RestoreAsync(runId, last, token); break;
                case "arcade": (last, changes) = await service.ArcadePageAsync(runId, last, token); break;
                default:
                    (last, eligible, collisions, changes) = await service.SharePageAsync(last, args[0] == "shares", token);
                    break;
            }
            if (last == 0) break;
            Console.WriteLine($"run={runId} lastId={last} eligible={eligible} collisions={collisions} changed={changes}");
            await Task.Delay(100, token);
        }
        return 0;
    }
}
