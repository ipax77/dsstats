using System.Buffers.Binary;
using System.Security.Cryptography;

namespace dsstats.shared;

public static class MatchHashV1
{
    public const int Version = 1;

    public static string? Compute(ReplayDto replay)
    {
        if (replay.ResumedFromReplay == true || replay.Players is not { Count: 6 }
            || replay.Players.Any(p => p?.Player?.ToonId == null)) return null;
        return Compute(replay.RegionId, replay.GameMode, replay.Title, replay.RandomSeed,
            replay.Players.Select(p => p.Player.ToonId));
    }

    public static string? Compute(int region, GameMode mode, string title, long? seed, IEnumerable<ToonIdDto> players)
        => Encode(region, mode, title, seed, players) is { } bytes
            ? Convert.ToHexStringLower(SHA256.HashData(bytes)) : null;

    public static byte[]? Encode(int region, GameMode mode, string title, long? seed, IEnumerable<ToonIdDto> players)
    {
        uint code = mode switch
        {
            GameMode.BrawlCommanders => 1, GameMode.BrawlStandard => 2, GameMode.Commanders => 3,
            GameMode.CommandersHeroic => 4, GameMode.Gear => 5, GameMode.Sabotage => 6,
            GameMode.Standard => 7, GameMode.Switch => 8, GameMode.Tutorial => 9, _ => 0
        };
        bool te = string.Equals(title, "Direct Strike TE", StringComparison.OrdinalIgnoreCase);
        if (!te && !string.Equals(title, "Direct Strike", StringComparison.OrdinalIgnoreCase)) return null;
        if (region <= 0 || code == 0 || seed is not (>= 0 and <= uint.MaxValue)) return null;
        var roster = players.OrderBy(t => t.Region).ThenBy(t => t.Realm).ThenBy(t => t.Id).ToArray();
        if (roster.Length != 6 || roster.Distinct().Count() != 6
            || roster.Any(t => t.Region <= 0 || t.Realm <= 0 || t.Id <= 0)) return null;

        ReadOnlySpan<byte> prefix = "dsstats/match/v1"u8;
        var bytes = new byte[prefix.Length + (5 + 3 * roster.Length) * sizeof(uint)];
        prefix.CopyTo(bytes);
        int offset = prefix.Length;
        void Append(uint value)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
            offset += sizeof(uint);
        }
        Append((uint)region);
        Append(code);
        Append(te ? 1u : 0u);
        Append((uint)seed.Value);
        Append((uint)roster.Length);
        foreach (var t in roster)
        {
            Append((uint)t.Region);
            Append((uint)t.Realm);
            Append((uint)t.Id);
        }
        return bytes;
    }

    public static bool IsValid(string? digest) => digest is { Length: 64 }
        && digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static string Url(string origin, string digest)
    {
        if (!IsValid(digest) || !Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0)
            throw new ArgumentException("Invalid web origin or digest.");
        return $"{uri.GetLeftPart(UriPartial.Authority)}/r/v1/{digest}";
    }
}

public sealed record ReplayMetadataUpdate(string Hash, DateTime Gametime, long? RandomSeed, int? RecordingDurationMs);
public sealed record ReplayMetadataResult(string Hash, string Status);
