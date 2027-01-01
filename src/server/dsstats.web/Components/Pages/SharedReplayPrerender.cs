using dsstats.shared;
using Microsoft.Extensions.Caching.Memory;

namespace dsstats.web.Components.Pages;

// Only the random key travels through Blazor state. Each page load still checks
// public visibility via the API, even when another visitor just opened the same link.
internal sealed class SharedReplayPrerender
{
    private ReplayDetails? replay;

    public static Guid? Store(IMemoryCache cache, ReplayDetails details)
    {
        if (!MatchHashV1.IsValid(details.PublicMatchDigest)) return null;
        var key = Guid.NewGuid();
        cache.Set((key, details.PublicMatchDigest), new SharedReplayPrerender { replay = details },
            TimeSpan.FromSeconds(30));
        return key;
    }

    public static ReplayDetails? Take(IMemoryCache cache, Guid key, string digest)
    {
        if (!cache.TryGetValue((key, digest), out SharedReplayPrerender? entry) || entry == null)
            return null;

        cache.Remove((key, digest));
        return Interlocked.Exchange(ref entry.replay, null);
    }
}
