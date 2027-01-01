using dsstats.shared;
using dsstats.shared.Interfaces;

namespace dsstats.dbServices.Stats;

public interface IStatsProvider
{
    StatsType StatsType { get; }
    Task<IStatsResponse> GetStatsUntypedAsync(StatsRequest request, CancellationToken token = default);
    Task<IStatsResponse> GetUserStatsUntypedAsync(StatsRequest request, ToonIdDto toonId, CancellationToken token = default);
}

public interface IStatsProvider<T> : IStatsProvider where T : IStatsResponse
{
    Task<T> GetStatsAsync(StatsRequest request, CancellationToken token = default);
    Task<T> GetUserStatsAsync(StatsRequest request, ToonIdDto toonId, CancellationToken token = default);
}

public abstract class StatsProviderBase<T> : IStatsProvider<T> where T : IStatsResponse
{
    public abstract StatsType StatsType { get; }
    public abstract Task<T> GetStatsAsync(StatsRequest request, CancellationToken token = default);
    public abstract Task<T> GetUserStatsAsync(StatsRequest request, ToonIdDto toonId, CancellationToken token = default);

    async Task<IStatsResponse> IStatsProvider.GetStatsUntypedAsync(StatsRequest request, CancellationToken token)
        => await GetStatsAsync(request, token);
    async Task<IStatsResponse> IStatsProvider.GetUserStatsUntypedAsync(StatsRequest request, ToonIdDto toonId, CancellationToken token)
        => await GetUserStatsAsync(request, toonId, token);
}

public sealed class StatsService(IEnumerable<IStatsProvider> providers) : IStatsService
{
    private readonly Dictionary<StatsType, IStatsProvider> providers = providers.ToDictionary(p => p.StatsType, p => p);

    public async Task<T> GetStatsAsync<T>(StatsType type, StatsRequest request, CancellationToken token = default)
        where T : IStatsResponse
    {
        if (!providers.TryGetValue(type, out var provider))
            throw new InvalidOperationException($"No provider registered for type '{type}'.");

        var result = await provider.GetStatsUntypedAsync(request, token);

        if (result is not T typed)
            throw new InvalidCastException($"Provider for {type} did not return {typeof(T).Name}.");

        return typed;
    }

    public async Task<T> GetUserStatsAsync<T>(StatsType type, StatsRequest request, ToonIdDto toonId, CancellationToken token = default)
    {
        if (!providers.TryGetValue(type, out var provider))
            throw new InvalidOperationException($"No provider registered for type '{type}'.");

        var result = await provider.GetUserStatsUntypedAsync(request, toonId, token);

        if (result is not T typed)
            throw new InvalidCastException($"Provider for {type} did not return {typeof(T).Name}.");

        return typed;
    }
}

public static class StatsRequestExtensions
{
    internal static StatsRequest Snapshot(this StatsRequest request)
    {
        static FilterRange<T> Copy<T>(FilterRange<T> range) => new() { From = range.From, To = range.To };
        return new()
        {
            Type = request.Type,
            RatingType = request.RatingType,
            TimePeriod = request.TimePeriod,
            WithLeavers = request.WithLeavers,
            Interest = request.Interest,
            Comparison = request.Comparison,
            Brawl = request.Brawl is { } b ? b with { Modifiers = [.. b.Modifiers] } : null,
            Filter = request.Filter is { } f ? new()
            {
                DateRange = Copy(f.DateRange),
                RatingRange = Copy(f.RatingRange),
                DurationRange = Copy(f.DurationRange),
                Exp2WinRange = Copy(f.Exp2WinRange),
                TeamRatingRange = Copy(f.TeamRatingRange)
            } : null
        };
    }

    public static string GetMemKey(this StatsRequest request, StatsType statsType, ToonIdDto? player = null)
    {
        var scope = player is null ? "global"
            : FormattableString.Invariant($"player|{player.Region}|{player.Realm}|{player.Id}");
        var interest = statsType is StatsType.Synergy or StatsType.Timeline ? "all" : request.Interest.ToString();
        var key = FormattableString.Invariant($"stats:v2:{statsType}|{scope}|{request.RatingType}|{interest}|{request.WithLeavers}");
        if (statsType == StatsType.Brawl && request.Brawl is { } b)
        {
            var f = BrawlStatsProvider.ResolveFilter(request);
            return key + FormattableString.Invariant($"|{f.FromDate.Ticks}|{f.ToDate.Ticks}|{f.HasToDate}|{f.RatingFrom}|{f.RatingTo}|{f.TeamRatingFrom}|{f.TeamRatingTo}|{f.DurationFrom}|{f.DurationTo}|{f.Exp2WinFrom}|{f.Exp2WinTo}|{b.View}|{b.RegionId}|{b.IncludeScheduled}|{b.Exact}|{BrawlStatsOptions.Key(b.Modifiers)}|{b.Page}");
        }

        if (request.Comparison is { } comparison)
            key += FormattableString.Invariant($"|compare|{comparison.ChangeDate.Date.Ticks}|{comparison.AfterToDate.Date.Ticks}");

        if (request.Filter is not { } filter)
            return $"{key}|period|{request.TimePeriod}";

        return key
            + FormattableString.Invariant($"|dates|{filter.DateRange.From.Ticks}|{filter.DateRange.To.Ticks}")
            + FormattableString.Invariant($"|rating|{filter.RatingRange.From}|{filter.RatingRange.To}")
            + FormattableString.Invariant($"|duration|{filter.DurationRange.From}|{filter.DurationRange.To}")
            + FormattableString.Invariant($"|exp|{filter.Exp2WinRange.From}|{filter.Exp2WinRange.To}")
            + FormattableString.Invariant($"|team|{filter.TeamRatingRange.From}|{filter.TeamRatingRange.To}");
    }
}
