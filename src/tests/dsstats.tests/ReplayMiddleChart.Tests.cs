using dsstats.shared;
using dsstats.weblib.Replays;

namespace dsstats.tests;

[TestClass]
public sealed class ReplayMiddleChartTests
{
    [TestMethod]
    [DataRow(new[] { 1, 10 }, "0 changes")]
    [DataRow(new[] { 2, 10, 70 }, "1 change")]
    [DataRow(new[] { 2, 0, 15, 70, 100 }, "3 changes")]
    [DataRow(new int[0], "Changes unavailable")]
    [DataRow(new[] { 0, 10 }, "Changes unavailable")]
    [DataRow(new[] { 1, 100 }, "Changes unavailable")]
    [DataRow(new[] { 1, 10, 10 }, "1 change")]
    [DataRow(new[] { 1, 10, 9 }, "Changes unavailable")]
    [DataRow(new[] { 2, 10, 101 }, "Changes unavailable")]
    public void MiddleChangesExcludeFirstCaptureAndRejectInvalidTimelines(int[] changes, string expected)
    {
        var replay = new ReplayDto { Duration = 100, MiddleChanges = [.. changes] };
        var helper = new ReplayHelper(new() { Replay = replay }, new(new DotNetSpawnPlaybackSidecarDecoder()));
        Assert.AreEqual(expected, helper.MiddleChangeLabel);
    }

    [TestMethod]
    public void SameSecondRecaptureCountsBothChangesWithoutAddingControlTime()
    {
        ReplayDto replay = new() { Duration = 100, MiddleChanges = [1, 10, 55, 55, 70] };
        var helper = new ReplayHelper(new() { Replay = replay }, new(new DotNetSpawnPlaybackSidecarDecoder()));

        Assert.AreEqual("3 changes", helper.MiddleChangeLabel);
        Assert.AreEqual((60d, 30d), helper.FinalMiddle);
    }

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
    [DataRow(0, 0, "")]
    [DataRow(81, 80, "Cannon")]
    [DataRow(20, 10, "Cannon,Bunker")]
    [DataRow(20, 20, "Bunker,Cannon")]
    public void ObjectiveMarkersUseRecordedMatchTimesWithoutAddingSelectableBreakpoints(int bunker, int cannon, string names)
    {
        var replay = new ReplayDto { Duration = 80, Bunker = bunker, Cannon = cannon };
        var helper = new ReplayHelper(new() { Replay = replay }, new(new DotNetSpawnPlaybackSidecarDecoder()));
        Assert.AreEqual(names, string.Join(",", helper.Objectives.Select(o => o.Name)));
        foreach (var objective in helper.Objectives)
            Assert.AreEqual(objective.Name == "Bunker" ? bunker : cannon, objective.Seconds);
        Assert.IsNull(helper.NearestBreakpoint(20));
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
