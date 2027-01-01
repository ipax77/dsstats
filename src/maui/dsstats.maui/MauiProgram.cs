using CommunityToolkit.Maui;
using dsstats.db;
using dsstats.builder;
using dsstats.dbServices;
using dsstats.maui.Services;
using dsstats.shared;
using dsstats.shared.Builder;
using dsstats.shared.Interfaces;
using dsstats.weblib.Replays;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using pax.BlazorChartJs;
using System.Globalization;
using System.Net;

namespace dsstats.maui
{
    public static class MauiProgram
    {
#if DEBUG
        private const bool IsDebug = true;
        public const string ApiOrigin = "http://localhost:5279";
        public const string WebOrigin = "http://localhost:5261";
#else
        private const bool IsDebug = false;
        public const string ApiOrigin = "https://dsstats.pax77.org";
        public const string WebOrigin = ApiOrigin;
#endif

        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();

            builder
                .UseMauiApp<App>()
                .UseMauiCommunityToolkit(options =>
                {
                    options.SetShouldEnableSnackbarOnWindows(true);
                })
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                });

            builder.Services.AddMauiBlazorWebView();
            builder.Services.AddLocalization();

            builder.Services.Configure<HostOptions>(options =>
            {
                options.Kind = HostAppKind.MauiBlazor;
                options.WebOrigin = WebOrigin;
            });

#if DEBUG
            builder.Services.AddBlazorWebViewDeveloperTools();
            builder.Logging.AddDebug();
#endif
            var database = new MauiDatabase(FileSystem.Current.AppDataDirectory, IsDebug,
                Environment.GetEnvironmentVariable("DSSTATS_MAUI_DEBUG_DATABASE"),
                Environment.GetEnvironmentVariable("DSSTATS_MAUI_RELEASE_DATABASE"));
            builder.Services.AddSingleton(database);
            builder.Services.AddDbContextFactory<DsstatsContext>(options => options
                .UseSqlite(database.ConnectionString, sqlOptions =>
                {
                    sqlOptions.MigrationsAssembly("dsstats.migrations.sqlite");
                    sqlOptions.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery);
                })
            //.EnableDetailedErrors()
            //.EnableSensitiveDataLogging()
            );
            builder.Services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<DsstatsContext>>().CreateDbContext());

            builder.Services.AddHttpClient("api", httpClient =>
            {
                httpClient.BaseAddress = new Uri(ApiOrigin);
                httpClient.DefaultRequestHeaders.Add("Accept", "application/json");
            }).ConfigurePrimaryHttpMessageHandler(() =>
                new HttpClientHandler
                {
                    AutomaticDecompression =
                        DecompressionMethods.GZip |
                        DecompressionMethods.Brotli,
                });


            builder.Services.AddChartJs(options =>
            {
                var version = "4.6.4";
                options.ChartJsLocation = $"/_content/dsstats.weblib/js/chart.umd.min.js?v={version}";
                options.ChartJsPluginDatalabelsLocation = "/_content/dsstats.weblib/js/chartjs-plugin-datalabels.min.js";
                options.ChartJsCallbacksModuleLocation = "/_content/dsstats.weblib/js/chartJsCallbacks.js?v=0.3";
            });
            builder.Services.AddHybridCache();
            builder.Services.AddSingleton<ArcadeReplayCountCache>();

            builder.Services.AddSingleton<IImportService, ImportService>();
            builder.Services.AddSingleton<DsstatsService>();
            builder.Services.AddSingleton<MauiReplayMetadata>();
            builder.Services.AddSingleton<DatabaseService>();
            builder.Services.AddSingleton<ImportState>();
            builder.Services.AddScoped<ISessionProgressStore, MauiSessionProgressStore>();
            builder.Services.AddScoped<ISessionProgressService, apiServices.SessionProgressService>();
            builder.Services.AddScoped<IReplayRatingCache, SqliteReplayRatingCache>();
            builder.Services.AddScoped<apiServices.DecoderReplayRatings>();


            builder.Services.AddSingleton<IRatingService, RatingsService>();
            builder.Services.AddScoped<IPlayerService, apiServices.PlayerService>();
            builder.Services.AddScoped<IPlayerProfileService, apiServices.PlayerProfileService>();
            builder.Services.AddScoped<IStatsService, apiServices.StatsService>();
            builder.Services.AddScoped<IUnitLifeCostService, CatalogUnitLifeCostService>();

            builder.Services.AddScoped<IReplayRepository, ReplayRepository>();
            builder.Services.AddKeyedScoped<IReplayRepository, apiServices.ReplayRepository>("api");
            builder.Services.AddScoped<ISpawnPlaybackSidecarDecoder, DotNetSpawnPlaybackSidecarDecoder>();
            builder.Services.AddScoped<SpawnPlaybackSidecarCache>();
            builder.Services.AddScoped<SpawnPositionHydrationService>();
            builder.Services.AddSingleton<IBuilderService, WindowsBuilderService>();

            var app = builder.Build();
            using var scope = app.Services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<DsstatsContext>();
            context.Database.Migrate();

            var culture = context.MauiConfig
                .OrderBy(o => o.MauiConfigId)
                .Select(s => s.Culture)
                .FirstOrDefault() ?? "en";

            var cultureInfo = new CultureInfo(culture);
            CultureInfo.DefaultThreadCurrentCulture = cultureInfo;
            CultureInfo.DefaultThreadCurrentUICulture = cultureInfo;

            return app;
        }
    }
}
