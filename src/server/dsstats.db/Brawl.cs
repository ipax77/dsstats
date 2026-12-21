using dsstats.shared;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace dsstats.db;

public sealed class ReplayBrawlModifier
{
    public int ReplayId { get; set; }
    public int Ordinal { get; set; }
    public BrawlModifier ModifierId { get; set; }
    [MaxLength(80)] public string? UnknownName { get; set; }
    [NotMapped] public string Name => UnknownName ?? ModifierId.ToString();
}

public sealed class ReplayPlayerAura
{
    public int ReplayPlayerId { get; set; }
    public int Ordinal { get; set; }
    public BrawlAura AuraId { get; set; }
    public int GameLoop { get; set; }
    [MaxLength(80)] public string? UnknownName { get; set; }
    [NotMapped] public string Name => UnknownName ?? AuraId.ToString();
}
