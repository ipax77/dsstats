using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace dsstats.db;

/// <summary>Preserves a replay while withholding uncertain automatic Arcade assignments.</summary>
public sealed class ReplayArcadeMatchExclusion
{
    public int ReplayId { get; set; }
    [MaxLength(250)]
    public string Reason { get; set; } = string.Empty;
    [Precision(0)]
    public DateTime ExcludedAtUtc { get; set; }
}
