using dsstats.shared;
using dsstats.shared.Interfaces;
using System.Net.Http.Json;

namespace dsstats.apiServices;

public class ReplayRepository(IHttpClientFactory httpClientFactory) : IReplayRepository
{
    private readonly HttpClient _httpClient = httpClientFactory.CreateClient("api");

    public async Task<ReplayDetails?> GetSharedReplay(int version, string digest, CancellationToken token = default)
    {
        if (version != MatchHashV1.Version || !MatchHashV1.IsValid(digest)) return null;
        try
        {
            using var response = await _httpClient.GetAsync($"api10/Replays/match/v{version}/{digest}", token);
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<ReplayDetails>(token) : null;
        }
        catch (HttpRequestException) { return null; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
    }

    public async Task<ReplayDetails?> GetReplayDetails(string replayHash)
    {
        try
        {
            var response = await _httpClient.GetAsync($"api10/Replays/{replayHash}");
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<ReplayDetails>();
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<byte[]?> GetReplaySpawnPlayback(string replayHash, CancellationToken token = default)
    {
        try
        {
            var response = await _httpClient.GetAsync($"api10/Replays/{replayHash}/spawn-playback", token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return null;
            }

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsByteArrayAsync(token);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<ReplaySpawnPositionsDto?> GetReplaySpawnPositions(string replayHash, CancellationToken token = default)
    {
        try
        {
            var response = await _httpClient.GetAsync($"api10/Replays/{replayHash}/spawn-positions", token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return null;
            }

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<ReplaySpawnPositionsDto>(cancellationToken: token);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<ReplayRatingDto?> GetReplayRating(string replayHash)
    {
        try
        {
            var response = await _httpClient.GetAsync($"api10/Replays/rating/{replayHash}");
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<ReplayRatingDto>();
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<List<ReplayListDto>> GetReplays(ReplaysRequest request, CancellationToken token = default)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("api10/Replays/list", request, token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<List<ReplayListDto>>(cancellationToken: token) ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    public async Task<int> GetReplaysCount(ReplaysRequest request, CancellationToken token = default)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("api10/Replays/listcount", request, token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<int>(cancellationToken: token);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public async Task<ReplayDetails?> GetArcadeReplayDetails(string replayHash)
    {
        try
        {
            var response = await _httpClient.GetAsync($"api10/Replays/arcade/{replayHash}");
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<ReplayDetails>();
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<List<ReplayListDto>> GetArcadeReplays(ArcadeReplaysRequest request, CancellationToken token = default)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("api10/Replays/arcade/list", request, token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<List<ReplayListDto>>(cancellationToken: token) ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    public async Task<int> GetArcadeReplaysCount(ArcadeReplaysRequest request, CancellationToken token = default)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("api10/Replays/arcade/listcount", request, token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<int>(cancellationToken: token);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public async Task<ReplayDetails?> GetLatestReplay()
    {
        return null;
    }

    public async Task<List<ReplayRatingDto>> GetReplayRatings(string replayHash, CancellationToken token = default)
        => await _httpClient.GetFromJsonAsync<List<ReplayRatingDto>>($"api10/Replays/ratings/{replayHash}", token) ?? [];

    public async Task<ReplayDetails?> GetNextReplay(bool after, string replayHash)
    {
        return null;
    }
}
