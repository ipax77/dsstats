using System.Text.Json;
using sc2arcade.crawler.V2;

namespace sc2arcade.v2test;

public sealed class RegionCoverage(int regionId, int mapId)
{
    public int RegionId { get; set; } = regionId;
    public int MapId { get; set; } = mapId;
    public int Pages { get; set; }
    public int Rows { get; set; }
    public int Duplicates { get; set; }
    public DateTimeOffset? Oldest { get; set; }
    public DateTimeOffset? Newest { get; set; }
    public JsonElement? DepthEnd { get; set; }
    public string StopReason { get; set; } = "NotStarted";
    public bool Complete => StopReason == "CutoffReached";
}

public sealed class Snapshot
{
    public int FormatVersion { get; set; } = 1;
    public const string ProductionApiBase = "https://sc2arcade.com/api/v2/";
    public string ApiBase { get; set; } = ProductionApiBase;
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset Cutoff { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string Status { get; set; } = "Running";
    public string? Error { get; set; }
    public List<RegionCoverage> Regions { get; set; } = [new(1, 208271), new(2, 140436)];
    public List<Lobby> Lobbies { get; set; } = [];
    public bool Complete => Status == "Finished" && Regions.All(r => r.Complete);
}

public static class Files
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static void Save(string path, object value)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }
    public static Snapshot Read(string directory) => JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(Path.Combine(directory, "snapshot.json")), Json)
        ?? throw new InvalidDataException("Missing snapshot.");
}
