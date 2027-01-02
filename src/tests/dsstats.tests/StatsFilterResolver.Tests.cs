using dsstats.dbServices.Stats;
using dsstats.shared;
using System.Text.Json;

namespace dsstats.tests;

[TestClass]
public sealed class StatsFilterResolverTests
{
    [TestMethod]
    public async Task AdjacentFilterRangesDoNotShareCounts()
    {
        await using var fixture = await SynergyStatsProviderTests.TestFixture.CreateAsync();
        var date = new DateTime(2026, 2, 15);
        await SynergyStatsProviderTests.SeedReplayAsync(fixture.Context, 1, date, expectedWinProbability: 0.5);
        var provider = new CountStatsProvider(fixture.ContextFactory, fixture.Caching.Cache);
        var filter = new StatsFilter { DateRange = new() { From = date, To = date.AddDays(1) } };
        var request = new StatsRequest { RatingType = RatingType.Commanders, Filter = filter };
        filter.Exp2WinRange.To = 91;
        filter.TeamRatingRange.From = 500;
        var key = request.GetMemKey(StatsType.Count);
        Assert.AreEqual(1, (await provider.GetStatsAsync(request)).Count);

        filter.Exp2WinRange.To = 9;
        filter.TeamRatingRange.From = 1500;
        Assert.AreEqual(0, (await provider.GetStatsAsync(request)).Count);
        Assert.AreNotEqual(key, request.GetMemKey(StatsType.Count));
        var midnight = request.GetMemKey(StatsType.Count);
        filter.DateRange.From = date.AddTicks(1);
        Assert.AreNotEqual(midnight, request.GetMemKey(StatsType.Count));
    }

    [TestMethod]
    public void Resolve_LegacyAll_MatchesAllTime()
    {
        var request = new StatsRequest { TimePeriod = TimePeriod.None };
        var allTime = new StatsRequest { TimePeriod = TimePeriod.AllTime };

        var filter = StatsFilterResolver.Resolve(request);

        Assert.AreEqual(DateTime.MinValue, filter.FromDate);
        Assert.AreEqual(DateTime.MaxValue, filter.ToDate);
        Assert.AreEqual(allTime.GetMemKey(StatsType.Winrate), request.GetMemKey(StatsType.Winrate));
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("""{"timePeriod":999}""")]
    [DataRow("""{"timePeriod":14}""")]
    public void Resolve_MissingOrUnsupportedPeriod_UsesLast90Days(string json)
    {
        var request = JsonSerializer.Deserialize<StatsRequest>(json, JsonSerializerOptions.Web)!;
        var expected = Data.GetTimePeriodInfo(TimePeriod.Last90Days);

        var filter = StatsFilterResolver.Resolve(request);

        Assert.AreEqual(expected.Start, filter.FromDate);
        Assert.AreEqual(expected.End, filter.ToDate);
    }

    [TestMethod]
    [DataRow(TimePeriod.None)]
    [DataRow(TimePeriod.Custom)]
    [DataRow(TimePeriod.LastYear)]
    public void Resolve_ExplicitDateRange_TakesPrecedence(TimePeriod period)
    {
        var request = new StatsRequest
        {
            TimePeriod = period,
            Filter = new()
            {
                DateRange = new() { From = new DateTime(2023, 5, 1), To = new DateTime(2023, 6, 1) }
            }
        };

        var filter = StatsFilterResolver.Resolve(request);

        Assert.AreEqual(request.Filter.DateRange.From, filter.FromDate);
        Assert.AreEqual(request.Filter.DateRange.To, filter.ToDate);
        Assert.IsTrue(filter.HasToDate);
    }
}
