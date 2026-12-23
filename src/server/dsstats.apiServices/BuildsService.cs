using dsstats.shared;
using dsstats.shared.Interfaces;
using dsstats.shared.Units;
using dsstats.shared.UpgradeImpact;
using System.Net.Http.Json;

namespace dsstats.apiServices;

public class BuildsService(IHttpClientFactory httpClientFactory) : IBuildsService
{
    private readonly HttpClient _httpClient = httpClientFactory.CreateClient("api");

    public async Task<UpgradePriorityResult> GetUpgradePriorities(UpgradePriorityRequest request, CancellationToken token = default)
    {
        using var response = await _httpClient.PostAsJsonAsync("api10/Builds/upgrade-impact/priorities", request, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<UpgradePriorityResult>(cancellationToken: token)
            ?? throw new InvalidDataException("Missing upgrade priorities.");
    }

    public async Task<List<ImpactUnit>> GetUpgradeImpactRosters(UpgradeImpactRequest request, CancellationToken token = default)
    {
        using var response = await _httpClient.PostAsJsonAsync("api10/Builds/upgrade-impact/rosters", request, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<ImpactUnit>>(cancellationToken: token)
            ?? throw new InvalidDataException("Missing upgrade impact rosters.");
    }

    public async Task<UpgradeBreakpointResponse> GetUpgradeBreakpoints(UpgradeBreakpointRequest request, CancellationToken token = default)
    {
        using var response = await _httpClient.PostAsJsonAsync("api10/Builds/upgrade-breakpoints", request, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<UpgradeBreakpointResponse>(cancellationToken: token)
            ?? throw new InvalidDataException("Missing upgrade breakpoint response.");
    }

    public async Task<BuildsResponse> GetBuildResponse(BuildsRequest request, CancellationToken token = default)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("api10/Builds", request, token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<BuildsResponse>(cancellationToken: token) ?? new BuildsResponse();
        }
        catch (Exception)
        {
            return new BuildsResponse();
        }
    }

    public async Task<List<BuildUpgradeTimingDto>> GetUpgradeTimings(BuildsRequest request, bool includeAnecdotal = false, CancellationToken token = default)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync($"api10/Builds/upgrades/timing?includeAnecdotal={includeAnecdotal}", request, token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<List<BuildUpgradeTimingDto>>(cancellationToken: token) ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    public async Task<List<BuildGasTimingDto>> GetGasTimings(BuildsRequest request, bool includeAnecdotal = false, CancellationToken token = default)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync($"api10/Builds/gas/timing?includeAnecdotal={includeAnecdotal}", request, token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<List<BuildGasTimingDto>>(cancellationToken: token) ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    public async Task<List<DsUnitListDto>> GetUnits(DsUnitsRequest request)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("api10/Builds/units", request);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<List<DsUnitListDto>>() ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    public async Task<DsUnitDto> GetUnit(int id, CancellationToken token = default)
    {
        try
        {
            var response = await _httpClient.GetFromJsonAsync<DsUnitDto>($"api10/Builds/unit/{id}", token);
            return response ?? new();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new();
        }
    }
}
