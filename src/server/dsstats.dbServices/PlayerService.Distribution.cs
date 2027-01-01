using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;

namespace dsstats.dbServices;

public partial class PlayerService
{
    public async Task<DistributionResponse> GetRatingDistribution(DistributionRequest request)
    {
        var ratingType = request.RatingType;
        return await cache.GetOrCreateAsync(request.GetMemKey(),
            async ct => await CreateDistributionResponse(ratingType, ct), CachePolicies.Daily);
    }

    private async Task<DistributionResponse> CreateDistributionResponse(RatingType ratingType, CancellationToken token)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);

        var group = from r in context.PlayerRatings
                    where r.RatingType == ratingType
                        && r.Rating > 0 && r.Rating < 3000
                    group r by new { Rating = Math.Floor(r.Rating / 10.0) * 10 } into g
                    orderby g.Key.Rating
                    select new DistributionItem
                    {
                        Rating = (int)g.Key.Rating + 5,
                        Count = g.Count()
                    };

        var items = await group.ToListAsync(token);

        // remove outliers at the start and end - 'normalize' 1k default raing here
        items = items
                .SkipWhile(x => x.Count <= 2)
                .ToList();

        items.Reverse();
        items = items
            .SkipWhile(x => x.Count <= 2)
            .ToList();
        items.Reverse();

        var defaultBucket = items.FirstOrDefault(x => x.Rating == 1000);
        if (defaultBucket != null)
        {
            items.Remove(defaultBucket);
        }

        int mergeFrom = 2200;
        int mergedCount = items.Where(x => x.Rating >= mergeFrom).Sum(x => x.Count);

        items = items
            .Where(x => x.Rating < mergeFrom)
            .ToList();

        items.Add(new DistributionItem { Rating = mergeFrom, Count = mergedCount });

        return new()
        {
            Items = items,
        };
    }
}
