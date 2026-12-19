using dsstats.dbServices.Stats;
using dsstats.shared;
using System.Text.Json;

namespace dsstats.tests;

[TestClass]
public sealed class StatsFilterResolverTests
{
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
