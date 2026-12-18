using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace dsstats.db;

// Keep a checkpoint even for days with no usable pairs. A null revision means a rebuild is pending.
public class UpgradeImpactDay
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)]
    public DateTime Day { get; set; }
    [MaxLength(64)]
    public string? Revision { get; set; }
    public long RatingCount { get; set; }
    public long RatingIdSum { get; set; }
    public DateTime? RefreshedUtc { get; set; }
    public List<UpgradeImpactTotal> Totals { get; set; } = [];
}

[PrimaryKey(nameof(Interest), nameof(Versus), nameof(RatingType), nameof(Day))]
public class UpgradeImpactTotal
{
    public Commander Interest { get; set; }
    public Commander Versus { get; set; }
    public RatingType RatingType { get; set; }
    public DateTime Day { get; set; }
    [ForeignKey(nameof(Day))]
    public UpgradeImpactDay Source { get; set; } = null!;
    // Versioned sums and sample counts for the variable set of research and levels in this matchup.
    public string Scores { get; set; } = "";
}
