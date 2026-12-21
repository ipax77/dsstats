using dsstats.shared;
using Microsoft.JSInterop;

namespace dsstats.indexedDb.Services;

public sealed record MetadataInventory(string[] Eligible, int Uploaded, string[] Pending, string[] Roots, MetadataProgress? Progress);

public sealed class MetadataProgress
{
    public Guid RunId { get; set; } = Guid.NewGuid();
    public string? LastHash { get; set; }
    public int Scanned { get; set; }
    public int Enriched { get; set; }
    public int Synced { get; set; }
    public int Skipped { get; set; }
    public int Unchanged { get; set; }
    public int Conflicts { get; set; }
    public int Failed { get; set; }
}

public partial class IndexedDbService
{
    public async Task<MetadataInventory> MetadataInventoryAsync(List<string> ignored, bool brawl = false) =>
        await (await _moduleTask).InvokeAsync<MetadataInventory>("metadataInventory", ignored, brawl);

    public async Task SelectMetadataFolder(string root) =>
        await (await _moduleTask).InvokeVoidAsync("selectMetadataFolder", root);

    public async Task<IJSStreamReference?> MetadataFile(string hash) =>
        await (await _moduleTask).InvokeAsync<IJSStreamReference?>("metadataFile", hash);

    public async Task<bool> SaveMetadata(string hash, ReplayDto dto) =>
        await (await _moduleTask).InvokeAsync<bool>("saveMetadata", hash,
            new { dto.Gametime, dto.RandomSeed, dto.RecordingDurationMs, dto.GameStartTime, dto.GameStartTimeSource },
            MatchHashV1.Compute(dto));

    public async Task<bool> SaveBrawl(string hash, ReplayDto dto) =>
        await (await _moduleTask).InvokeAsync<bool>("saveBrawl", hash, new
        {
            dto.Gametime, dto.Title, dto.BaseBuild, dto.RandomSeed, dto.RecordingDurationMs, dto.BrawlModifiers,
            Players = dto.Players.Select(p => new { p.Player.ToonId, p.AuraPicks }).ToArray()
        });

    public async Task Checkpoint(MetadataProgress? progress, bool brawl = false) =>
        await (await _moduleTask).InvokeVoidAsync("metadataCheckpoint", progress, brawl);

    public async Task<List<ReplayMetadataUpdate>> PendingMetadata(string[] hashes) =>
        await (await _moduleTask).InvokeAsync<List<ReplayMetadataUpdate>>("metadataBatch", (object)hashes);

    public async Task ConfirmMetadata(List<ReplayMetadataUpdate> items, HashSet<string> unavailable)
    {
        var confirmed = new List<object>();
        foreach (var item in items)
            if (await GetReplayByHashAsync(item.Hash) is { } dto)
                confirmed.Add(new { item.Hash, item.RandomSeed, item.RecordingDurationMs, Digest = unavailable.Contains(item.Hash) ? null : MatchHashV1.Compute(dto) });
        await (await _moduleTask).InvokeVoidAsync("confirmMetadata", confirmed);
    }
}
