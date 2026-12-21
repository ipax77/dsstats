using dsstats.shared;
using dsstats.shared.Interfaces;
using System.Net;
using System.Net.Http.Json;

namespace dsstats.apiServices;

public sealed class YearReviewService(IHttpClientFactory factory) : IYearReviewService
{
    private readonly HttpClient client = factory.CreateClient("api");

    public async Task<YearReview?> GetGlobalAsync(RatingType type, CancellationToken token = default)
    {
        using var response = await client.GetAsync($"api10/YearReview/2026/{type}", token);
        return await ReadAsync(response, token);
    }

    public async Task<YearReview?> GetPlayerAsync(ToonIdDto player, RatingType type, CancellationToken token = default)
    {
        var request = new PlayerProfileRequest { ToonId = player, RatingType = type };
        using var response = await client.PostAsJsonAsync("api10/YearReview/2026/player", request, token);
        return await ReadAsync(response, token);
    }

    private static async Task<YearReview?> ReadAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<YearReview>(cancellationToken: token)
            ?? throw new HttpRequestException("Empty year review response.");
    }
}
