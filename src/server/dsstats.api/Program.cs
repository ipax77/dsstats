using dsstats.api;
using dsstats.api.Authentication;
using dsstats.api.Hubs;
using dsstats.api.InHouse;
using dsstats.api.Services;
using dsstats.db;
using dsstats.dbServices;
using dsstats.dbServices.BuildDetails;
using dsstats.dbServices.Builds;
using dsstats.dbServices.InHouse;
using dsstats.dbServices.Stats;
using dsstats.ratings;
using dsstats.shared.InHouse;
using dsstats.shared.Interfaces;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using sc2arcade.crawler;
using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;

var MyAllowSpecificOrigins = "dsstatsOrigin";

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
if (builder.Environment.IsProduction())
{
    builder.Configuration.AddJsonFile("/data/localserverconfig.json", optional: true, reloadOnChange: false);
}
builder.Services.AddLogging(l => l.AddSimpleConsole(o => o.TimestampFormat = "yyyy-MM-dd HH:mm:ss: "));
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor |
        ForwardedHeaders.XForwardedProto |
        ForwardedHeaders.XForwardedHost;

    foreach (var configuredProxy in builder.Configuration
                 .GetSection("ReverseProxy:KnownProxies")
                 .Get<string[]>() ?? [])
    {
        if (!IPAddress.TryParse(configuredProxy, out var proxyAddress))
        {
            throw new InvalidOperationException(
                $"ReverseProxy:KnownProxies contains invalid IP address '{configuredProxy}'.");
        }

        options.KnownProxies.Add(proxyAddress);
    }

    options.ForwardLimit = 1;
});

builder.Services.AddCors(options =>
{
    options.AddPolicy(name: MyAllowSpecificOrigins,
                      policy =>
                      {
                          var allowedOrigins = new HashSet<string>
                          {
                              "https://dsstats.pax77.org",
                              "https://dsstats-dev.pax77.org",
                              "https://mydsstats.pax77.org",
                          };

                          allowedOrigins.UnionWith(builder.Configuration
                              .GetSection("Cors:AllowedOrigins")
                              .Get<string[]>() ?? []);

                          if (builder.Environment.IsDevelopment())
                          {
                              allowedOrigins.Add("https://localhost:7240");
                              allowedOrigins.Add("http://localhost:5261");
                              allowedOrigins.Add("https://localhost:7039");
                              allowedOrigins.Add("https://localhost:5066");
                              allowedOrigins.Add("http://localhost:5190");
                          }

                          policy.WithOrigins([.. allowedOrigins])
                                .AllowAnyHeader()
                                .AllowAnyMethod();
                      });
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddFixedWindowLimiter(policyName: "fixed", options =>
    {
        options.PermitLimit = 4;
        options.Window = TimeSpan.FromSeconds(12);
        options.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
        options.QueueLimit = 2;
    });

    options.AddFixedWindowLimiter(policyName: "admin", options =>
    {
        options.PermitLimit = 3;
        options.Window = TimeSpan.FromMinutes(1);
        options.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
        options.QueueLimit = 0;
    });

    options.AddPolicy("replay-metadata", context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientPartitionKeys.GetClientPartitionKey(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 4,
            Window = TimeSpan.FromSeconds(12),
            QueueLimit = 0
        }));

    options.AddPolicy("replay-user-rating", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(ClientPartitionKeys.GetClientPartitionKey(httpContext), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    options.AddPolicy("inhouse-device-link-attempt", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(ClientPartitionKeys.GetClientPartitionKey(httpContext), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 2,
            Window = TimeSpan.FromMinutes(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    options.AddPolicy("inhouse-device-link-create", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(GetInHouseUserOrClientPartitionKey(httpContext), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 2,
            Window = TimeSpan.FromMinutes(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));
});

builder.Services.AddDbConfig(builder.Configuration);
builder.Services.AddUploadChannels();
builder.Services.Configure<UploadStorageOptions>(builder.Configuration.GetSection(UploadStorageOptions.SectionName));
builder.Services.Configure<InHouseAuthOptions>(builder.Configuration.GetSection(InHouseAuthOptions.SectionName));
builder.Services.AddOptions<ReplayUserRatingOptions>()
    .Bind(builder.Configuration.GetSection("ReplayUserRating"));

if (builder.Environment.IsProduction())
{
    builder.Services.AddHostedService<TimedHostedService>();
}

builder.Services.AddSignalR();
builder.Services.AddHybridCache();
builder.Services.AddSingleton<ArcadeReplayCountCache>();
builder.Services.AddSC2ArcadeCrawler();

var inHouseAuthOptions = builder.Configuration.GetSection(InHouseAuthOptions.SectionName).Get<InHouseAuthOptions>() ?? new();
builder.Services.AddFido2(fidoOptions =>
{
    fidoOptions.ServerName = "mydsstats InHouse";
    fidoOptions.ServerDomain = builder.Environment.IsProduction()
        ? inHouseAuthOptions.ProductionRpId
        : inHouseAuthOptions.LocalRpId;
    fidoOptions.Origins = builder.Environment.IsProduction()
        ? new HashSet<string> { inHouseAuthOptions.ProductionOrigin }
        : inHouseAuthOptions.LocalOrigins.ToHashSet();
});

builder.Services
    .AddAuthentication()
    .AddScheme<AuthenticationSchemeOptions, InHouseBearerAuthenticationHandler>(
        InHouseBearerAuthenticationHandler.SchemeName,
        _ => { });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(InHousePolicies.CloseSession, policy => policy
        .RequireAuthenticatedUser()
        .RequireAssertion(context => InHouseAuthorization.CanCloseSession(
            context.User,
            context.Resource as IInHouseSessionAuthorizationResource)));
});

builder.Services.AddSingleton<AuthenticationFilterAttribute>();
builder.Services.AddSingleton<UploadService>();
builder.Services.AddSingleton<ArcadeJobService>();
builder.Services.AddOptions<YearReviewOptions>()
    .Configure<Microsoft.Extensions.Options.IOptions<UploadStorageOptions>>((review, storage) =>
        review.Directory = Path.Combine(storage.Value.ReplayBaseDir, "year-review"))
    .Bind(builder.Configuration.GetSection("YearReview"));
builder.Services.AddSingleton<YearReviewService>();
builder.Services.AddSingleton<IYearReviewService>(sp => sp.GetRequiredService<YearReviewService>());
builder.Services.AddSingleton<IYearReviewRefresh>(sp => sp.GetRequiredService<YearReviewService>());
builder.Services.AddSingleton<UpgradeImpactJob>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<UpgradeImpactJob>());
builder.Services.AddSingleton(new ReplayMatchingOptions(
    builder.Configuration.GetValue<bool>("dsstats:MergeSeededReplays"),
    builder.Configuration.GetValue<bool>("dsstats:MergeFallbackReplays"),
    builder.Configuration.GetValue<bool>("dsstats:MergeHeaderReplays"),
    new dsstats.shared.ReplayTimingPolicy(
        builder.Configuration.GetValue("dsstats:ReplayTiming:HeaderSeconds", 15),
        builder.Configuration.GetValue("dsstats:ReplayTiming:ArcadeSeconds", 60),
        builder.Configuration.GetValue("dsstats:ReplayTiming:LegacySeconds", 90)),
    builder.Configuration.GetValue<bool>("dsstats:ReplayMetadataSync")));
builder.Services.AddSingleton<ReplayMetadataService>();
builder.Services.AddSingleton<IImportService, ImportService>();
builder.Services.AddSingleton<IRatingService, RatingService>();
builder.Services.AddSingleton<IPickBanService, PickBanService>();
builder.Services.AddSingleton<ReplayUserRatingService>();
builder.Services.AddSingleton<InHouseConnectionTracker>();
builder.Services.AddSingleton<IInHouseAccountNotifier, InHouseAccountNotifier>();
builder.Services.AddSingleton<IInHouseGameSessionService, InHouseGameSessionService>();
builder.Services.AddSingleton<BuildDetailGenerationService>();

builder.Services.AddScoped<IDashboardStatsService, DashboardStatsService>();
builder.Services.AddScoped<IReplayRepository, ReplayRepository>();
builder.Services.AddScoped<IPlayerService, PlayerService>();
builder.Services.AddScoped<IPlayerProfileService, PlayerService>();
builder.Services.AddScoped<TransitionService>();
builder.Services.AddSingleton<InHouseChallengeStore>();
builder.Services.AddScoped<IInHouseAuthService, InHouseAuthService>();

builder.Services.AddStats();
builder.Services.AddSingleton(builder.Configuration.GetSection("UpgradeBreakpoints:Thresholds")
    .Get<dsstats.shared.BreakpointThresholds>() ?? new dsstats.shared.BreakpointThresholds());
builder.Services.AddSingleton<UpgradeBalanceStore>();
builder.Services.AddScoped<BuildsService>();
builder.Services.AddScoped<IBuildsService>(sp => sp.GetRequiredService<BuildsService>());
builder.Services.AddScoped<IUnitLifeCostService, UnitLifeCostService>();
builder.Services.AddScoped<IBuildDetailsService, BuildDetailsService>();
builder.Services.AddScoped<IPatchNotesService, PatchNotesService>();

builder.Services.AddScoped<TransitionService>();

builder.Services.AddControllers();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

builder.Services.AddRequestDecompression();
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
});

var app = builder.Build();

var migrateOnStartup = app.Configuration.GetValue<bool?>("Database:MigrateOnStartup")
    ?? app.Environment.IsDevelopment();
if (migrateOnStartup || app.Environment.IsDevelopment())
{
    await using var startupScope = app.Services.CreateAsyncScope();
    if (migrateOnStartup)
    {
        await using var dbContext = await startupScope.ServiceProvider
            .GetRequiredService<IDbContextFactory<DsstatsContext>>()
            .CreateDbContextAsync();
        await dbContext.Database.MigrateAsync();
    }

    if (app.Environment.IsDevelopment())
    {
        // var ratingService = startupScope.ServiceProvider.GetRequiredService<IRatingService>();
        // await ratingService.CreateRatings();
    }
}

// Configure the HTTP request pipeline.
app.Use(async (httpContext, next) =>
{
    try
    {
        await next();
    }
    catch (OperationCanceledException) when (httpContext.RequestAborted.IsCancellationRequested)
    {
        if (!httpContext.Response.HasStarted)
        {
            httpContext.Response.StatusCode = 499;
        }
    }
});

app.UseForwardedHeaders();
// app.UseHttpsRedirection();

app.UseCors(MyAllowSpecificOrigins);

app.UseAuthentication();
app.UseAuthorization();

app.UseRateLimiter();

app.UseRequestDecompression();
app.UseResponseCompression();
app.MapGet("/health/live", static () => Results.NoContent())
    .AllowAnonymous();
app.MapControllers();

app.MapHub<UploadHub>("/hubs/upload");
app.MapHub<PickBanHub>("/hubs/pickban");
app.MapHub<InHouseHub>("/hubs/inhouse");

app.Run();

static string GetInHouseUserOrClientPartitionKey(HttpContext httpContext)
{
    var userId = httpContext.User.FindFirstValue(InHouseClaims.UserId);
    return string.IsNullOrWhiteSpace(userId) ? ClientPartitionKeys.GetClientPartitionKey(httpContext) : $"inhouse-user:{userId}";
}
