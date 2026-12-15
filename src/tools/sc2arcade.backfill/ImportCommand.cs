using System.Text.Json;
using dsstats.db;
using dsstats.ratings;
using dsstats.shared;
using dsstats.shared.Arcade;
using dsstats.shared.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using sc2arcade.crawler;

namespace sc2arcade.backfill;

public static class ImportCommand
{
    public static async Task CompareAsync(string configPath, DateOnly from, DateOnly until, CancellationToken token)
    {
        using var config = JsonDocument.Parse(await File.ReadAllTextAsync(configPath, token));
        var section = config.RootElement.GetProperty("dsstats");
        var options = new DbContextOptionsBuilder<DsstatsContext>()
            .UseMySql(section.GetProperty("ConnectionString").GetString(), ServerVersion(section));
        await using var db = new DsstatsContext(options.Options);
        var rows = await RatingService.CompareArcadeMatchesAsync(db,
            from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            until.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), token);
        foreach (var group in rows.GroupBy(r => r.RegionId))
            Console.Error.WriteLine($"Region {group.Key}: {group.Count()} uploads, {group.Count(r => r.SeedConfirmed)} seed-confirmed, " +
                $"{group.Count(r => r.LegacyId != r.ProposedId)} disagreements, {group.Count(r => r.CrossesRatingCutoff == true)} cutoff crossings.");
        Console.WriteLine(JsonSerializer.Serialize(rows, Archive.Json));
    }

    private static MySqlServerVersion ServerVersion(JsonElement section) =>
        new(section.TryGetProperty("ServerVersion", out var v) ? Version.Parse(v.GetString()!) : new Version(8, 4, 0));

    public static async Task<int> RunAsync(string directory, string configPath, bool execute, bool finalize,
        CancellationToken token)
    {
        using var archive = Archive.Open(directory, write: execute);
        var state = BackfillState.Read(archive);
        if (state.Active is not null) throw new InvalidOperationException("Archive collection is incomplete.");
        using var config = JsonDocument.Parse(await File.ReadAllTextAsync(configPath, token));
        var section = config.RootElement.GetProperty("dsstats");
        string connection = section.GetProperty("ConnectionString").GetString()
            ?? throw new InvalidOperationException("Missing dsstats:ConnectionString.");
        var cs = new MySqlConnector.MySqlConnectionStringBuilder(connection);
        // Never print credentials or the complete connection string.
        Console.WriteLine($"Target: {cs.Server}:{cs.Port}/{cs.Database}; mode={(execute ? "EXECUTE" : "READ-ONLY PREVIEW")}");
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddConsole().SetMinimumLevel(LogLevel.Warning));
        var version = ServerVersion(section);
        services.AddDbContextFactory<DsstatsContext>(o => o.UseMySql(connection, version));
        services.AddDbContextFactory<StagingDsstatsContext>(o => o.UseMySql(connection, version));
        services.Configure<ImportOptions>(o =>
        {
            o.ConnectionString = connection;
            o.UseArcadeSeeds = section.TryGetProperty("UseArcadeSeeds", out var enabled) && enabled.GetBoolean();
        });
        services.AddSingleton<IRatingService, RatingService>();
        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<DsstatsContext>>();
        await using (var context = await factory.CreateDbContextAsync(token))
        {
            await context.Database.OpenConnectionAsync(token);
            Console.WriteLine($"Connected. Archive eligible replays: {state.Regions.Sum(r => r.EligibleReplays):N0}.");
        }
        string receiptDirectory = Path.Combine(directory, "imports", Archive.Hash($"{cs.Server}:{cs.Port}/{cs.Database}"));
        string receiptPath = Path.Combine(receiptDirectory, "session.json");
        ImportReceipt receipt = File.Exists(receiptPath)
            ? JsonSerializer.Deserialize<ImportReceipt>(File.ReadAllText(receiptPath), Archive.Json)!
            : new(DateTime.UtcNow.AddSeconds(-1), archive.Configuration.StartedAt, false);
        if (receipt.ArchiveStartedAt != archive.Configuration.StartedAt)
            throw new InvalidDataException("Import receipt belongs to a different archive.");
        if (execute)
        {
            Directory.CreateDirectory(receiptDirectory);
            SaveReceipt(receiptPath, receipt);
        }
        var importer = new ArcadeArchiveImporter(factory, provider.GetRequiredService<ILogger<ArcadeArchiveImporter>>());
        var seedUpdates = receipt.PendingSeedUpdates;
        int summaryChanges = 0;
        List<ArcadeReplayDto> batch = [];
        int existing = 0, inserted = 0, missing = 0, newPlayers = 0, batches = 0;
        foreach (var record in archive.Records.Where(r => r.Kind == "Response" && r.Outcome == "Page"))
        {
            token.ThrowIfCancellationRequested();
            foreach (var lobby in BackfillState.ParsePage(record.Body!, record.RegionId).Results)
            {
                if (lobby.CreatedAt < archive.Configuration.Cutoff.UtcDateTime) continue;
                if (ArcadeReplayConverter.Convert(lobby).Replay is { } replay) batch.Add(replay);
                if (batch.Count >= 500) await Flush();
            }
        }
        if (batch.Count > 0) await Flush();
        Console.WriteLine($"Import summary: existing={existing}, inserted={inserted}, missing={missing}, newPlayers={newPlayers}, summaryChanges={summaryChanges}.");
        if (execute && finalize)
        {
            Console.WriteLine("Matching imported archive replays against existing dsstats replays...");
            var matcher = provider.GetRequiredService<IRatingService>();
            if (seedUpdates.Count > 0) await matcher.MatchSeedUpdates([], seedUpdates, token);
            await matcher.MatchWithNewArcadeReplays(receipt.ImportedAfter);
            await using var context = await factory.CreateDbContextAsync(token);
            context.Database.SetCommandTimeout(TimeSpan.FromMinutes(20));
            Console.WriteLine("Updating CombinedReplays using the production stored procedure...");
            await context.Database.ExecuteSqlRawAsync("CALL BatchImportCombinedReplays();", token);
            SaveReceipt(receiptPath, receipt with { Finalized = true, PendingSeedUpdates = [] });
            Console.WriteLine("Matching and CombinedReplays complete. The production full rating job must rebuild historical ratings.");
        }
        return 0;

        async Task Flush()
        {
            var result = await importer.ImportAsync(batch, execute, token);
            if (execute && result.SeedUpdates.Count > 0)
            {
                // A separate --finalize invocation cannot rediscover these by Imported.
                seedUpdates.UnionWith(result.SeedUpdates);
                SaveReceipt(receiptPath, receipt with { Finalized = false });
            }
            summaryChanges += result.SummaryChanges;
            existing += result.Existing; inserted += result.Inserted; missing += result.Missing; newPlayers += result.NewPlayers;
            batch.Clear();
            if (++batches % 10 == 0) Console.WriteLine($"Batches={batches}, existing={existing}, inserted={inserted}, missing={missing}, newPlayers={newPlayers}");
        }
    }

    private static void SaveReceipt(string path, ImportReceipt receipt)
    {
        using (var stream = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, receipt, Archive.Json);
            stream.Flush(true);
        }
        File.Move(path + ".tmp", path, true);
    }

    public record ImportReceipt(DateTime ImportedAfter, DateTimeOffset ArchiveStartedAt, bool Finalized)
    {
        public HashSet<int> PendingSeedUpdates { get; init; } = [];
    }
}
