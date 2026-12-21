using dsstats.shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using pax.BlazorChartJs;

namespace dsstats.weblib.Replays;

public partial class ReplayMiddleChart : IAsyncDisposable
{
    [Inject] private IJSRuntime JSRuntime { get; set; } = null!;
    [Parameter, EditorRequired] public ReplayHelper ReplayHelper { get; set; } = null!;
    [Parameter] public EventCallback OnCloseRequest { get; set; }
    [Parameter] public EventCallback<Breakpoint> OnBreakpointSelected { get; set; }

    private ReplayDto Replay => ReplayHelper.ReplayDetails.Replay;
    private CustomChartJsConfig chartJsConfig = null!;
    private IJSObjectReference? module;
    private Task? loadAnnotations;
    private bool disposed;
    private bool showTierUps, showRefineries, showLeavers;
    private Breakpoint? markedBreakpoint;

    protected override void OnInitialized()
    {
        const string muted = "#a9b5c5";
        var grid = new ChartJsGrid { Color = "rgba(165,180,200,.14)" };
        chartJsConfig = new()
        {
            Type = ChartType.line,
            Options = new()
            {
                Responsive = true,
                MaintainAspectRatio = false,
                Interaction = new() { Mode = "index", Intersect = false, Axis = "x" },
                Plugins = new()
                {
                    Legend = new() { Labels = new() { Color = muted } },
                    Tooltip = new() { Callbacks = new()
                    {
                        Title = ChartJsFunction.FromName("middleElapsedTitle"),
                        Label = ChartJsFunction.FromName("middlePercentLabel")
                    } }
                },
                Scales = new()
                {
                    X = new LinearAxis
                    {
                        Type = "linear", Min = 0, Max = Math.Max(1, Replay.Duration), Grid = grid,
                        Ticks = new LinearAxisTick { Color = muted, StepSize = 60,
                            Callback = ChartJsFunction.FromName("middleElapsedTick") }
                    },
                    Y = new LinearAxis
                    {
                        Min = 0, Max = 100, Grid = grid,
                        Ticks = new LinearAxisTick { Color = muted, StepSize = 25,
                            Callback = ChartJsFunction.FromName("middlePercentTick") }
                    }
                }
            }
        };

        // Include changes of ownership so straight line segments follow the actual match.
        var times = new SortedSet<int>((Replay.MiddleChanges ?? []).Skip(1).Where(t => t >= 0 && t <= Replay.Duration));
        for (int t = 0; t < Replay.Duration; t += 30) times.Add(t);
        times.Add(Replay.Duration);
        List<object> first = [], second = [];
        foreach (var t in times)
        {
            var (team1, team2) = ReplayHelper.GetMiddlePercent(Replay, t);
            first.Add(new { x = t, y = team1 });
            second.Add(new { x = t, y = team2 });
        }
        chartJsConfig.Data.Datasets = [TeamDataset(1, first, ReplayHelper.FinalMiddle.Team1),
                                       TeamDataset(2, second, ReplayHelper.FinalMiddle.Team2)];
    }

    private string TeamColor(int team) => team == (Replay.WinnerTeam == 2 ? 2 : 1) ? "#00bc8c" : "#e74c3c";

    private LineDataset TeamDataset(int team, List<object> points, double percent) => new()
    {
        Label = $"Team {team} · {percent:F1}%", Data = points, BorderColor = TeamColor(team),
        BackgroundColor = TeamColor(team), BorderWidth = 2, PointRadius = 0, Fill = false, Tension = 0
    };

    protected override Task OnParametersSetAsync() =>
        markedBreakpoint != ReplayHelper.SelectedBreakpoint?.Value ? UpdateAnnotations() : Task.CompletedTask;

    private async Task UpdateAnnotations()
    {
        if (module is null) return;
        Dictionary<string, object> annotations = [];
        if (ReplayHelper.MiddleChangeCount.HasValue)
        {
            var changes = Replay.MiddleChanges;
            int team = changes[0];
            for (int i = 1; i < changes.Count; i++)
            {
                int end = i + 1 < changes.Count ? changes[i + 1] : Replay.Duration;
                annotations[$"middle{i}"] = new
                {
                    type = "box", xMin = changes[i], xMax = end, borderWidth = 0,
                    backgroundColor = TeamColor(team) + "24", drawTime = "beforeDatasetsDraw"
                };
                team = 3 - team;
            }
        }
        foreach (var (name, seconds) in ReplayHelper.Objectives)
            annotations[name] = VerticalLine(seconds, $"{name} {ReplayHelper.FormatDuration(seconds)}", "#edbc56", "end", [4, 4]);
        var selected = ReplayHelper.SelectedBreakpoint;
        markedBreakpoint = selected?.Value;
        if (selected is not null)
            annotations["breakpoint"] = VerticalLine(selected.Seconds, selected.Label, "#b7c8df", "start", []);

        var events = new List<(int Seconds, string Label, string Color)>();
        foreach (var p in Replay.Players)
        {
            if (showTierUps)
                events.AddRange(p.TierUpgrades.Select((t, i) => (t, $"#{p.GamePos} Tier{i + 2} {p.Race}", TeamColor(p.TeamId))));
            if (showRefineries)
                events.AddRange(p.Refineries.Select((t, i) => (t, $"#{p.GamePos} Gas{i + 1} {p.Race}", TeamColor(p.TeamId))));
            if (showLeavers && ReplayRules.IsLeaver(Replay.Duration, p.Duration))
                events.Add((p.Duration, $"#{p.GamePos} left", "#9840a1"));
        }

        int index = 0;
        foreach (var e in events.OrderBy(e => e.Seconds))
        {
            annotations[$"event{index}"] = new LabelAnnotation
            {
                XValue = e.Seconds, YValue = 15 + index % 5 * 16, Content = e.Label,
                Color = "white", BackgroundColor = e.Color, BorderRadius = 4, Font = new() { Size = 10 }
            };
            index++;
        }

        chartJsConfig.Options!.Plugins!.Annotation = new() { Annotations = annotations };
        if (annotations.Count > 0)
        {
            loadAnnotations ??= JSRuntime.InvokeVoidAsync("import", "./_content/dsstats.weblib/js/chartAnnotations.js").AsTask();
            await loadAnnotations;
        }
        if (!disposed) chartJsConfig.UpdateChartOptions();
    }

    private static object VerticalLine(int seconds, string text, string color, string position, int[] dash) => new
    {
        type = "line", scaleID = "x", value = seconds, borderColor = color, borderWidth = 1.5, borderDash = dash,
        label = new { display = true, content = text, position, color, backgroundColor = "#1a2433", font = new { size = 10 } }
    };

    private async Task ChartEventTriggered(ChartJsEvent e)
    {
        if (e is not ChartJsInitEvent || disposed || module is not null) return;
        var imported = await JSRuntime.InvokeAsync<IJSObjectReference>("import", "./_content/dsstats.weblib/js/replayMiddleChart.js");
        if (disposed) { await imported.DisposeAsync(); return; }
        module = imported;
        await UpdateAnnotations();
    }

    private async Task SelectFromPlot(MouseEventArgs e)
    {
        if (module is null || ReplayHelper.Breakpoints.Count == 0) return;
        var seconds = await module.InvokeAsync<double?>("plotTime", chartJsConfig.ChartJsConfigGuid, e.ClientX, e.ClientY);
        if (!disposed && seconds.HasValue && ReplayHelper.NearestBreakpoint(seconds.Value) is { } nearest)
            await OnBreakpointSelected.InvokeAsync(nearest.Value);
    }

    public async ValueTask DisposeAsync()
    {
        disposed = true;
        if (module is not null)
        {
            try { await module.DisposeAsync(); }
            catch (JSDisconnectedException) { }
        }
    }
}

public class CustomChartJsConfig : ChartJsConfig
{
    public new CustomChartJsOptions? Options { get; set; }
}

public record CustomChartJsOptions : ChartJsOptions
{
    public new CustomPlugins? Plugins { get; set; }
}

public record CustomPlugins : Plugins
{
    public AnnotationsSettings? Annotation { get; set; }
}

public record AnnotationsSettings
{
    public AnnotationCommon? Common { get; set; }
    public Dictionary<string, object>? Annotations { get; set; }
}

public record AnnotationCommon
{
    public string? DrawTime { get; set; }
}

public record BoxAnnotation
{
    public string? Type { get; set; }
    public double? XMin { get; set; }
    public double? XMax { get; set; }
    public double? YMin { get; set; }
    public double? YMax { get; set; }
    public string? BackgroundColor { get; set; }
}

public record PointAnnotation
{
    public string Type { get; set; } = "point";
    public int XValue { get; set; }
    public int YValue { get; set; }
    public string BackgroundColor { get; set; } = "red";
}

public record LabelAnnotation
{
    public string Type { get; set; } = "label";
    public double XValue { get; set; }
    public double YValue { get; set; }
    public int XAdjust { get; set; }
    public int YAdjust { get; set; }
    public string? Position { get; set; }
    public int Rotation { get; set; }
    public string Color { get; set; } = "black";
    public string BackgroundColor { get; set; } = "red";
    public int BorderRadius { get; set; }
    public string Content { get; set; } = "Sommer";
    public string TextAlign { get; set; } = "start";
    public Font? Font { get; set; }
    public LabelAnnotationCallout? Callout { get; set; }
}

public record LabelAnnotationCallout
{
    public bool Display { get; set; }
    public int Side { get; set; }
    public string? BorderColor { get; set; }
    public int BorderWidth { get; set; } = 1;
    public int Margin { get; set; } = 5;
    public string? Position { get; set; }
}
