using dsstats.shared;
using dsstats.shared.Interfaces;
using dsstats.shared.Units;
using dsstats.shared.UpgradeImpact;
using Microsoft.AspNetCore.Mvc;

namespace dsstats.api.Controllers;

[ApiController]
[Route("api10/[controller]")]
public class BuildsController(
    IBuildsService buildsService,
    IUnitLifeCostService unitLifeCostService) : Controller
{

    [HttpPost]
    public async Task<IActionResult> GetBuilds([FromBody] BuildsRequest request, CancellationToken token = default)
    {
        var response = await buildsService.GetBuildResponse(request, token);
        return Ok(response);
    }

    [HttpPost("upgrade-impact/priorities")]
    public async Task<ActionResult<UpgradePriorityResult>> GetUpgradePriorities(
        [FromBody] UpgradePriorityRequest request, CancellationToken token = default)
    {
        if (!request.IsValid()) return BadRequest("Invalid matchup, breakpoint or upgrade levels.");
        return Ok(await buildsService.GetUpgradePriorities(request, token));
    }

    [HttpPost("upgrade-impact/rosters")]
    public async Task<ActionResult<List<ImpactUnit>>> GetUpgradeImpactRosters(
        [FromBody] UpgradeImpactRequest request, CancellationToken token = default)
    {
        if (!UpgradeImpactRequest.IsSelectable(request.Attacker) || !UpgradeImpactRequest.IsSelectable(request.Defender))
            return BadRequest("Choose two commanders or standard races.");

        return Ok(await buildsService.GetUpgradeImpactRosters(request, token));
    }

    [HttpPost("upgrade-breakpoints")]
    public async Task<ActionResult<UpgradeBreakpointResponse>> GetUpgradeBreakpoints(
        [FromBody] UpgradeBreakpointRequest request, CancellationToken token = default)
    {
        if (request.EnemyLevel is < 0 or > 3 || !Enum.IsDefined(request.Direction)
            || request.Builds.Breakpoint is < Breakpoint.Min5 or > Breakpoint.All)
            return BadRequest("Invalid snapshot, direction or enemy level.");

        return Ok(await buildsService.GetUpgradeBreakpoints(request, token));
    }

    [HttpPost("upgrades/timing")]
    public async Task<ActionResult<List<BuildUpgradeTimingDto>>> GetUpgradeTimings(
        [FromBody] BuildsRequest request,
        [FromQuery] bool includeAnecdotal = false,
        CancellationToken token = default)
    {
        var timings = await buildsService.GetUpgradeTimings(request, includeAnecdotal, token);
        return Ok(timings);
    }

    [HttpPost("gas/timing")]
    public async Task<ActionResult<List<BuildGasTimingDto>>> GetGasTimings(
        [FromBody] BuildsRequest request,
        [FromQuery] bool includeAnecdotal = false,
        CancellationToken token = default)
    {
        var timings = await buildsService.GetGasTimings(request, includeAnecdotal, token);
        return Ok(timings);
    }

    [HttpPost("units")]
    public async Task<ActionResult<List<DsUnitListDto>>> GetUnits(DsUnitsRequest request)
    {
        var units = await buildsService.GetUnits(request);
        return Ok(units);
    }

    [HttpGet("unit/{id:int}")]
    public async Task<ActionResult<DsUnitDto>> GetUnit(int id, CancellationToken token)
    {
        var unit = await buildsService.GetUnit(id, token);
        return Ok(unit);
    }

    [HttpGet("units/life-cost")]
    public async Task<ActionResult<IReadOnlyDictionary<string, DsUnitLifeCostDto>>> GetUnitLifeCosts(
        [FromQuery] Commander commander,
        CancellationToken token = default)
    {
        var units = await unitLifeCostService.GetUnitLifeCosts(commander, token);
        return Ok(units);
    }
}
