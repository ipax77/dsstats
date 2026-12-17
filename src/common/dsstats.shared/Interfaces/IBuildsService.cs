using dsstats.shared.Units;

namespace dsstats.shared.Interfaces;

public interface IBuildsService
{
    Task<UpgradeBreakpointResponse> GetUpgradeBreakpoints(UpgradeBreakpointRequest request, CancellationToken token = default);
    Task<BuildsResponse> GetBuildResponse(BuildsRequest request, CancellationToken token = default);
    Task<List<BuildUpgradeTimingDto>> GetUpgradeTimings(BuildsRequest request, bool includeAnecdotal = false, CancellationToken token = default);
    Task<List<BuildGasTimingDto>> GetGasTimings(BuildsRequest request, bool includeAnecdotal = false, CancellationToken token = default);
    Task<List<DsUnitListDto>> GetUnits(DsUnitsRequest request);
    Task<DsUnitDto> GetUnit(int dsUnitId);
}
