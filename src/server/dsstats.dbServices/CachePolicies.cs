using Microsoft.Extensions.Caching.Hybrid;

namespace dsstats.dbServices;

internal static class CachePolicies
{
    internal static readonly HybridCacheEntryOptions LookupOnly = new() { Flags = HybridCacheEntryFlags.DisableUnderlyingData };
    internal static readonly HybridCacheEntryOptions Live = new() { Expiration = TimeSpan.FromMinutes(15) };
    internal static readonly HybridCacheEntryOptions Hourly = new() { Expiration = TimeSpan.FromHours(1) };
    internal static readonly HybridCacheEntryOptions Stats = new() { Expiration = TimeSpan.FromHours(3) };
    internal static readonly HybridCacheEntryOptions CommanderStrength = new() { Expiration = TimeSpan.FromHours(12) };
    internal static readonly HybridCacheEntryOptions Percentile = new() { Expiration = TimeSpan.FromHours(20) };
    internal static readonly HybridCacheEntryOptions Daily = new() { Expiration = TimeSpan.FromDays(1) };

    // HybridCache 10 serializes even immutable local writes for sizing. Brawl and
    // upgrade snapshots omit large collections from that JSON. Their full objects
    // stay in memory, so keep them local and don't use JSON size as a RAM budget.
    internal static readonly HybridCacheEntryOptions LocalLookupOnly = new()
    {
        Flags = HybridCacheEntryFlags.DisableUnderlyingData | HybridCacheEntryFlags.DisableDistributedCache
    };
    internal static readonly HybridCacheEntryOptions LocalLive = new()
    {
        Expiration = Live.Expiration, Flags = HybridCacheEntryFlags.DisableDistributedCache
    };
    internal static readonly HybridCacheEntryOptions LocalDaily = new()
    {
        Expiration = Daily.Expiration, Flags = HybridCacheEntryFlags.DisableDistributedCache
    };
    internal static readonly HybridCacheEntryOptions LocalStats = new()
    {
        Expiration = Stats.Expiration, Flags = HybridCacheEntryFlags.DisableDistributedCache
    };
}
