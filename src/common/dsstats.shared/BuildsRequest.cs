using System.Text;

namespace dsstats.shared;

public class BuildsRequest
{
    public RatingType RatingType { get; set; }
    public TimePeriod TimePeriod { get; set; } = TimePeriod.Last90Days;
    public Commander Interest { get; set; }
    public Commander Versus { get; set; }
    public int FromRating { get; set; }
    public int ToRating { get; set; } = Data.MaxBuildRating;
    public Breakpoint Breakpoint { get; set; }
    public bool WithLeavers { get; set; }
    public bool WithSpawnInfo { get; set; } = true;
    public List<PlayerDto> Players { get; set; } = [];

    public BuildsRequest Snapshot()
    {
        var copy = (BuildsRequest)MemberwiseClone();
        copy.Players = [.. Players];
        return copy;
    }
}

public class BuildsResponse
{
    public BuildStats Stats { get; set; } = new();
    public List<BuildUnit> Units { get; set; } = [];
    public List<ReplayListDto> Replays { get; set; } = [];
    public ReplayDto? SampleReplay { get; set; }
}

public class BuildStats
{
    public int Count { get; init; }
    public int CmdrCount { get; init; }
    public double Winrate { get; init; }
    public double AvgGain { get; init; }
    public double Duration { get; init; }
    public double Gas { get; init; }
    public double Upgrades { get; init; }
}

public class BuildUnit
{
    public string RawName { get; set; } = string.Empty;
    public string Form => RawName switch
    {
        "HornerDeimosVikingFighter" => "Fighter",
        "HornerDeimosVikingAssault" => "Assault",
        "HornerAssaultGalleonUpgraded" => "Upgraded",
        "HornerAssaultGalleon" => "Base",
        _ => ""
    };
    public string Name { get; set; } = string.Empty;
    public double Count { get; set; }
    public double Cost { get; set; }
    public double Life { get; set; }
}

public class BuildUpgradeTimingDto
{
    public string Upgrade { get; set; } = string.Empty;
    public double AverageTimeSeconds { get; set; }
    public int Count { get; set; }
    public double UsagePercent { get; set; }
}

public class BuildGasTimingDto
{
    public int Gas { get; set; }
    public double AverageTimeSeconds { get; set; }
    public int Count { get; set; }
    public double UsagePercent { get; set; }
}

public static class BuildRequestExtensions
{
    public static string GetMemKey(this BuildsRequest request)
    {
        var playersKey = string.Join("_", request.Players.Select(p => p.PlayerId).Distinct().Order());
        return $"build_{Data.GetTimePeriodInfo(Data.NormalizeBasicTimePeriod(request.TimePeriod)).Start.Ticks}_{request.RatingType}_{request.TimePeriod}_{request.Interest}_{request.Versus}_{request.FromRating}_{request.ToRating}_{request.Breakpoint}_{request.WithLeavers}_{playersKey}";
    }

    public static string GetReplayLink(this BuildsRequest request)
    {
        var sb = new StringBuilder();
        sb.Append("replays?");

        // Required: PlayerCmdr
        sb.Append($"PlayerCmdr={Uri.EscapeDataString(request.Interest.ToString())}");

        // Optional: OppCmdr
        if (request.Versus != Commander.None)
        {
            sb.Append($"&OppCmdr={Uri.EscapeDataString(request.Versus.ToString())}");
        }

        // Optional: ToonIds
        if (request.Players.Count > 0)
        {
            var toonIds = request.Players
                .Take(Data.MaxBuildPlayers)
                .Select(p => Data.GetToonIdString(p.ToonId))
                .Select(Uri.EscapeDataString);

            sb.Append($"&ToonIds={string.Join("|", toonIds)}");
        }

        return sb.ToString();
    }
}
