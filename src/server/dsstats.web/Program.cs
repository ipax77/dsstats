using dsstats.apiServices;
using dsstats.shared;
using dsstats.shared.Builder;
using dsstats.shared.InHouse;
using dsstats.shared.Interfaces;
using dsstats.weblib.Replays;
using dsstats.web.Components;
using pax.BlazorChartJs;

var builder = WebApplication.CreateBuilder(args);

var promptVersion = builder.Configuration["StatsAI:PromptVersion"] ?? "v1";
if (!System.Text.RegularExpressions.Regex.IsMatch(promptVersion, "^v[0-9]+$"))
    throw new InvalidOperationException("StatsAI:PromptVersion must be a version such as v1.");
var statsPrompt = dsstats.web.AI.StatsPrompt.Load(Path.Combine(
    builder.Environment.ContentRootPath, "AI", "Prompts", "stats", promptVersion + ".json"));
if (statsPrompt.PromptVersion != promptVersion)
    throw new InvalidOperationException("The selected prompt version does not match its bundle.");
builder.Services.AddSingleton(statsPrompt);

builder.Services.AddLogging(l => l.AddSimpleConsole(o => o.TimestampFormat = "yyyy-MM-dd HH:mm:ss: "));

builder.Services.AddHttpClient("api", httpClient =>
{
    var defaultApiBaseAddress = builder.Environment.IsDevelopment()
        ? "http://localhost:5279"
        : "http://api:8080";
    var configuredApiBaseAddress = builder.Configuration["ApiClient:BaseAddress"]
        ?? defaultApiBaseAddress;
    httpClient.BaseAddress = new Uri(configuredApiBaseAddress, UriKind.Absolute);
    httpClient.DefaultRequestHeaders.Add("Accept", "application/json");
});

builder.Services.AddChartJs(options =>
{
    var version = "4.6.4";
    options.ChartJsLocation = $"/_content/dsstats.weblib/js/chart.umd.min.js?v={version}";
    options.ChartJsPluginDatalabelsLocation = "/_content/dsstats.weblib/js/chartjs-plugin-datalabels.min.js";
    options.ChartJsCallbacksModuleLocation = "/_content/dsstats.weblib/js/chartJsCallbacks.js?v=0.3";
});
builder.Services.AddHybridCache();
builder.Services.AddSingleton<dsstats.web.Components.Pages.SharedReplayPrerender>();
builder.Services.Configure<dsstats.shared.HostOptions>(options =>
{
    options.Kind = HostAppKind.BlazorServer;
    options.WebOrigin = builder.Configuration["ReplaySharing:WebOrigin"] ?? options.WebOrigin;
});
builder.Services.Configure<ReplayUserRatingClientOptions>(options =>
{
    var defaultApiBaseAddress = builder.Environment.IsDevelopment()
        ? "http://localhost:5279"
        : string.Empty;
    options.ApiBaseAddress = builder.Configuration["ReplayUserRating:ApiBaseAddress"]
        ?? defaultApiBaseAddress;
});

builder.Services.AddScoped<ISpawnPlaybackSidecarDecoder, DotNetSpawnPlaybackSidecarDecoder>();
builder.Services.AddScoped<SpawnPlaybackSidecarCache>();
builder.Services.AddScoped<SpawnPositionHydrationService>();
builder.Services.AddSingleton<IBuilderService, UnavailableBuilderService>();
builder.Services.AddScoped<IReplayRepository, ReplayRepository>();
builder.Services.AddKeyedScoped<IReplayRepository, ReplayRepository>("api");
builder.Services.AddScoped<IReplayImportService, ReplayImportService>();
builder.Services.AddScoped<IPlayerService, PlayerService>();
builder.Services.AddScoped<IPlayerProfileService, PlayerProfileService>();
builder.Services.AddScoped<IYearReviewService, YearReviewService>();

builder.Services.AddScoped<IStatsService, StatsService>();
builder.Services.AddScoped<IBuildsService, BuildsService>();
builder.Services.AddScoped<IUnitLifeCostService, UnitLifeCostService>();
builder.Services.AddScoped<IBuildDetailsService, BuildDetailsService>();
builder.Services.AddScoped<IDashboardStatsService, DashboardStatsService>();
builder.Services.AddScoped<IInHouseClosedGameSessionService, InHouseClosedGameSessionService>();
builder.Services.AddScoped<IPatchNotesService, PatchNotesService>();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
// app.UseHttpsRedirection();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapGet("/health/live", static () => Results.NoContent());
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
