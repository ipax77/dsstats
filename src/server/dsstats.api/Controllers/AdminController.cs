using dsstats.api.Services;
using dsstats.dbServices.BuildDetails;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace dsstats.api.Controllers;

[ApiController]
[Route("api10/[controller]")]
public class AdminController(
    ArcadeJobService arcadeJobService,
    BuildDetailGenerationService buildDetailGenerationService,
    IConfiguration configuration) : Controller
{
    [HttpPost("trigger-arcade-job")]
    [EnableRateLimiting("admin")]
    public IActionResult TriggerArcadeJob()
    {
        if (!IsAuthorized())
        {
            return Unauthorized();
        }

        if (arcadeJobService.IsRunning)
        {
            return Conflict(new { started = false, reason = "already running" });
        }

        _ = arcadeJobService.RunCalcAsync(CancellationToken.None);

        return Ok(new { started = true });
    }

    [HttpPost("trigger-arcade-crawl")]
    [EnableRateLimiting("admin")]
    public IActionResult TriggerArcadeCrawl()
    {
        if (!IsAuthorized())
        {
            return Unauthorized();
        }

        if (!arcadeJobService.TryStartCrawl(out var reason))
        {
            return Conflict(new { started = false, reason });
        }

        return Ok(new { started = true });
    }

    [HttpPost("trigger-arcade-match-recovery")]
    [EnableRateLimiting("admin")]
    public IActionResult TriggerArcadeMatchRecovery()
    {
        if (!IsAuthorized())
        {
            return Unauthorized();
        }

        if (!arcadeJobService.TryStartMatchRecovery())
        {
            return Conflict(new { started = false, reason = "already running" });
        }

        return Ok(new { started = true });
    }

    [HttpPost("trigger-full-rating-calculation")]
    [EnableRateLimiting("admin")]
    public IActionResult TriggerFullRatingCalculation()
    {
        if (!IsAuthorized())
        {
            return Unauthorized();
        }

        if (!arcadeJobService.TryStartFullRatingCalculation())
        {
            return Conflict(new { started = false, reason = "already running" });
        }

        return Ok(new { started = true });
    }

    [HttpPost("trigger-upgrade-impact")]
    [EnableRateLimiting("admin")]
    public async Task<IActionResult> TriggerUpgradeImpact([FromServices] UpgradeImpactJob job, CancellationToken token)
    {
        if (!IsAuthorized()) return Unauthorized();
        if (!await job.TryStartAsync(manual: true, token))
            return Conflict(new { started = false, reason = "already running" });
        return Ok(new { started = true });
    }

    [HttpPost("trigger-build-detail-generation")]
    [EnableRateLimiting("admin")]
    public IActionResult TriggerBuildDetailGeneration()
    {
        if (!IsAuthorized())
        {
            return Unauthorized();
        }

        if (!buildDetailGenerationService.TryStartFullRun())
        {
            return Conflict(new { started = false, reason = "already running" });
        }

        return Ok(new { started = true });
    }

    private bool IsAuthorized()
    {
        var expectedKey = configuration["dsstats:AdminAuth"];
        var providedKey = Request.Headers.Authorization.SingleOrDefault();

        return !string.IsNullOrEmpty(expectedKey) && providedKey == expectedKey;
    }
}
