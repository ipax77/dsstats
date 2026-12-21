using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace dsstats.api.Controllers;

[ApiController]
[Route("api10/[controller]")]
public sealed class YearReviewController(IYearReviewService service) : ControllerBase
{
    [HttpGet("2026/{type}")]
    public async Task<ActionResult<YearReview>> Global(RatingType type, CancellationToken token)
    {
        if (!Enum.IsDefined(type))
            return BadRequest();
        var summary = await service.GetGlobalAsync(type, token);
        return summary is null ? NotFound() : Ok(summary);
    }

    [HttpPost("2026/player")]
    public async Task<ActionResult<YearReview>> Player(PlayerProfileRequest request, CancellationToken token)
    {
        if (!Enum.IsDefined(request.RatingType) || request.ToonId is not { Id: > 0, Region: > 0, Realm: > 0 })
            return BadRequest();
        var summary = await service.GetPlayerAsync(request.ToonId, request.RatingType, token);
        return summary is null ? NotFound() : Ok(summary);
    }
}
