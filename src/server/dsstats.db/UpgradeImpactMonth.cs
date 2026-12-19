using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace dsstats.db;

// Only the admin trigger creates this singleton. A restart can precede the first checkpoint.
public class UpgradeImpactActivation
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; } = 1;
    public DateTime StartedUtc { get; set; }
}

public class UpgradeImpactMonth
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)]
    public DateTime Month { get; set; }
    // Clear Revision to invalidate in-place corrections to armies or upgrades.
    [MaxLength(64)]
    public string? Revision { get; set; }
    [MaxLength(64)]
    public string SourceHash { get; set; } = "";
    public DateTime RefreshedUtc { get; set; }
    public List<UpgradeImpactMonthlyTotal> Totals { get; set; } = [];
}

[PrimaryKey(nameof(Interest), nameof(Versus), nameof(RatingType), nameof(Month))]
public class UpgradeImpactMonthlyTotal
{
    public Commander Interest { get; set; }
    public Commander Versus { get; set; }
    public RatingType RatingType { get; set; }
    public DateTime Month { get; set; }
    [ForeignKey(nameof(Month))]
    public UpgradeImpactMonth Source { get; set; } = null!;
    public string Scores { get; set; } = "";
}
