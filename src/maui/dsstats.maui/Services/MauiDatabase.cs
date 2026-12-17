using Microsoft.Data.Sqlite;

namespace dsstats.maui.Services;

public sealed class MauiDatabase
{
    public string FileName { get; }
    public string FilePath { get; }
    public string ConnectionString => new SqliteConnectionStringBuilder { DataSource = FilePath }.ToString();

    public MauiDatabase(string directory, bool debug, string? debugName = null, string? releaseName = null)
    {
        debugName = ResolveName(debugName, "dsstats4.dev.db");
        releaseName = ResolveName(releaseName, "dsstats4.db");
        if (string.Equals(debugName, releaseName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Debug and Release must use different MAUI database files.");

        FileName = debug ? debugName : releaseName;
        FilePath = Path.Combine(directory, FileName);
    }

    private static string ResolveName(string? name, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        name = name.Trim();
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('\\') || name.Contains('/')
            || !name.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Specify a .db filename without a directory.", nameof(name));
        return name;
    }
}
