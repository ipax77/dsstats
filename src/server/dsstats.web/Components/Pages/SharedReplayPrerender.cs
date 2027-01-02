using dsstats.shared;
using Microsoft.Extensions.Caching.Memory;

namespace dsstats.web.Components.Pages;

// Only the random key travels through Blazor state. Each page load still checks
// public visibility via the API, even when another visitor just opened the same link.
internal sealed class SharedReplayPrerender(IMemoryCache cache)
{
    private sealed class Entry(ReplayDetails details)
    {
        private ReplayDetails? replay = details;
        public ReplayDetails? Take() => Interlocked.Exchange(ref replay, null);
    }

    public Guid? Store(ReplayDetails details)
    {
        if (!MatchHashV1.IsValid(details.PublicMatchDigest)) return null;
        var key = Guid.NewGuid();
        cache.Set((key, details.PublicMatchDigest), new Entry(details),
            TimeSpan.FromSeconds(30));
        return key;
    }

    public ReplayDetails? Take(Guid key, string digest)
    {
        if (!cache.TryGetValue((key, digest), out Entry? entry) || entry == null)
            return null;

        cache.Remove((key, digest));
        return entry.Take();
    }
}
