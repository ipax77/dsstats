using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace dsstats.api.Controllers;

[ApiController]
[Route("api11/Players")]
[EnableRateLimiting("fixed")]
public sealed class PlayersV11Controller(IPlayerProfileService profiles) : ControllerBase
{
    [HttpPost("preview")]
    public async Task<IActionResult> Preview(PlayerProfileRequest request, CancellationToken token)
    {
        if (request.ToonId is not { Id: > 0, Region: > 0, Realm: > 0 } || !Enum.IsDefined(request.RatingType))
            return BadRequest();

        var result = await profiles.GetPreview(request, token);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpPost("overview")]
    public async Task<IActionResult> Overview(PlayerProfileRequest request, CancellationToken token)
    {
        var result = await profiles.GetOverview(request, token);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpPost("details")]
    public async Task<IActionResult> Details(PlayerProfileRequest request, CancellationToken token)
    {
        var result = await profiles.GetDetails(request, token);
        return result is null ? NotFound() : Ok(result);
    }
}
