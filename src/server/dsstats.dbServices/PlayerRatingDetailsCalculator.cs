using dsstats.shared;

namespace dsstats.dbServices;

internal static class PlayerRatingDetailsCalculator
{
    internal const int RecentReplayCount = 12;
    private static readonly TimePeriod _defaultGainTimePeriod = TimePeriod.Last90Days;

    // Replays must be ordered by Gametime, then ReplayId.
    internal static RatingDetails Calculate(
        List<PlayerReplayData> replays,
        Dictionary<int, PlayerReplayRatingData> ratings,
        int playerId, DateTime? today = null,
        bool includeHistory = true, bool includeRecent = true, bool includeRelationships = true)
    {
        var state = new StatsState { Past90Days = (today ?? DateTime.Today).AddDays(-90) };

        int total = replays.Count;
        for (int i = 0; i < total; i++)
        {
            var replay = replays[i];
            ratings.TryGetValue(replay.ReplayId, out var rating);

            var ctx = BuildReplayContext(replay, rating, playerId, i, total);

            ProcessGameMode(state, ctx);
            if (includeRecent) ProcessLastReplays(state, ctx);
            ProcessSelfPlayer(state, ctx, includeHistory);
            if (includeRelationships) ProcessOtherPlayers(state, ctx);
        }

        return BuildFinalDetails(state);
    }

    private static ReplayContext BuildReplayContext(
        PlayerReplayData replay,
        PlayerReplayRatingData? rating,
        int playerId,
        int index,
        int totalCount)
    {
        var selfPlayer = replay.Players.FirstOrDefault(p => p.PlayerId == playerId);

        var dict = new Dictionary<int, PlayerReplayParticipantRatingData>();
        if (rating is not null)
        {
            foreach (var playerRating in rating.PlayerRatings)
                dict.TryAdd(playerRating.PlayerId, playerRating);
        }
        dict.TryGetValue(playerId, out var selfRating);

        return new ReplayContext(replay, rating, selfPlayer, selfRating, dict, index, totalCount);
    }

    private static void ProcessGameMode(StatsState s, ReplayContext ctx)
    {
        var gm = ctx.Replay.GameMode;
        s.GameModeCounts[gm] = s.GameModeCounts.GetValueOrDefault(gm) + 1;
    }

    private static void ProcessLastReplays(StatsState s, ReplayContext ctx)
    {
        // Keep up to 12 most recent replays.
        if (ctx.Index < ctx.TotalCount - RecentReplayCount)
            return;

        var replay = ctx.Replay;
        var rating = ctx.Rating;

        var dto = new ReplayListDto
        {
            ReplayHash = replay.ReplayHash,
            Gametime = replay.Gametime,
            GameMode = replay.GameMode,
            Duration = replay.Duration,
            WinnerTeam = replay.WinnerTeam,
            CommandersTeam1 = replay.Players
                .Where(p => p.TeamId == 1)
                .OrderBy(p => p.GamePos)
                .Select(s => s.Race).ToList(),
            CommandersTeam2 = replay.Players
                .Where(p => p.TeamId == 2)
                .OrderBy(p => p.GamePos)
                .Select(s => s.Race).ToList(),
            Exp2Win = rating?.ExpectedWinProbability,
            AvgRating = rating?.AvgRating,
            LeaverType = rating?.LeaverType ?? LeaverType.None,
            PlayerPos = ctx.SelfPlayer?.GamePos ?? 0,
            PlayerGain = ctx.SelfRating?.RatingDelta ?? 0
        };

        s.LastReplays.Add(dto);
    }

    private static void ProcessSelfPlayer(StatsState s, ReplayContext ctx, bool includeHistory)
    {
        var self = ctx.SelfPlayer;
        if (self is null)
            return;

        // Commander counts
        s.CommanderCounts[self.Race] = s.CommanderCounts.GetValueOrDefault(self.Race) + 1;

        // Position stats
        if (self.GamePos > 0)
        {
            if (!s.PosStats.TryGetValue(self.GamePos, out var posStat) || posStat is null)
            {
                posStat = new PosPlayerStats
                {
                    GamePos = self.GamePos,
                    Count = 1,
                    Wins = self.TeamId == ctx.Replay.WinnerTeam ? 1 : 0
                };
                s.PosStats[self.GamePos] = posStat;
            }
            else
            {
                posStat.Count++;
                if (self.TeamId == ctx.Replay.WinnerTeam)
                    posStat.Wins++;
            }
        }

        // If rated (self rating exists), update rating-related stats
        if (ctx.SelfRating is not null)
        {

            // Avg gains in last 90 days by commander
            if (ctx.Replay.Gametime >= s.Past90Days)
            {
                if (!s.CommanderAvgGains.TryGetValue(self.Race, out var avgGain) || avgGain is null)
                {
                    avgGain = new PlayerCmdrAvgGain
                    {
                        Commander = self.Race,
                        Count = 1,
                        AvgGain = ctx.SelfRating.RatingDelta,
                        Wins = self.TeamId == ctx.Replay.WinnerTeam ? 1 : 0
                    };
                    s.CommanderAvgGains[self.Race] = avgGain;
                }
                else
                {
                    avgGain.Count++;
                    avgGain.AvgGain += ctx.SelfRating.RatingDelta;
                    if (self.TeamId == ctx.Replay.WinnerTeam)
                        avgGain.Wins++;
                }
            }

            if (includeHistory)
                s.History.Add(ctx.Replay.Gametime, self.TeamId == ctx.Replay.WinnerTeam,
                    ctx.SelfRating.RatingBefore + ctx.SelfRating.RatingDelta, ctx.SelfRating.Games);
        }
    }

    private static void ProcessOtherPlayers(StatsState s, ReplayContext ctx)
    {
        // We only process teammates/opponents if there's an interest player and we have rating data for other players
        var interest = ctx.SelfPlayer;
        var interestRating = ctx.SelfRating;
        if (interest is null || ctx.Rating is null)
            return;

        // Build fast lookup for player ratings (already provided in ctx)
        var ratingsById = ctx.RatingsByPlayerId;

        foreach (var player in ctx.Replay.Players)
        {
            if (player.PlayerId == interest.PlayerId)
                continue;

            if (!ratingsById.TryGetValue(player.PlayerId, out var playerRating) || playerRating is null)
                continue;

            // Determine which dictionary (teammates or opponents)
            var toonId = new ToonIdRec(player.ToonId.Region, player.ToonId.Realm, player.ToonId.Id);
            var targetDict = player.TeamId == interest.TeamId ? s.Teammates : s.Opponents;

            if (!targetDict.TryGetValue(toonId, out var otherStats) || otherStats is null)
            {
                otherStats = new OtherPlayerStats
                {
                    Player = new PlayerDto
                    {
                        ToonId = new ToonIdDto
                        {
                            Region = player.ToonId.Region,
                            Realm = player.ToonId.Realm,
                            Id = player.ToonId.Id
                        }
                    },
                    Count = 1,
                    AvgGain = (float?)interestRating?.RatingDelta ?? 0f,
                    Wins = player.TeamId == ctx.Replay.WinnerTeam ? 1 : 0
                };
                targetDict[toonId] = otherStats;
            }
            else
            {
                otherStats.Count++;
                otherStats.AvgGain += (float?)interestRating?.RatingDelta ?? 0f;
                if (player.TeamId == ctx.Replay.WinnerTeam)
                    otherStats.Wins++;
            }

            // Track teammate/opponent average rating
            if (player.TeamId == interest.TeamId)
            {
                s.TeammateRatings += Convert.ToInt32(playerRating.RatingBefore);
                s.TeammateRatingsCount++;
            }
            else
            {
                s.OpponentRatings += Convert.ToInt32(playerRating.RatingBefore);
                s.OpponentRatingsCount++;
            }
        }
    }

    private static RatingDetails BuildFinalDetails(StatsState s)
    {
        foreach (var gain in s.CommanderAvgGains.Values)
            gain.AvgGain = Math.Round(gain.AvgGain / gain.Count, 2);
        foreach (var other in s.Teammates.Values.Concat(s.Opponents.Values))
            other.AvgGain = MathF.Round(other.AvgGain / other.Count, 2);

        var details = new RatingDetails
        {
            GameModes = s.GameModeCounts
                .Select(kvp => new GameModeCount { GameMode = kvp.Key, Count = kvp.Value })
                .ToList(),

            Commanders = s.CommanderCounts
                .Select(kvp => new CommanderCount { Commander = kvp.Key, Count = kvp.Value })
                .ToList(),

            Ratings = s.History.Ratings,

            Replays = s.LastReplays.AsEnumerable().Reverse().ToList(),

            AvgGainResponses = new List<CmdrAvgGainResponse>
                {
                    new CmdrAvgGainResponse
                    {
                        TimePeriod = _defaultGainTimePeriod,
                        AvgGains = s.CommanderAvgGains.Values.ToList()
                    }
                },

            TeammateStats = s.Teammates.Values.Where(x => x.Count > 10).ToList(),
            OpponentStats = s.Opponents.Values.Where(x => x.Count > 10).ToList(),
            PosStats = s.PosStats.Values.ToList(),
            AvgTeammateRating = s.TeammateRatingsCount == 0 ? 0 : (int)(s.TeammateRatings / s.TeammateRatingsCount),
            AvgOpponentRating = s.OpponentRatingsCount == 0 ? 0 : (int)(s.OpponentRatings / s.OpponentRatingsCount),
            LongestWinStreak = s.History.LongestWinStreak,
            LongestLoseStreak = s.History.LongestLoseStreak,
            CurrentStreak = s.History.CurrentStreak,
            TopRating = s.History.TopRating
        };

        return details;
    }

    private sealed class StatsState
    {
        public Dictionary<GameMode, int> GameModeCounts { get; } = new();
        public Dictionary<Commander, int> CommanderCounts { get; } = new();
        public Dictionary<Commander, PlayerCmdrAvgGain> CommanderAvgGains { get; } = new();
        public List<ReplayListDto> LastReplays { get; } = new();
        public Dictionary<ToonIdRec, OtherPlayerStats> Teammates { get; } = new();
        public Dictionary<ToonIdRec, OtherPlayerStats> Opponents { get; } = new();
        public Dictionary<int, PosPlayerStats> PosStats { get; } = new();
        public PlayerRatingHistory History { get; } = new();
        public long TeammateRatings { get; set; } = 0;
        public long OpponentRatings { get; set; } = 0;
        public int TeammateRatingsCount { get; set; } = 0;
        public int OpponentRatingsCount { get; set; } = 0;

        public DateTime Past90Days { get; set; }
    }

    private sealed record ReplayContext(
        PlayerReplayData Replay,
        PlayerReplayRatingData? Rating,
        PlayerReplayParticipantData? SelfPlayer,
        PlayerReplayParticipantRatingData? SelfRating,
        Dictionary<int, PlayerReplayParticipantRatingData> RatingsByPlayerId,
        int Index,
        int TotalCount
    );
}
