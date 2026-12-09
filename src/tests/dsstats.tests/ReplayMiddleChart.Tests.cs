using dsstats.shared;
using dsstats.weblib.Replays;

namespace dsstats.tests;

[TestClass]
public sealed class ReplayMiddleChartTests
{
    [TestMethod]
    public void MiddleShareUsesElapsedControlAndLeavesNeutralTime()
    {
        ReplayDto replay = new() { Duration = 100, MiddleChanges = [2, 10, 70] };
        Assert.AreEqual((0d, 0d), ReplayHelper.GetMiddlePercent(replay, 10));
        Assert.AreEqual((0d, 40d), ReplayHelper.GetMiddlePercent(replay, 50));
        Assert.AreEqual((30d, 60d), ReplayHelper.GetMiddlePercent(replay, 120));
        Assert.AreEqual((0d, 0d), ReplayHelper.GetMiddlePercent(new ReplayDto(), 0));
    }

    [TestMethod]
    public void ChartChoosesNearestDecodedTimeWithEarlierTies()
    {
        var replay = new ReplayDto { Duration = 840, Players = [new() { Spawns = [
            new() { Breakpoint = Breakpoint.All }, new() { Breakpoint = Breakpoint.Min5 },
            new() { Breakpoint = Breakpoint.None }, new() { Breakpoint = Breakpoint.Min15 }] }] };
        var helper = new ReplayHelper(new() { Replay = replay }, new(new DotNetSpawnPlaybackSidecarDecoder()));
        Assert.AreEqual(2, helper.Breakpoints.Count);
        Assert.AreEqual(Breakpoint.All, helper.SelectedBreakpoint?.Value);
        Assert.AreEqual(Breakpoint.Min5, helper.NearestBreakpoint(570)?.Value);
        Assert.AreEqual(Breakpoint.All, helper.NearestBreakpoint(571)?.Value);
        helper.SetBreakpoint(Breakpoint.Min5);
        Assert.AreEqual(300, helper.SelectedBreakpoint?.Seconds);
    }

    [TestMethod]
    public void ShortReplayRequiresADecodedBreakpointForSelection()
    {
        var replay = new ReplayDto { Duration = 80 };
        var details = new ReplayDetails { Replay = replay };
        var cache = new SpawnPlaybackSidecarCache(new DotNetSpawnPlaybackSidecarDecoder());
        Assert.IsNull(new ReplayHelper(details, cache).NearestBreakpoint(10));
        replay.Players.Add(new() { Spawns = [new() { Breakpoint = Breakpoint.All }] });
        Assert.AreEqual(80, new ReplayHelper(details, cache).NearestBreakpoint(10)?.Seconds);
    }
}
