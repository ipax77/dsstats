using dsstats.db;
using dsstats.dbServices;
using dsstats.parser;
using dsstats.shared;
using dsstats.shared.Upload;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace dsstats.inspect;

internal static class DuplicateInspection
{
    public static async Task<int> RunAsync(string[] args)
    {
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        if (args.FirstOrDefault() == "--maintenance")
            return await ReplayMaintenance.RunAsync(args[1..], cts.Token);
        if (args is ["--benchmark", "legacy" or "server", var directory, var size]
            && int.TryParse(size, out int limit) && limit > 0)
            return await ImportBenchmark.RunAsync(directory, args[1] == "server", limit, cts.Token);
        var clock = Stopwatch.StartNew();
        var report = new ReplayDuplicateAudit();
        int errors = 0;
        if (args is [var root] && Directory.Exists(root))
        {
            List<ReplayEvidence> entries = [];
            Dictionary<string, (int Seeded, int Total)> coverage = [];
            int files = 0, invalid = 0;
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase)
                         || f.EndsWith(".SC2Replay", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
            {
                cts.Token.ThrowIfCancellationRequested();
                files++;
                try
                {
                    var (version, replays) = await ReadAsync(file, cts.Token);
                    var totals = coverage.GetValueOrDefault(version);
                    foreach (var replay in replays)
                    {
                        if (!replay.IsValid()) { invalid++; continue; }
                        totals.Total++;
                        if (replay.RandomSeed.HasValue) totals.Seeded++;
                        entries.Add(ReplayEvidence.From(replay));
                    }
                    coverage[version] = totals;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    errors++;
                    Console.Error.WriteLine($"Unreadable input #{files} ({ex.GetType().Name})");
                }
            }
            Console.WriteLine($"Files {files}, invalid {invalid}, unreadable {errors}");
            foreach (var (version, totals) in coverage.OrderBy(x => x.Key, StringComparer.Ordinal))
                Console.WriteLine($"Seed coverage {version} {totals.Seeded}/{totals.Total}");
            report.Compare(entries);
        }
        else if (args is ["--mysql", _, _] or ["--sqlite", _, _, _])
        {
            var options = new DbContextOptionsBuilder<DsstatsContext>();
            if (args[0] == "--sqlite")
                options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = args[1], Mode = SqliteOpenMode.ReadOnly }.ToString());
            else
                options.UseMySql(Environment.GetEnvironmentVariable("DSS_AUDIT_CONNECTION_STRING")
                    ?? throw new InvalidOperationException("Set DSS_AUDIT_CONNECTION_STRING to a read-only account."),
                    new MySqlServerVersion(new Version(8, 4, 0)));
            static DateTime Parse(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            var (from, until) = (Parse(args[^2]), Parse(args[^1]));
            if (until <= from) throw new ArgumentException("Expected a nonempty UTC date range.");
            await using var db = new DsstatsContext(options.Options);
            await report.ReadAsync(db, from, until, cts.Token);
        }
        else
        {
            Console.Error.WriteLine("Specify a replayblob directory or a database and UTC range. See --help.");
            return 1;
        }
        foreach (var item in report.Counts.OrderBy(x => x.Key)) Console.WriteLine($"{item.Key} {item.Value}");
        foreach (var sample in report.Examples) Console.WriteLine(sample);
        Console.WriteLine($"Elapsed {clock.Elapsed.TotalSeconds:F2}s, peak {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB");
        return errors == 0 ? 0 : 2;
    }

    internal static async Task<(string Version, List<ReplayDto> Replays)> ReadAsync(string path, CancellationToken token)
    {
        if (path.EndsWith(".SC2Replay", StringComparison.OrdinalIgnoreCase))
        {
            var raw = await DsstatsParser.GetSc2Replay(path) ?? throw new InvalidDataException();
            return ("raw", [DsstatsParser.ParseReplay(raw)]);
        }
        await using var gzip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        if (Path.GetFileName(path).Equals("request.json.gz", StringComparison.OrdinalIgnoreCase))
        {
            var request = await JsonSerializer.DeserializeAsync<UploadRequestDto>(gzip, JsonSerializerOptions.Web, token)
                ?? throw new InvalidDataException();
            var version = request.AppVersion is { Length: > 0 and <= 32 } name
                && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') ? name : "unknown";
            return (version, request.Replays);
        }
        return ("legacy", await JsonSerializer.DeserializeAsync<List<ReplayDto>>(gzip, JsonSerializerOptions.Web, token)
            ?? throw new InvalidDataException());
    }
}
