using dsstats.shared.Interfaces;

namespace dsstats.shared;

public enum SessionRatingMode
{
    Default = 0,
    All = 1,
}

public enum SessionWindowMode
{
    Time = 0,
    Count = 1,
}

public sealed record SessionWindowSettings
{
    public SessionWindowMode Mode { get; init; }
    public int Hours { get; init; } = 6;
    public int ReplayCount { get; init; } = 10;
    public GameMode GameMode { get; init; }
    public SessionRatingMode RatingMode { get; init; }

    public SessionWindowSettings Normalize() => this with
    {
        Mode = Enum.IsDefined(Mode) ? Mode : SessionWindowMode.Time,
        Hours = Hours is 3 or 6 or 12 or 24 ? Hours : 6,
        ReplayCount = ReplayCount is 10 or 20 or 30 or 50 ? ReplayCount : 10,
        GameMode = Enum.IsDefined(GameMode) ? GameMode : GameMode.None,
        RatingMode = Enum.IsDefined(RatingMode) ? RatingMode : SessionRatingMode.Default,
    };
}

public sealed record SessionProfile(string Name, ToonIdDto ToonId);

public sealed record SessionParticipant(ToonIdDto ToonId, int TeamId);

public sealed record SessionReplaySummary(string ReplayHash, DateTime Gametime, GameMode GameMode,
    int Duration, int WinnerTeam, bool TournamentEdition, List<SessionParticipant> Players,
    CachedReplayRatings CachedRatings);

public sealed record SessionRatingUpdate(string ReplayHash, List<ReplayRatingDto> ReplayRatings);

public sealed record SessionReplay(string ReplayHash, DateTime Gametime, GameMode GameMode,
    int Duration, bool IsWin, RatingType? RatingType, double? RatingGain);

public sealed record SessionProfileRating(SessionProfile Profile, SessionReplay Replay,
    RatingType RatingType, double Rating, double RatingDelta);

public sealed record SessionReplayResult(IReadOnlyList<SessionReplay> Replays,
    IReadOnlyList<SessionProfileRating> ProfileRatings)
{
    public static SessionReplayResult Empty { get; } = new([], []);
    public long TotalDuration => Replays.Sum(r => (long)r.Duration);
    public double TotalGain => Replays.Sum(r => r.RatingGain ?? 0);
    public double Winrate => Replays.Count == 0 ? 0 : Replays.Count(r => r.IsWin) / (double)Replays.Count;
}
