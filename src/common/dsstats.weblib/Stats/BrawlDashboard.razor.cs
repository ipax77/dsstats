using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using System.Web;
using System.Globalization;

namespace dsstats.weblib.Stats;

public partial class BrawlDashboard : IDisposable
{
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private IStatsService Stats { get; set; } = null!;

    private BrawlStatsResponse? data;
    private StatsRequest request = new();
    private BrawlFocus focus = new("", false);
    private string? loadedKey, error;
    private BrawlMetric metric;
    private bool loading, history, auras, current, builds, disposed;
    private BrawlAura aura;
    private CancellationTokenSource? pending;
    private readonly HashSet<string> submittedFilters = [];
    private int region;
    private bool decoded, leavers;
    private DateTime? from, through;
    private StatsFilter filter = new();
    private DateTime Today => DateTime.UtcNow.Date;
    private BrawlColumn? Selected => data?.Columns.FirstOrDefault(c => c.Key == focus.Key && c.Exact == focus.Exact)
        ?? (focus.Key.Length == 0 || metric == BrawlMetric.Overall ? data?.Columns.MaxBy(c => c.Games) : null);

    protected override Task OnInitializedAsync()
    {
        Navigation.LocationChanged += LocationChanged;
        return Load();
    }

    private void LocationChanged(object? sender, LocationChangedEventArgs args)
    {
        if (!disposed && Navigation.ToBaseRelativePath(args.Location).Split('?', '#')[0] == "brawl")
            _ = InvokeAsync(Load);
    }

    private async Task Load()
    {
        pending?.Cancel();
        var query = HttpUtility.ParseQueryString(new Uri(Navigation.Uri).Query);
        string Get(string key) => query[key] ?? "";
        DateTime? Date(string key) => DateTime.TryParseExact(Get(key), "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
        void Range(string key, FilterRange<int> range)
        {
            if (Get(key).Split('-') is [var a, var b] && int.TryParse(a, out var min) && int.TryParse(b, out var max))
                (range.From, range.To) = (min, max);
        }

        var appliedRegion = int.TryParse(Get("region"), out var id) ? id : 0;
        var start = Date("from");
        var end = Date("through");
        var decodedOnly = Get("decoded") == "1";
        var includeLeavers = Get("leavers") == "1";
        metric = Get("metric") switch
        {
            "overall" => BrawlMetric.Overall,
            "difference" => BrawlMetric.Difference,
            _ => BrawlMetric.Strength
        };
        history = Get("view") == "history";
        auras = Get("view") == "auras";
        builds = Get("view") == "builds";
        current = Get("view") == "current";
        aura = Enum.TryParse<BrawlAura>(Get("aura"), out var choice) && Enum.IsDefined(choice)
            ? choice : BrawlAura.Unknown;
        int? slots = null;
        if ((auras || builds) && query["slots"] != null) slots = int.TryParse(Get("slots"), out var n) ? n : 0;
        var applied = new StatsFilter
        {
            DateRange = new() { From = start ?? new DateTime(2010, 1, 1), To = (end ?? Today).Date.AddDays(end == DateTime.MaxValue.Date ? 0 : 1) }
        };
        Range("rating", applied.RatingRange);
        Range("team", applied.TeamRatingRange);
        Range("duration", applied.DurationRange);
        Range("expectation", applied.Exp2WinRange);
        // A previous Apply can finish navigating while the user is editing the next filter.
        if (!submittedFilters.Remove(Navigation.Uri))
        {
            (region, from, through, decoded, leavers) = (appliedRegion, start, end, decodedOnly, includeLeavers);
            static FilterRange<int> Copy(FilterRange<int> r) => new() { From = r.From, To = r.To };
            filter = new StatsFilter
            {
                RatingRange = Copy(applied.RatingRange), TeamRatingRange = Copy(applied.TeamRatingRange),
                DurationRange = Copy(applied.DurationRange), Exp2WinRange = Copy(applied.Exp2WinRange)
            };
        }
        var exactView = auras || builds || current;
        var names = Get(exactView ? "combo" : "mod").Split(',', StringSplitOptions.RemoveEmptyEntries);
        var commander = Enum.TryParse<Commander>(Get("cmdr"), out var c) && BrawlStatsOptions.IsCommander(c)
            ? c : Commander.None;
        if (builds)
        {
            if (query["cmdr"] == null) commander = Commander.Raynor;
            if (query["aura"] == null) aura = BrawlAura.Ice;
            slots ??= 4;
        }
        focus = new(BrawlStatsOptions.Key(names), exactView ? names.Length > 0 : Get("exact") == "1",
            !exactView && metric == BrawlMetric.Overall ? Commander.None : commander, Get("detail") == "1");
        // A single presence column is already part of the unfiltered matrix.
        var extra = names.Length > 1 || focus.Exact;
        request = new StatsRequest
        {
            Type = StatsType.Brawl, RatingType = RatingType.Brawl, WithLeavers = includeLeavers,
            Interest = builds || current ? commander : Commander.None,
            TimePeriod = TimePeriod.AllTime, Filter = applied,
            Brawl = new()
            {
                View = current ? BrawlStatsView.Current : builds ? BrawlStatsView.Builds :
                    auras ? BrawlStatsView.Auras : BrawlStatsView.Matrix,
                AuraSlots = slots, Aura = builds ? aura : BrawlAura.Unknown,
                LatestRun = current ? Get("run") != "all" : builds && Get("run") == "latest",
                RankBuilds = builds && Get("order") == "gain",
                Page = builds && int.TryParse(Get("page"), out var page) ? page : 0,
                IncludeScheduled = !auras && !decodedOnly, RegionId = appliedRegion, Modifiers = extra ? names : [], Exact = focus.Exact
            }
        };
        error = BrawlStatsOptions.Validate(request);
        var key = System.Text.Json.JsonSerializer.Serialize(request);
        loading = false;
        if (error != null || key == loadedKey && data != null && DateTime.UtcNow - data.AsOfUtc < TimeSpan.FromHours(3)
            && (data.RecentAsOfUtc is not DateTime recent || DateTime.UtcNow - recent < BrawlCurrent.CacheDuration))
        {
            StateHasChanged();
            return;
        }
        using var source = new CancellationTokenSource();
        pending = source;
        loading = true;
        StateHasChanged();
        try
        {
            var next = await Stats.GetStatsAsync<BrawlStatsResponse>(StatsType.Brawl, request, source.Token);
            if (!source.IsCancellationRequested)
            {
                data = next;
                loadedKey = key;
            }
        }
        catch (Exception) when (source.IsCancellationRequested) { }
        catch (Exception)
        {
            error = "Could not load Brawl stats. Check the API connection and retry.";
        }
        finally
        {
            if (pending == source)
            {
                pending = null;
                loading = false;
                if (!disposed) StateHasChanged();
            }
        }
    }

    private void Change(params (string Name, object? Value)[] changes) => Navigate(false, changes);

    private void Navigate(bool applyingFilters, params (string Name, object? Value)[] changes)
    {
        var url = Navigation.GetUriWithQueryParameters(changes.ToDictionary(x => x.Name, x => x.Value));
        if (applyingFilters) submittedFilters.Add(url);
        if (url == Navigation.Uri) _ = Load();
        else Navigation.NavigateTo(url);
    }

    private void Apply()
    {
        static string? Values(FilterRange<int> r, FilterRange<int> defaults) =>
            r.From == defaults.From && r.To == defaults.To ? null : $"{r.From}-{r.To}";
        var d = new StatsFilter();
        Navigate(true, ("from", from?.ToString("yyyy-MM-dd")), ("through", through?.ToString("yyyy-MM-dd")),
            ("region", region == 0 ? null : region), ("decoded", decoded ? 1 : null), ("leavers", leavers ? 1 : null),
            ("rating", Values(filter.RatingRange, d.RatingRange)), ("team", Values(filter.TeamRatingRange, d.TeamRatingRange)),
            ("duration", Values(filter.DurationRange, d.DurationRange)), ("expectation", Values(filter.Exp2WinRange, d.Exp2WinRange)),
            ("detail", null), ("page", null));
    }

    private void ShowOverall() => Change(("metric", "overall"), ("cmdr", null), ("detail", null));

    private void SelectAura(BrawlAuraFocus selection) => Change(("slots", selection.Slots),
        ("combo", selection.Key.Length == 0 ? null : selection.Key),
        ("cmdr", selection.Commander == Commander.None ? null : selection.Commander.ToString()),
        ("aura", selection.Aura == BrawlAura.Unknown ? null : selection.Aura.ToString()),
        ("detail", selection.Inspect ? 1 : null));

    private void Select(BrawlFocus selection) => Change(("mod", selection.Key), ("exact", selection.Exact ? 1 : null),
        ("metric", metric == BrawlMetric.Difference ? "difference" : null),
        ("cmdr", selection.Commander == Commander.None ? null : selection.Commander.ToString()),
        ("view", null), ("detail", selection.Inspect ? 1 : null));

    public void Dispose()
    {
        disposed = true;
        Navigation.LocationChanged -= LocationChanged;
        pending?.Cancel();
    }
}
