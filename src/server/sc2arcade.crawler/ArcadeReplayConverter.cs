using dsstats.shared;
using dsstats.shared.Arcade;
using sc2arcade.crawler.V2;

namespace sc2arcade.crawler;

/// <summary>Shared eligibility and conversion rules for live import and archive inspection.</summary>
public static class ArcadeReplayConverter
{
    public const string BrawlCommandersVariant = "Weekly Brawl Cmdrs";

    private static GameMode GetGameMode(string variant) => variant switch
    {
        "3V3" or "Standard" => GameMode.Standard,
        "3V3 Commanders" or "Commanders" => GameMode.Commanders,
        "Heroic Commanders" => GameMode.CommandersHeroic,
        BrawlCommandersVariant => GameMode.BrawlCommanders,
        _ => GameMode.None
    };

    public static ArcadeReplayDto? Convert(Lobby lobby)
    {
        var mode = GetGameMode(lobby.Variant);
        if (mode == GameMode.None || lobby.State != "match" || lobby.WinningTeam is not (0 or 1 or 2)
            || (lobby.Players.Any(p => p.Team == 0) && lobby.Players.Any(p => p.Team == 2)))
            return null;

        var humans = lobby.Roster.Where(s => s.Kind == "human").ToList();
        if (humans.Count != 6 || humans.Select(s => s.Slot).Distinct().Count() != 6
            || humans.Select(s => s.Handle).Distinct().Count() != 6
            || humans.Count(s => s.Team == 1) != 3 || humans.Count(s => s.Team == 2) != 3)
            return null;

        // Join by full handle. Roster teams and slot numbers are the values stored by v1.
        var matchPlayers = lobby.Players.ToDictionary(p => p.Handle);
        if (matchPlayers.Keys.Except(humans.Select(s => s.Handle)).Any()) return null;
        var players = new List<ArcadeReplayPlayerDto>(6);
        int? winnerTeam = null;
        foreach (var slot in humans)
        {
            var handle = slot.Handle?.Split('-');
            if (handle is not [var regionText, "S2", var realmText, var idText]
                || !int.TryParse(regionText, out var region) || region != lobby.RegionId
                || !int.TryParse(realmText, out var realm) || realm <= 0
                || !int.TryParse(idText, out var id) || id <= 0 || slot.Slot <= 0
                || string.IsNullOrWhiteSpace(slot.Name))
                return null;
            if (matchPlayers.TryGetValue(slot.Handle!, out var participant) && participant.Result == "win")
            {
                if (winnerTeam.HasValue && winnerTeam != slot.Team) return null;
                winnerTeam = slot.Team;
            }
            string name = slot.Name;
            int suffix = name.LastIndexOf('#');
            if (suffix > 0 && int.TryParse(name.AsSpan(suffix + 1), out _)) name = name[..suffix];
            players.Add(new() { SlotNumber = slot.Slot, Team = slot.Team!.Value,
                Player = new() { Name = name, ToonId = new() { Region = region, Realm = realm, Id = id } } });
        }
        if (winnerTeam == null) return null;
        return new()
        {
            RegionId = lobby.RegionId, BnetBucketId = lobby.Epoch, BnetRecordId = lobby.Id,
            S2gsHash = lobby.Hash,
            RandomSeed = lobby.RandomSeed,
            DurationSeconds = lobby.DurationSeconds,
            LobbyMode = lobby.LobbyMode switch
            {
                null => null,
                "public" => ArcadeLobbyMode.Public,
                "private" => ArcadeLobbyMode.Private,
                "matchmade" => ArcadeLobbyMode.Matchmade,
                _ => ArcadeLobbyMode.Unknown
            },
            EndedAt = lobby.EndedAt?.UtcDateTime,
            GameMode = mode, CreatedAt = lobby.CreatedAt.UtcDateTime,
            Duration = lobby.EndedAt is { } end && lobby.ClosedAt is { } close && end >= close
                ? System.Convert.ToInt32((end - close).TotalSeconds) : 0,
            WinnerTeam = winnerTeam.Value, PlayerCount = players.Count, Players = players
        };
    }

    public static ArcadeConversion Convert(LobbyResult result)
    {
        if (result.SlotsHumansTaken != 6) return new(null, "HumanCountNotSix");
        if (result.Match == null || result.Match.ProfileMatches.Count == 0)
            return new(null, "MissingMatchResults");

        GameMode mode = GetGameMode(result.MapVariantMode);
        // Legacy v1 archives have no seeds. Keep their original eligibility on re-import.
        if (mode is GameMode.None or GameMode.BrawlCommanders) return new(null, "UnsupportedGameMode");
        var winners = result.Match.ProfileMatches.Where(p => p.Decision == "win").ToList();
        if (winners.Count == 0) return new(null, "NoWinners");
        int team1 = 0, team2 = 0;
        foreach (var winner in winners)
        {
            var slot = result.Slots.FirstOrDefault(s => s.Profile?.ProfileId == winner.Profile.ProfileId
                && s.Profile.RealmId == winner.Profile.RealmId && s.Profile.RegionId == winner.Profile.RegionId);
            if (slot?.Team == 1) team1++;
            if (slot?.Team == 2) team2++;
        }
        bool unknownWinner = team1 == team2;
        if (result.Match.ProfileMatches.Any(p => p.Profile.ProfileId == 0))
            return new(null, "MatchProfileIdZero", unknownWinner);
        if (result.Slots.Any(s => s.Profile?.ProfileId == 0))
            return new(null, "SlotProfileIdZero", unknownWinner);

        return new(new ArcadeReplayDto
        {
            RegionId = result.RegionId,
            BnetRecordId = result.BnetRecordId,
            BnetBucketId = result.BnetBucketId,
            GameMode = mode,
            CreatedAt = result.CreatedAt,
            Duration = result.Match.CompletedAt == null || result.ClosedAt == null ? 0
                : System.Convert.ToInt32((result.Match.CompletedAt.Value - result.ClosedAt.Value).TotalSeconds),
            PlayerCount = 6,
            WinnerTeam = unknownWinner ? 0 : team1 > team2 ? 1 : 2,
            Players = result.Slots.Select(s => new ArcadeReplayPlayerDto
            {
                SlotNumber = s.SlotNumber ?? 0,
                Team = s.Team ?? 0,
                Player = new()
                {
                    Name = s.Name,
                    ToonId = new()
                    {
                        Realm = s.Profile?.RealmId ?? 0,
                        Region = s.Profile?.RegionId ?? 0,
                        Id = s.Profile?.ProfileId ?? 0
                    }
                }
            }).ToList()
        }, null, unknownWinner);
    }
}

public record ArcadeConversion(ArcadeReplayDto? Replay, string? RejectionReason, bool UnknownWinner = false);
