using dsstats.shared;
using dsstats.shared.Interfaces;
using System.Globalization;

namespace dsstats.weblib.Replays;

public class ActiveBuild
{
    public ReplayPlayerDto Player { get; set; } = new();
    public ReplayBuildComponent? ReplayBuildComponent { get; set; }
}

public sealed record BreakpointInfo(Breakpoint Value, string Label, int Seconds);

public class ReplayHelper
{
    private ReplayDetails _replayDetails;
    private readonly bool hasLeaver;
    private readonly Dictionary<ToonIdDto, ActiveBuild> _activeBuilds = [];
    private readonly SpawnPositionHydrationState _spawnPositionHydration = new();
    private readonly SpawnPlaybackSidecarCache _sidecarCache;
    public IEnumerable<ActiveBuild> ActiveBuilds =>
        _activeBuilds.Values.OrderBy(x => x.Player.GamePos);

    public ReplayHelper(ReplayDetails replayDetails, SpawnPlaybackSidecarCache sidecarCache)
    {
        _replayDetails = replayDetails;
        Breakpoints = GetDecodedBreakpoints(replayDetails.Replay);
        var replay = replayDetails.Replay;
        Objectives = new (string Name, int Seconds)[] { ("Bunker", replay.Bunker), ("Cannon", replay.Cannon) }
            .Where(o => o.Seconds > 0 && o.Seconds <= replay.Duration)
            .OrderBy(o => o.Seconds)
            .ToArray();
        Breakpoint = Breakpoints.LastOrDefault()?.Value ?? Breakpoint.All;
        FinalMiddle = GetMiddlePercent(replayDetails.Replay, replayDetails.Replay.Duration);
        MiddleChangeCount = ReplayRules.GetMiddleChangeCount(replay.MiddleChanges, replay.Duration);
        _sidecarCache = sidecarCache;
        IsTE = _replayDetails.Replay.Title.EndsWith("TE", StringComparison.Ordinal);
        RatingType = replayDetails.GetDefaultRating()?.RatingType ?? RatingType.All;
        hasLeaver = HasLeaver(_replayDetails.Replay);
        if (_replayDetails.ReplayRatings.Count > 0)
        {
            HasRating = true;
        }
    }

    public Breakpoint Breakpoint { get; set; } = Breakpoint.All;
    public RatingType RatingType { get; set; } = RatingType.All;
    public IReadOnlyList<BreakpointInfo> Breakpoints { get; }
    public IReadOnlyList<(string Name, int Seconds)> Objectives { get; }
    public BreakpointInfo? SelectedBreakpoint => Breakpoints.FirstOrDefault(b => b.Value == Breakpoint);
    public (double Team1, double Team2) FinalMiddle { get; }
    public int? MiddleChangeCount { get; }
    public string MiddleChangeLabel => MiddleChangeCount switch
    {
        null => "Changes unavailable",
        1 => "1 change",
        _ => $"{MiddleChangeCount} changes"
    };
    public bool ShowFileName { get; set; }
    public bool HasRating { get; set; }
    public bool IsTE { get; set; }
    public ReplayDetails ReplayDetails => _replayDetails;

    public Task<SpawnPlaybackSidecarDto?> GetSpawnPlaybackSidecarAsync(
        IReplayRepository replayRepository,
        CancellationToken token = default)
    {
        return _spawnPositionHydration.GetSidecar(_replayDetails, _sidecarCache, replayRepository, token);
    }

    public ReplayPlayerRatingDto? GetRating(ReplayPlayerDto replayPlayer)
    {
        return _replayDetails.ReplayRatings
            .Where(x => x.RatingType == RatingType)
            .SelectMany(s => s.ReplayPlayerRatings)
            .FirstOrDefault(f => f.ToonId == replayPlayer.Player.ToonId);
    }
    public HashSet<RatingType> GetRatingTypes()
    {
        return _replayDetails.ReplayRatings.Select(s => s.RatingType)
            .Distinct()
            .OrderBy(s => s)
            .ToHashSet();
    }

    private static List<BreakpointInfo> GetDecodedBreakpoints(ReplayDto replay)
    {
        return replay.Players.SelectMany(p => p.Spawns)
            .Select(s => s.Breakpoint)
            .Distinct()
            .Select(b => (Value: b, Seconds: b switch
            {
                Breakpoint.Min5 => 300,
                Breakpoint.Min10 => 600,
                Breakpoint.Min15 => 900,
                Breakpoint.All => replay.Duration,
                _ => -1
            }))
            .Where(b => b.Seconds >= 0 && b.Seconds <= replay.Duration)
            .OrderBy(b => b.Seconds).ThenBy(b => b.Value)
            .Select(b => new BreakpointInfo(b.Value, FormatDuration(b.Seconds) + (b.Value == Breakpoint.All ? " (end)" : ""), b.Seconds))
            .ToList();
    }

    public BreakpointInfo? NearestBreakpoint(double seconds) =>
        Breakpoints.MinBy(b => Math.Abs(b.Seconds - seconds));

    public static string FormatDuration(int totalSeconds)
    {
        var ts = TimeSpan.FromSeconds(totalSeconds);
        // Display mm:ss (or hh:mm:ss if desired)
        return ts.TotalHours >= 1
            ? ts.ToString(@"hh\:mm\:ss")
            : ts.ToString(@"m\:ss");
    }

    public static (string Title, string Description) FormatSharePreview(ReplayDto? replay)
    {
        const string fallback = "Open this replay on dsstats.";
        if (replay is null) return ("Direct Strike replay | dsstats", fallback);

        var duration = FormatDuration(replay.Duration);
        var result = replay.WinnerTeam is 1 or 2 ? $"Team {replay.WinnerTeam} wins in {duration}" : duration;
        var title = $"Direct Strike {replay.GameMode} · {result} | dsstats";
        var teams = replay.Players
            .Where(p => p.TeamId is 1 or 2)
            .OrderBy(p => p.TeamId)
            .ThenBy(p => p.GamePos)
            .GroupBy(p => p.TeamId)
            .Select(team => $"Team {team.Key} — {string.Join(", ", team.Select(FormatPlayer))}");
        var description = string.Join("\n", teams);
        return (title, description.Length == 0 ? fallback : description);

        static string FormatPlayer(ReplayPlayerDto player)
        {
            var name = string.IsNullOrWhiteSpace(player.Name) ? "Unknown" : player.Name.Trim();
            return player.Race == Commander.None ? name : $"{name} ({player.Race})";
        }
    }

    public SpawnDto? GetSpawn(ToonIdDto toonId)
    {
        var player = _replayDetails.Replay.Players.FirstOrDefault(p => p.Player.ToonId == toonId);
        if (player == null)
        {
            return null;
        }
        return player.Spawns.FirstOrDefault(s => s.Breakpoint == Breakpoint)
            ?? player.Spawns.FirstOrDefault(f => f.Breakpoint == Breakpoint.All);
    }

    public SpawnDto? GetSpawn(ReplayPlayerDto player)
    {
        return player.Spawns.FirstOrDefault(s => s.Breakpoint == Breakpoint)
            ?? player.Spawns.FirstOrDefault(f => f.Breakpoint == Breakpoint.All);
    }

    public ReplayPlayerDto? GetPlayer(ToonIdDto toonId)
    {
        return _replayDetails.Replay.Players.FirstOrDefault(p => p.Player.ToonId == toonId);
    }

    public (string, string) GetExp2Win()
    {
        if (_replayDetails.ReplayRatings.Count == 0)
        {
            return (string.Empty, string.Empty);
        }
        var rating = _replayDetails.ReplayRatings
            .Where(x => x.RatingType == RatingType)
            .Select(s => s.ExpectedWinProbability)
            .FirstOrDefault();
        string colorClass;
        if (rating <= 0.5)
        {
            colorClass = "text-warning";
        }
        else
        {
            colorClass = "text-danger";
        }
        return (colorClass, rating.ToString("p0"));
    }

    public static string GetNumberString(int? num)
    {
        if (num == null)
        {
            return string.Empty;
        }
        if (num > 1000000)
        {
            return (num.Value / 1000000.0).ToString("N2") + "m";
        }
        else if (num > 1000)
        {
            return (num.Value / 1000.0).ToString("N2") + "k";
        }
        else
        {
            return num.Value.ToString("N0");
        }
    }

    public static string GetNumberString(double? num)
    {
        if (num == null)
        {
            return string.Empty;
        }
        if (num > 1000000)
        {
            return (num.Value / 1000000.0).ToString("N2") + "m";
        }
        else if (num > 1000)
        {
            return (num.Value / 1000.0).ToString("N2") + "k";
        }
        else
        {
            return num.Value.ToString("N2");
        }
    }

    public static string GetRegionString(int regionId)
    {
        return Data.GetRegionString(regionId);
    }

    public string GetAvgRating(int team)
    {
        if (_replayDetails.ReplayRatings.Count == 0)
        {
            return string.Empty;
        }

        var toonIds = _replayDetails.Replay.Players
            .Where(x => team == 1 ? x.GamePos <= 3 : x.GamePos > 3)
            .Select(s => s.Player.ToonId).ToHashSet();

        var ratings = _replayDetails.ReplayRatings
            .Where(x => x.RatingType == RatingType)
            .SelectMany(m => m.ReplayPlayerRatings.Where(x => toonIds.Contains(x.ToonId))
            .Select(s => s.RatingBefore))
            .ToList();
        if (ratings.Count == 0)
        {
            return string.Empty;
        }
        return ratings.Average().ToString("N0");
    }

    public string GetAvgIncome(List<ReplayPlayerDto> players)
    {
        return GetNumberString(players
            .SelectMany(p => p.Spawns)
            .Where(s => s.Breakpoint == Breakpoint || s.Breakpoint == Breakpoint.All)
            .Select(s => s.Income)
            .DefaultIfEmpty(0)
            .Average());
    }

    public string GetAvgArmy(List<ReplayPlayerDto> players)
    {
        return GetNumberString(players
            .SelectMany(p => p.Spawns)
            .Where(s => s.Breakpoint == Breakpoint || s.Breakpoint == Breakpoint.All)
            .Select(s => s.ArmyValue)
            .DefaultIfEmpty(0)
            .Average());
    }

    public string GetAvgKills(List<ReplayPlayerDto> players)
    {
        return GetNumberString(players
            .SelectMany(p => p.Spawns)
            .Where(s => s.Breakpoint == Breakpoint || s.Breakpoint == Breakpoint.All)
            .Select(s => s.KilledValue)
            .DefaultIfEmpty(0)
            .Average());
    }

    public string GetPlayerTableRowStyle(ReplayPlayerDto replayPlayerDto)
    {
        if (!hasLeaver && replayPlayerDto.IsMvp)
        {
            return "background-color: #00bc8c;";
        }
        else if (replayPlayerDto.Duration < _replayDetails.Replay.Duration - 90)
        {
            var percentagePlayed = Math.Round((double)replayPlayerDto.Duration / _replayDetails.Replay.Duration * 100, 2)
                .ToString(CultureInfo.InvariantCulture);

            return $"background: linear-gradient(to right, #e74c3c {percentagePlayed}%, #e74c3cbf {percentagePlayed}%);";
        }
        else if (replayPlayerDto.IsUploader)
        {
            return "background-color: #375a7f;";
        }

        return "";
    }

    private static bool HasLeaver(ReplayDto replay)
    {
        foreach (ReplayPlayerDto player in replay.Players)
        {
            if (ReplayRules.IsLeaver(replay.Duration, player.Duration))
            {
                return true;
            }
        }

        return false;
    }

    public static (double Team1, double Team2) GetMiddlePercent(ReplayDto replay, int seconds)
    {
        if (replay.Duration <= 0) return (0, 0);
        var (team1, team2) = replay.GetMiddleIncome(Math.Clamp(seconds, 0, replay.Duration));
        return (100.0 * team1 / replay.Duration, 100.0 * team2 / replay.Duration);
    }

    public bool IsWinner(ReplayPlayerDto player)
    {
        return player.TeamId == _replayDetails.Replay.WinnerTeam;
    }

    public void SetBreakpoint(Breakpoint value)
    {
        Breakpoint = value;
        UpdateBuilds();
    }

    public void UpdateBuilds()
    {
        foreach (var build in _activeBuilds.Values)
        {
            build.ReplayBuildComponent?.Update();
        }
    }

    public void ToggleBuild(ToonIdDto toonId)
    {
        var player = GetPlayer(toonId);
        if (player == null) return;

        if (_activeBuilds.Remove(toonId))
            return; // acts as toggle OFF

        _activeBuilds[toonId] = new() { Player = player }; // toggle ON
    }

    public bool PlayerBuildIsActive(ToonIdDto toonId) =>
        _activeBuilds.ContainsKey(toonId);
}
