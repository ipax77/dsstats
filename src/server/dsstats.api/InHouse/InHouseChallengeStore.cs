using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace dsstats.api.InHouse;

// FIDO options are process-local state. Only a successful completion consumes them.
public sealed class InHouseChallengeStore(IMemoryCache cache, IOptions<InHouseAuthOptions> options)
{
    internal void Store<T>(Guid id, T pending) where T : class =>
        cache.Set(id, pending, options.Value.ChallengeLifetime);

    internal T Get<T>(Guid id) where T : class =>
        cache.TryGetValue(id, out T? value) && value != null ? value : throw new InvalidOperationException("Challenge expired or invalid.");

    internal void Remove(Guid id) => cache.Remove(id);
}
