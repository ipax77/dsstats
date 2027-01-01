using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using pax.BlazorChartJs;

namespace dsstats.weblib.Replays;

public partial class ReplayComponent : ComponentBase, IAsyncDisposable
{
    [Inject]
    public IJSRuntime JSRuntime { get; set; } = null!;

    [Inject]
    public IPlayerService PlayerService { get; set; } = null!;

    [Inject]
    public IReplayRepository ReplayRepository { get; set; } = null!;

    [Inject]
    public SpawnPlaybackSidecarCache SpawnPlaybackSidecarCache { get; set; } = null!;

    [Inject]
    public IOptions<HostOptions> HostOptions { get; set; } = null!;

    [Inject]
    public IOptions<ReplayUserRatingClientOptions> ReplayUserRatingClientOptions { get; set; } = null!;

    [Parameter, EditorRequired]
    public ReplayDetails ReplayDetails { get; set; } = null!;

    [Parameter]
    public bool ModalPresentation { get; set; }

    [Parameter] public RenderFragment<ReplayDetails>? ShareActions { get; set; }
    [Parameter] public RenderFragment HeaderLabel { get; set; } = builder => builder.AddContent(0, "Replay");

    [Parameter] public string? TitleId { get; set; }
    [Parameter] public RatingType? InitialRatingType { get; set; }

    [Parameter]
    public bool IsScrollable { get; set; }

    [Parameter]
    public bool IsCloseable { get; set; }
    [Parameter]
    public EventCallback<PlayerStatsResponse> OnPlayerRequest { get; set; }

    [Parameter] public EventCallback<PlayerProfileRequest> OnPlayerProfileRequest { get; set; }

    [Parameter]
    public EventCallback OnRatingUpdateRequest { get; set; }

    [Parameter]
    public Func<ReplayDetails, CancellationToken, Task>? LoadRatings { get; set; }

    [Parameter]
    public EventCallback<bool> OnScrollRequest { get; set; }

    [Parameter]
    public EventCallback OnClose { get; set; }

    private ReplayHelper _replayHelper = null!;
    private const string ChartPreferenceKey = "dsstats.replay.middleChartExpanded";
    private readonly string chartId = $"middle-{Guid.NewGuid():N}";
    private bool showMiddleChart;
    private bool chartPreferenceChanged;
    private Lazy<Task<IJSObjectReference>> moduleTask = null!;
    private Lazy<Task<IJSObjectReference>> replayUserRatingModuleTask = null!;
    private string? currentReplayHash;
    private ReplayDto? currentReplay;
    private CancellationTokenSource? ratingRefresh;
    private bool showSpawnPlayback;
    private bool loadingSpawnPlayback;
    private bool spawnPlaybackLoadFailed;
    private SpawnPlaybackSidecarDto? spawnPlaybackSidecar;
    private List<ReplayPlayerDto> team1Players = [];
    private List<ReplayPlayerDto> team2Players = [];
    private ReplayUserRatingDto? replayUserRating;
    private int replayUserRatingHoverScore;
    private bool replayUserRatingLoadQueued;
    private bool replayUserRatingLoading;
    private bool replayUserRatingSubmitting;
    private string? replayUserRatingError;

    protected override void OnInitialized()
    {
        moduleTask = new(() => JSRuntime.InvokeAsync<IJSObjectReference>(
       "import", "./_content/dsstats.weblib/js/annotationChart.js?v=0.6").AsTask());
        replayUserRatingModuleTask = new(() => JSRuntime.InvokeAsync<IJSObjectReference>(
            "import", "./_content/dsstats.weblib/js/replayUserRating.js?v=0.1").AsTask());
        base.OnInitialized();
    }

    protected override async Task OnParametersSetAsync()
    {
        if (_replayHelper is not null && currentReplayHash == ReplayDetails.ReplayHash
            && !ReplayHashIsMissingAndReplayChanged()
            && (LoadRatings is null || ReferenceEquals(_replayHelper.ReplayDetails, ReplayDetails)))
            return;

        ratingRefresh?.Cancel();
        var details = ReplayDetails;
        SetReplayDetails(details);
        if (LoadRatings is null)
            return;

        // Render local details while the decoder waits for a throttled ratings request.
        using var refresh = new CancellationTokenSource();
        ratingRefresh = refresh;
        try
        {
            await LoadRatings(details, refresh.Token);
            if (!refresh.IsCancellationRequested)
                SetReplayDetails(details);
        }
        catch (OperationCanceledException) when (refresh.IsCancellationRequested) { }
        finally
        {
            if (ratingRefresh == refresh)
                ratingRefresh = null;
        }
    }

    public void Update(ReplayDetails replayDetails)
    {
        SetReplayDetails(replayDetails);
    }

    public void ApplySessionRatings(SessionRatingUpdate updatedReplay)
    {
        if (ReplayDetails.ReplayHash != updatedReplay.ReplayHash ||
            !updatedReplay.ReplayRatings.Any(r => ReplayDetails.ReplayRatings.All(existing => existing.RatingType != r.RatingType)))
            return;

        ReplayDetails.ReplayRatings = updatedReplay.ReplayRatings;
        SetReplayDetails(ReplayDetails);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender && ModalPresentation)
        {
            try
            {
                var saved = await JSRuntime.InvokeAsync<string?>("localStorage.getItem", ChartPreferenceKey);
                if (!chartPreferenceChanged && saved == "true")
                {
                    showMiddleChart = true;
                    StateHasChanged();
                }
            }
            catch (JSException) { } // Storage can be disabled in the web view.
        }

        if (replayUserRatingLoadQueued && IsReplayUserRatingEnabled)
        {
            replayUserRatingLoadQueued = false;
            await LoadReplayUserRatingAsync();
        }
    }

    private async Task ToggleMiddleChart()
    {
        chartPreferenceChanged = true;
        showMiddleChart = !showMiddleChart;
        if (ModalPresentation)
        {
            try
            {
                await JSRuntime.InvokeVoidAsync("localStorage.setItem", ChartPreferenceKey, showMiddleChart ? "true" : "false");
            }
            catch (JSException) { }
        }
    }

    private static string PercentLabel(double value) => (value / 100).ToString("P1");
    private static string SegmentWidth(double percent) => FormattableString.Invariant($"width:{percent:F3}%");

    private void SetReplayDetails(ReplayDetails replayDetails)
    {
        if (_replayHelper is not null && ReferenceEquals(_replayHelper.ReplayDetails, replayDetails)
            && ReferenceEquals(currentReplay, replayDetails.Replay) && currentReplayHash == replayDetails.ReplayHash)
        {
            _replayHelper.HasRating = replayDetails.ReplayRatings.Count > 0;
            _replayHelper.RatingType = replayDetails.GetDefaultRating()?.RatingType ?? RatingType.All;
            return;
        }
        ReplayDetails = replayDetails;
        currentReplayHash = replayDetails.ReplayHash;
        currentReplay = replayDetails.Replay;
        _replayHelper = new ReplayHelper(ReplayDetails, SpawnPlaybackSidecarCache);
        if (InitialRatingType is { } type && replayDetails.ReplayRatings.Any(r => r.RatingType == type))
            _replayHelper.RatingType = type;
        team1Players = ReplayDetails.Replay.Players
            .Where(player => player.TeamId == 1)
            .OrderBy(player => player.GamePos)
            .ToList();
        team2Players = ReplayDetails.Replay.Players
            .Where(player => player.TeamId == 2)
            .OrderBy(player => player.GamePos)
            .ToList();
        showSpawnPlayback = false;
        loadingSpawnPlayback = false;
        spawnPlaybackLoadFailed = false;
        spawnPlaybackSidecar = null;
        replayUserRating = null;
        replayUserRatingHoverScore = 0;
        replayUserRatingError = null;
        replayUserRatingLoadQueued = IsReplayUserRatingEnabled;
    }

    private bool ReplayHashIsMissingAndReplayChanged()
    {
        return string.IsNullOrEmpty(ReplayDetails.ReplayHash)
            && !ReferenceEquals(currentReplay, ReplayDetails.Replay);
    }

    public Task Scroll(bool left) => OnScrollRequest.InvokeAsync(left);

    private async Task RequestPlayerStats(PlayerDto player)
    {
        PlayerStatsRequest request = new()
        {
            ToonId = player.ToonId,
            Player = player,
            RatingType = _replayHelper.RatingType,
        };
        if (OnPlayerProfileRequest.HasDelegate)
        {
            await OnPlayerProfileRequest.InvokeAsync(new() { ToonId = player.ToonId, RatingType = request.RatingType });
            return;
        }
        var stats = await PlayerService.GetPlayerStats(request);
        await OnPlayerRequest.InvokeAsync(stats);
    }

    private bool HasSpawnPlayback => ReplayDetails.Replay.SpawnPlayback?.Available == true;

    private bool IsReplayUserRatingEnabled =>
        HostOptions.Value.Kind == HostAppKind.BlazorServer
        && !string.IsNullOrWhiteSpace(ReplayDetails.ReplayHash);

    private bool CanSubmitReplayUserRating =>
        replayUserRating?.NextAllowedVoteAt is null
        || replayUserRating.NextAllowedVoteAt <= DateTime.UtcNow;

    private async Task LoadReplayUserRatingAsync()
    {
        if (!IsReplayUserRatingEnabled || replayUserRatingLoading)
        {
            return;
        }

        replayUserRatingLoading = true;
        replayUserRatingError = null;
        try
        {
            var module = await replayUserRatingModuleTask.Value;
            var result = await module.InvokeAsync<ReplayUserRatingFetchResult>(
                "getReplayUserRating",
                ReplayUserRatingClientOptions.Value.ApiBaseAddress,
                ReplayDetails.ReplayHash);

            if (result.Ok)
            {
                replayUserRating = result.Rating;
            }
            else if (result.Status != 404)
            {
                replayUserRatingError = "Rating unavailable";
            }
        }
        catch (JSDisconnectedException)
        {
        }
        catch (Exception)
        {
            replayUserRatingError = "Rating unavailable";
        }
        finally
        {
            replayUserRatingLoading = false;
            StateHasChanged();
        }
    }

    private async Task SubmitReplayUserRatingAsync(int score)
    {
        if (!IsReplayUserRatingEnabled || replayUserRatingSubmitting || !CanSubmitReplayUserRating)
        {
            return;
        }

        replayUserRatingSubmitting = true;
        replayUserRatingError = null;
        try
        {
            var module = await replayUserRatingModuleTask.Value;
            var result = await module.InvokeAsync<ReplayUserRatingFetchResult>(
                "submitReplayUserRating",
                ReplayUserRatingClientOptions.Value.ApiBaseAddress,
                ReplayDetails.ReplayHash,
                score);

            if (result.Rating is not null)
            {
                replayUserRating = result.Rating;
            }

            if (!result.Ok && result.Status != 429)
            {
                replayUserRatingError = "Vote failed";
            }
        }
        catch (JSDisconnectedException)
        {
        }
        catch (Exception)
        {
            replayUserRatingError = "Vote failed";
        }
        finally
        {
            replayUserRatingSubmitting = false;
        }
    }

    private string GetReplayUserRatingStarClass(int star)
    {
        var activeStars = replayUserRatingHoverScore > 0
            ? replayUserRatingHoverScore
            : replayUserRating?.CurrentVote
            ?? (replayUserRating is null ? 0 : (int)Math.Round(replayUserRating.Average, MidpointRounding.AwayFromZero));
        return star <= activeStars ? "bi-star-fill" : "bi-star";
    }

    private string GetReplayUserRatingText()
    {
        if (replayUserRatingError is not null)
        {
            return replayUserRatingError;
        }

        if (replayUserRatingLoading)
        {
            return "Loading";
        }

        if (replayUserRating is null || replayUserRating.VoteCount == 0)
        {
            return "No ratings";
        }

        return $"{replayUserRating.Average:N2} ({replayUserRating.VoteCount})";
    }

    private async Task ToggleSpawnPlayback()
    {
        if (!HasSpawnPlayback)
        {
            return;
        }

        if (showSpawnPlayback)
        {
            showSpawnPlayback = false;
            return;
        }

        showSpawnPlayback = true;
        spawnPlaybackLoadFailed = false;
        if (spawnPlaybackSidecar is not null)
        {
            return;
        }

        loadingSpawnPlayback = true;
        try
        {
            spawnPlaybackSidecar = await _replayHelper.GetSpawnPlaybackSidecarAsync(ReplayRepository);
            spawnPlaybackLoadFailed = spawnPlaybackSidecar is null;
        }
        finally
        {
            loadingSpawnPlayback = false;
        }
    }

    public Task Close() => OnClose.InvokeAsync();

    public async ValueTask DisposeAsync()
    {
        await DisposeAsyncCore();
        GC.SuppressFinalize(this);
    }

    protected virtual async ValueTask DisposeAsyncCore()
    {
        ratingRefresh?.Cancel();
        if (moduleTask.IsValueCreated)
        {
            try
            {
                var module = await moduleTask.Value.ConfigureAwait(false);
                await module.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // Circuit disconnected (e.g. page closed) — JS interop is no longer available.
            }
            catch (TaskCanceledException) { }
        }

        if (replayUserRatingModuleTask.IsValueCreated)
        {
            try
            {
                var module = await replayUserRatingModuleTask.Value.ConfigureAwait(false);
                await module.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
            }
            catch (TaskCanceledException) { }
        }
    }

    private sealed class ReplayUserRatingFetchResult
    {
        public bool Ok { get; set; }
        public int Status { get; set; }
        public ReplayUserRatingDto? Rating { get; set; }
    }
}


