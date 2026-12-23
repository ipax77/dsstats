using dsstats.shared.Units;
using dsstats.shared.UpgradeImpact;

namespace dsstats.shared.Interfaces;

public interface IBuildsService
{
    Task<UpgradePriorityResult> GetUpgradePriorities(UpgradePriorityRequest request, CancellationToken token = default);
    Task<List<ImpactUnit>> GetUpgradeImpactRosters(UpgradeImpactRequest request, CancellationToken token = default);
    Task<UpgradeBreakpointResponse> GetUpgradeBreakpoints(UpgradeBreakpointRequest request, CancellationToken token = default);
    Task<BuildsResponse> GetBuildResponse(BuildsRequest request, CancellationToken token = default);
    Task<List<BuildUpgradeTimingDto>> GetUpgradeTimings(BuildsRequest request, bool includeAnecdotal = false, CancellationToken token = default);
    Task<List<BuildGasTimingDto>> GetGasTimings(BuildsRequest request, bool includeAnecdotal = false, CancellationToken token = default);
    Task<List<DsUnitListDto>> GetUnits(DsUnitsRequest request);
    Task<DsUnitDto> GetUnit(int dsUnitId, CancellationToken token = default);
}
