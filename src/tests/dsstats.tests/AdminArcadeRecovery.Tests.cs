using dsstats.api.Controllers;
using dsstats.api.Services;
using dsstats.db;
using dsstats.dbServices;
using dsstats.dbServices.BuildDetails;
using dsstats.shared.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using sc2arcade.crawler;

namespace dsstats.tests;

[TestClass]
public class AdminArcadeRecoveryTests
{
    [TestMethod]
    [DataRow(null, null)]
    [DataRow(null, "secret")]
    [DataRow("secret", null)]
    [DataRow("secret", "wrong")]
    public async Task RatingJobTriggers_RequireConfiguredAdminKey(string? expected, string? provided)
    {
        using var fixture = new Fixture(expected);
        var controller = fixture.Controller(provided);
        Assert.IsInstanceOfType<UnauthorizedResult>(controller.TriggerArcadeCrawl());
        Assert.IsInstanceOfType<UnauthorizedResult>(controller.TriggerArcadeMatchRecovery());
        Assert.IsInstanceOfType<UnauthorizedResult>(controller.TriggerFullRatingCalculation());
        Assert.IsInstanceOfType<UnauthorizedResult>(await controller.TriggerUpgradeImpact(null!, default));
        fixture.Crawler.VerifyNoOtherCalls();
        fixture.Ratings.VerifyNoOtherCalls();
        Assert.IsFalse(fixture.Job.IsRunning);
    }

    [TestMethod]
    public async Task Crawl_UsesScheduledWindowAndExcludesOtherJobsWithoutRunningMaintenance()
    {
        using var fixture = new Fixture();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Crawler.Setup(c => c.GetLobbyHistory(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(pending.Task);
        var controller = fixture.Controller("secret");
        var cutoff = DateTime.UtcNow.Date.AddDays(-5);
        try
        {
            Assert.IsInstanceOfType<OkObjectResult>(controller.TriggerArcadeCrawl());
            var latestCutoff = DateTime.UtcNow.Date.AddDays(-5);
            fixture.Crawler.Verify(c => c.GetLobbyHistory(
                It.Is<DateTime>(d => d.Kind == DateTimeKind.Utc && (d == cutoff || d == latestCutoff)),
                It.IsAny<CancellationToken>()), Times.Once);
            Assert.IsTrue(fixture.Job.IsRunning);
            Assert.IsInstanceOfType<ConflictObjectResult>(controller.TriggerArcadeCrawl());
            Assert.IsInstanceOfType<ConflictObjectResult>(controller.TriggerArcadeMatchRecovery());
            Assert.IsInstanceOfType<ConflictObjectResult>(controller.TriggerFullRatingCalculation());
            Assert.IsFalse(await fixture.Job.RunAsync());
            Assert.IsFalse(await fixture.Job.RunCalcAsync());
        }
        finally
        {
            pending.TrySetResult();
            await WaitForCompletion(fixture.Job);
        }

        fixture.Crawler.VerifyNoOtherCalls();
        fixture.Import.VerifyNoOtherCalls();
        fixture.Ratings.VerifyNoOtherCalls();
    }

    [TestMethod]
    public void Crawl_RespectsDisabledConfiguration()
    {
        using var fixture = new Fixture(crawlEnabled: false);
        Assert.IsInstanceOfType<ConflictObjectResult>(fixture.Controller("secret").TriggerArcadeCrawl());
        Assert.IsFalse(fixture.Job.IsRunning);
        fixture.Crawler.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task Crawl_ReleasesLockAfterFailureAndAllowsRetry()
    {
        using var fixture = new Fixture();
        fixture.Crawler.SetupSequence(c => c.GetLobbyHistory(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("crawl failed"))
            .Returns(Task.CompletedTask);
        var controller = fixture.Controller("secret");
        Assert.IsInstanceOfType<OkObjectResult>(controller.TriggerArcadeCrawl());
        await WaitForCompletion(fixture.Job);
        Assert.IsInstanceOfType<OkObjectResult>(controller.TriggerArcadeCrawl());
        await WaitForCompletion(fixture.Job);
        fixture.Crawler.Verify(c => c.GetLobbyHistory(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [TestMethod]
    public async Task Recovery_MatchesThenPublishes_AndExcludesOtherArcadeJobs()
    {
        using var fixture = new Fixture();
        var matching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var publishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var publishStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Ratings.Setup(r => r.FindSc2ArcadeMatches()).Returns(matching.Task);
        fixture.Ratings.Setup(r => r.CreateRatings()).Returns(() =>
        {
            publishStarted.SetResult();
            return publishing.Task;
        });

        var controller = fixture.Controller("secret");
        try
        {
            Assert.IsInstanceOfType<OkObjectResult>(controller.TriggerArcadeMatchRecovery());
            Assert.IsTrue(fixture.Job.IsRunning);
            fixture.Ratings.Verify(r => r.FindSc2ArcadeMatches(), Times.Once);
            fixture.Ratings.Verify(r => r.CreateRatings(), Times.Never);
            Assert.IsInstanceOfType<ConflictObjectResult>(controller.TriggerArcadeCrawl());
            Assert.IsInstanceOfType<ConflictObjectResult>(controller.TriggerArcadeMatchRecovery());
            Assert.IsInstanceOfType<ConflictObjectResult>(controller.TriggerFullRatingCalculation());
            Assert.IsFalse(await fixture.Job.RunCalcAsync());
            Assert.IsFalse(await fixture.Job.RunAsync());

            matching.SetResult();
            await publishStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(fixture.Job.IsRunning, "Keep the lock until counts and ratings publish.");
            Assert.IsInstanceOfType<ConflictObjectResult>(controller.TriggerArcadeMatchRecovery());
        }
        finally
        {
            matching.TrySetResult();
            publishing.TrySetResult();
            await WaitForCompletion(fixture.Job);
        }

        fixture.Ratings.Verify(r => r.CreateRatings(), Times.Once);
        fixture.Ratings.VerifyNoOtherCalls();
        fixture.Import.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task FullRatingCalculation_RunsRatingsOnly_AndExcludesOtherArcadeJobs()
    {
        using var fixture = new Fixture();
        var publishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Ratings.Setup(r => r.CreateRatings()).Returns(publishing.Task);
        var controller = fixture.Controller("secret");
        try
        {
            Assert.IsInstanceOfType<OkObjectResult>(controller.TriggerFullRatingCalculation());
            Assert.IsTrue(fixture.Job.IsRunning);
            Assert.IsInstanceOfType<ConflictObjectResult>(controller.TriggerFullRatingCalculation());
            Assert.IsInstanceOfType<ConflictObjectResult>(controller.TriggerArcadeMatchRecovery());
            Assert.IsFalse(await fixture.Job.RunCalcAsync());
            Assert.IsFalse(await fixture.Job.RunAsync());
        }
        finally
        {
            publishing.TrySetResult();
            await WaitForCompletion(fixture.Job);
        }

        fixture.Ratings.Verify(r => r.CreateRatings(), Times.Once);
        fixture.Ratings.VerifyNoOtherCalls();
        fixture.Import.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task Recovery_RefusesToStartDuringRegularCalculation()
    {
        using var fixture = new Fixture();
        var publishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Ratings.Setup(r => r.CreateRatings()).Returns(publishing.Task);
        var calculation = fixture.Job.RunCalcAsync();
        try
        {
            Assert.IsTrue(fixture.Job.IsRunning);
            Assert.IsInstanceOfType<ConflictObjectResult>(fixture.Controller("secret").TriggerArcadeMatchRecovery());
            fixture.Ratings.Verify(r => r.FindSc2ArcadeMatches(), Times.Never);
        }
        finally
        {
            publishing.TrySetResult();
            Assert.IsTrue(await calculation);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Recovery_ReleasesLockOnFailure_AndAllowsRetry(bool failPublication)
    {
        using var fixture = new Fixture();
        fixture.Ratings.Setup(r => r.FindSc2ArcadeMatches()).Returns(failPublication
            ? Task.CompletedTask : Task.FromException(new InvalidOperationException("matching failed")));
        fixture.Ratings.Setup(r => r.CreateRatings()).Returns(Task.FromException(new InvalidOperationException("publication failed")));

        Assert.IsTrue(fixture.Job.TryStartMatchRecovery());
        Assert.IsFalse(fixture.Job.IsRunning);
        fixture.Ratings.Verify(r => r.CreateRatings(), failPublication ? Times.Once() : Times.Never());

        fixture.Ratings.Setup(r => r.FindSc2ArcadeMatches()).Returns(Task.CompletedTask);
        fixture.Ratings.Setup(r => r.CreateRatings()).Returns(Task.CompletedTask);
        Assert.IsTrue(fixture.Job.TryStartMatchRecovery());
        Assert.IsFalse(fixture.Job.IsRunning);
    }

    [TestMethod]
    public async Task Recovery_ConcurrentTriggersStartOnlyOneRun()
    {
        using var fixture = new Fixture();
        var matching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Ratings.Setup(r => r.FindSc2ArcadeMatches()).Returns(matching.Task);
        try
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 10)
                .Select(_ => Task.Run(fixture.Job.TryStartMatchRecovery)));
            Assert.AreEqual(1, results.Count(started => started));
            fixture.Ratings.Verify(r => r.FindSc2ArcadeMatches(), Times.Once);
        }
        finally
        {
            matching.TrySetResult();
            await WaitForCompletion(fixture.Job);
        }
    }

    private static async Task WaitForCompletion(ArcadeJobService job)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (job.IsRunning)
            await Task.Delay(10, timeout.Token);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider services;
        private readonly IConfiguration configuration;
        public Mock<ICrawlerService> Crawler { get; } = new();
        public Mock<IImportService> Import { get; } = new();
        public Mock<IRatingService> Ratings { get; } = new();
        public ArcadeJobService Job { get; }

        public Fixture(string? adminKey = "secret", bool? crawlEnabled = null)
        {
            services = new ServiceCollection().AddScoped(_ => Crawler.Object).BuildServiceProvider(validateScopes: true);
            var settings = new Dictionary<string, string?> { ["dsstats:AdminAuth"] = adminKey };
            if (crawlEnabled.HasValue) settings["SC2Arcade:CrawlEnabled"] = crawlEnabled.Value.ToString();
            configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            Job = new(services.GetRequiredService<IServiceScopeFactory>(), Import.Object, Ratings.Object,
                NullLogger<ArcadeJobService>.Instance, configuration);
        }

        public AdminController Controller(string? key)
        {
            var builds = new BuildDetailGenerationService(Mock.Of<IDbContextFactory<DsstatsContext>>(),
                NullLogger<BuildDetailGenerationService>.Instance);
            var controller = new AdminController(Job, builds, configuration)
            {
                ControllerContext = new() { HttpContext = new DefaultHttpContext() }
            };
            if (key is not null)
                controller.Request.Headers.Authorization = key;
            return controller;
        }

        public void Dispose() => services.Dispose();
    }
}
