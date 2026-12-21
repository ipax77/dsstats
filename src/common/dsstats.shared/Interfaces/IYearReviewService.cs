namespace dsstats.shared.Interfaces;

public interface IYearReviewService
{
    Task<YearReview?> GetGlobalAsync(RatingType type, CancellationToken token = default);
    Task<YearReview?> GetPlayerAsync(ToonIdDto player, RatingType type, CancellationToken token = default);
}
