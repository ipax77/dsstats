using dsstats.shared;

namespace dsstats.indexedDb.Services;

public sealed class TrackedProfileDto
{
    public string Name { get; set; } = string.Empty;
    public ToonIdDto ToonId { get; set; } = new();
    public bool Active { get; set; } = true;
    public bool AutoDetected { get; set; }
}

public sealed class ProfileCandidateDto
{
    public string Name { get; set; } = string.Empty;
    public ToonIdDto ToonId { get; set; } = new();
    public int Count { get; set; }
}
