using System.ComponentModel;
using System.Runtime.InteropServices;
using dsstats.shared;
using dsstats.shared.Builder;

namespace dsstats.builder;

public sealed class WindowsBuilderService : IBuilderService
{
    public bool IsAvailable => OperatingSystem.IsWindows();
    public bool Supports(Commander commander) => IsAvailable && BuilderUnitCatalog.IsSupported(commander);

    public Task BuildAsync(BuilderRequest request, CancellationToken cancellationToken = default)
        => BuildAsync([request], cancellationToken);

    public Task BuildAsync(IReadOnlyList<BuilderRequest> requests, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
        {
            throw new ArgumentException("At least one build request is required.", nameof(requests));
        }
        foreach (var request in requests)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (!Supports(request.Commander))
            {
                throw new NotSupportedException($"{request.Commander} is not supported by the Direct Strike builder.");
            }
        }

        return Task.Run(async () =>
        {
            var width = NativeMethods.GetSystemMetrics(NativeMethods.SmCxScreen);
            var height = NativeMethods.GetSystemMetrics(NativeMethods.SmCyScreen);
            if (width <= 0 || height <= 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not determine the primary display size.");
            }

            var actions = BuildPlanner.CreateBatch(requests, width, height);
            await InputPlayer.PlayAsync(actions, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }
}

internal static class BuildPlanner
{
    private const int ShortDelay = 15;
    private const int ZoomStepDelay = 100;
    private const int ZoomSettleDelay = 1000;
    // TychusPlaceSet hides the outlaw for 1.25 game seconds and then runs
    // UnitBirthBarFinalize for 1 second. Allow a little extra for input latency.
    private const int OutlawLandingDelay = 2500;
    private const int GearDelay = 300;

    // Nothing goes to InputPlayer (including Clear and Reset) until both plans succeed.
    internal static List<BuilderAction> CreateBatch(IReadOnlyList<BuilderRequest> requests, int width, int height)
    {
        List<BuilderAction> actions = [];
        HashSet<int> teams = [];
        foreach (var request in requests)
        {
            if (!teams.Add(request.Mirror ? 3 - request.Team : request.Team))
                throw new BuilderValidationException("Select different target sides for the two builds.");
            actions.AddRange(CreateActions(request, width, height));
        }
        AddChatCommand(actions, "Clear Battle");
        return actions;
    }

    public static List<BuilderAction> CreateActions(BuilderRequest request, int screenWidth, int screenHeight)
    {
        BuilderValidation.ValidateSpawn(request.Commander, request.Team, request.Spawn);
        var upgrades = BuilderValidation.ResolveUpgrades(request.Commander, request.Upgrades);
        BuilderValidation.ValidateResearch(request.Commander, request.Spawn, upgrades);
        var gear = upgrades.Where(u => u.GearOwner != null).ToLookup(u => u.GearOwner!);
        var plan = PlacementPlanner.Place(request);
        var placedUnits = plan.Units;
        if (plan.UnplacedCount > 0)
        {
            var missing = request.Spawn.Units.Where(u => !BuilderValidation.IsAutomatic(request.Commander, u.Name))
                .GroupBy(u => BuilderUnitCatalog.TryGetUnit(request.Commander, u.Name, out var d) ? d.Name : u.Name)
                .Select(g => (g.Key, Count: g.Sum(u => u.Count) - placedUnits.Count(p => p.Definition.Name == g.Key)))
                .Where(g => g.Count > 0).Select(g => $"{g.Count} × {g.Key}");
            throw new BuilderValidationException($"No room for {string.Join(", ", missing)}.");
        }
        if (placedUnits.Count == 0)
            throw new BuilderValidationException($"{request.Commander} has no placeable units.");
        if (request.Mirror)
        {
            request = request with { Team = 3 - request.Team, Mirror = false };
        }
        var screen = new ScreenTransform(request.Team, screenWidth, screenHeight);
        List<BuilderAction> actions = new(Math.Max(64, request.Spawn.Units.Sum(unit => unit.Count) * 3));
        AddSetup(actions, request, screen);

        placedUnits.Sort((left, right) =>
        {
            // Probius unlocks after all six champions. Morph units before placing
            // other units that could obscure the selected spawner on another layer.
            int priority = PlacementOrder(left.Definition).CompareTo(PlacementOrder(right.Definition));
            if (priority != 0) return priority;
            var leftScreen = screen.Map(left.Position, left.Definition.Footprint);
            var rightScreen = screen.Map(right.Position, right.Definition.Footprint);
            var region = GetRegion(leftScreen, screen, left.Definition).CompareTo(GetRegion(rightScreen, screen, right.Definition));
            if (region != 0) return region;
            var y = leftScreen.Y.CompareTo(rightScreen.Y);
            return y != 0 ? y : leftScreen.X.CompareTo(rightScreen.X);
        });

        actions.Add(BuilderAction.Key('Q', ShortDelay));
        Dictionary<(BuilderCard Card, char Key), bool> toggleStates = [];
        HashSet<BuildCell> reserved = [];
        if (gear.Count > 0)
        {
            // Staged outlaws stay on the board until the whole group lands.
            // Protect even the final positions that have not been built yet.
            foreach (var unit in placedUnits)
                Reserve(reserved, unit.Origin, unit.Definition.Footprint);
        }
        List<(PixelPoint Source, PixelPoint Destination, BuilderUnitDefinition Outlaw)> pendingGear = [];
        var currentRegion = -1;
        foreach (var unit in placedUnits)
        {
            var screenPoint = screen.Map(unit.Position, unit.Definition.Footprint);
            var region = GetRegion(screenPoint, screen, unit.Definition);
            if (region != currentRegion)
            {
                EquipOutlaws();
                if (currentRegion > 0 && region < 2)
                {
                    var worker = request.Team == 1 ? '1' : '2';
                    actions.Add(BuilderAction.Key(worker, ShortDelay));
                    actions.Add(BuilderAction.Key(worker, ShortDelay));
                    actions.Add(BuilderAction.Key('Q', ShortDelay));
                }
                currentRegion = region;
                if (region == 1)
                {
                    AddScroll(actions, screen, 250);
                }
                else if (region == 2)
                {
                    var worker = request.Team == 1 ? '1' : '2';
                    actions.Add(BuilderAction.Key(worker, ShortDelay));
                    actions.Add(BuilderAction.Key(worker, ShortDelay));
                    actions.Add(BuilderAction.Key('Q', ShortDelay));
                    AddScroll(actions, screen, request.Team == 2 ? -665 : -500);
                }
            }

            var definition = unit.Definition;
            if (definition.Card != BuilderCard.Units)
                SelectCard(actions, request.Team, definition.Card);
            if (definition.RequiresToggle)
            {
                var slot = (definition.Card, definition.BuildKey);
                var active = toggleStates.GetValueOrDefault(slot, true);
                if (active != definition.IsDefaultToggleState)
                {
                    AddToggle(actions, definition.BuildKey, screen);
                    toggleStates[slot] = definition.IsDefaultToggleState;
                }
            }

            screenPoint = screen.MapInRegion(unit.Position, definition.Footprint, region);
            if ((uint)screenPoint.X >= screenWidth || (uint)screenPoint.Y >= screenHeight)
                throw new BuilderValidationException($"{definition.Name} would be placed outside the screen.");
            var source = screenPoint;
            if (definition.TargetMorph && !definition.IsAir)
            {
                Reserve(reserved, unit.Origin, definition.Footprint);
                int size = definition.Name == "Warhound" ? 1 : definition.Footprint;
                source = FindTemporaryPosition(definition, size, reserved, screen, region, request.Team).Point;
            }
            if (gear.Contains(definition))
            {
                if (screen.WorkerObscures(screenPoint, region))
                {
                    var stage = FindTemporaryPosition(definition, definition.Footprint, reserved, screen, region, request.Team);
                    Reserve(reserved, stage.Origin, definition.Footprint);
                    source = stage.Point;
                }
                pendingGear.Add((source, screenPoint, definition));
            }
            AddBuildUnit(actions, definition.BuildKey, source);
            if (definition.MorphKey is char morph)
            {
                actions.Add(BuilderAction.Key(request.Team == 1 ? '1' : '2', 150));
                actions.Add(BuilderAction.Click(screen.OffsetY(source, definition.SelectionOffsetY), 80));
                actions.Add(BuilderAction.Key(morph, 100));
                if (definition.TargetMorph)
                {
                    if (source != screenPoint) actions.Add(BuilderAction.Move(screenPoint, 100));
                    actions.Add(BuilderAction.Click(screenPoint, 100));
                }
            }
            if (definition.Card != BuilderCard.Units || definition.MorphKey.HasValue)
                SelectCard(actions, request.Team, BuilderCard.Units);
        }

        EquipOutlaws();
        ResetToggleStates(actions, request.Team, screen, toggleStates);
        AddUpgrades(actions, request.Team, upgrades);

        return actions;

        // Let the entire group land together, then use its screen coordinates
        // before any scroll or worker recenter changes the camera.
        void EquipOutlaws()
        {
            if (pendingGear.Count == 0) return;
            actions.Add(BuilderAction.Key(request.Team == 1 ? '1' : '2', 150));
            int delay = OutlawLandingDelay;
            foreach (var (source, destination, outlaw) in pendingGear)
            {
                actions.Add(BuilderAction.Click(source, delay));
                delay = GearDelay;
                foreach (var item in gear[outlaw])
                {
                    // Rattlesnake's fourth gear slot and control group button both show F.
                    if (item.BuildKey == 'f')
                    {
                        var button = screen.Scale(WorkerSlot(0, 3));
                        actions.Add(BuilderAction.Move(button, 100));
                        actions.Add(BuilderAction.Click(button, GearDelay));
                    }
                    else
                        actions.Add(BuilderAction.Key(item.BuildKey, GearDelay));
                }
                if (source != destination)
                {
                    // Reposition teleports the equipped outlaw. The worker stays
                    // at the camera anchor, even when it covers the destination.
                    actions.Add(BuilderAction.Key('T', GearDelay));
                    actions.Add(BuilderAction.Move(destination, 100));
                    actions.Add(BuilderAction.Click(destination, 100));
                }
            }
            pendingGear.Clear();
            SelectCard(actions, request.Team, BuilderCard.Units);
        }
    }

    private static int PlacementOrder(BuilderUnitDefinition definition) => definition.Name switch
    {
        _ when definition.TargetMorph => -1,
        "Probius" => 2,
        _ => definition.MorphKey.HasValue ? 0 : 1
    };

    private static void Reserve(HashSet<BuildCell> cells, BuildCell origin, int size)
    {
        for (int x = 0; x < size; x++)
        for (int y = 0; y < size; y++)
            cells.Add(new(origin.X + x, origin.Y + y));
    }

    private static (PixelPoint Point, BuildCell Origin) FindTemporaryPosition(
        BuilderUnitDefinition definition, int size, HashSet<BuildCell> reserved, ScreenTransform screen, int region, int team)
    {
        var min = screen.Scale(new(550, 170));
        var max = screen.Scale(new(2000, 1000));
        var preferred = screen.Scale(new(900, 600));
        var clearance = screen.Scale(new(150, 0)).X;
        (PixelPoint Point, BuildCell Origin)? best = null;
        int bestDistance = int.MaxValue;
        for (int y = 0; y <= SpawnBuilderFen.Height - size; y++)
        for (int x = 0; x <= SpawnBuilderFen.Width - size; x++)
        {
            if (!Fits(x, y)) continue;
            var point = screen.MapInRegion(new(x + size / 2 - 11, y - (SpawnBuilderFen.Height - 1)), size, region);
            if (point.X < min.X || point.X > max.X || point.Y < min.Y || point.Y > max.Y) continue;
            // Avoid selecting the worker instead of the source unit.
            if (Math.Abs(point.X - screen.Center.X) < clearance || screen.WorkerObscures(point, region)) continue;
            int distance = Math.Abs(point.X - preferred.X) + Math.Abs(point.Y - preferred.Y);
            if (distance >= bestDistance) continue;
            best = (point, new(x, y));
            bestDistance = distance;
        }
        return best ?? throw new BuilderValidationException($"No visible free space to prepare {definition.Name}.");

        bool Fits(int x, int y)
        {
            for (int i = x; i < x + size; i++)
            for (int j = y; j < y + size; j++)
                if (reserved.Contains(new(i, j)) || !SpawnBuilderFen.IsValidCell(team, new(i, j))) return false;
            return true;
        }
    }

    private static void SelectCard(List<BuilderAction> actions, int team, BuilderCard card)
    {
        actions.Add(BuilderAction.Key(team == 1 ? '1' : '2', 100));
        if (card == BuilderCard.Main) return;
        actions.Add(BuilderAction.Key(card switch
        {
            BuilderCard.Units => 'Q',
            BuilderCard.Research => 'W',
            BuilderCard.Special => 'X', // Fenix champions or Dehaka skill menu
            _ => throw new ArgumentOutOfRangeException(nameof(card))
        }, 100));
    }

    private static void ResetToggleStates(
        List<BuilderAction> actions,
        int team,
        ScreenTransform screen,
        IReadOnlyDictionary<(BuilderCard Card, char Key), bool> toggleStates)
    {
        foreach (var card in toggleStates.Where(pair => !pair.Value).GroupBy(pair => pair.Key.Card))
        {
            SelectCard(actions, team, card.Key);
            foreach (var slot in card.OrderBy(pair => pair.Key.Key))
                AddToggle(actions, slot.Key.Key, screen);
        }
    }

    private static void AddUpgrades(List<BuilderAction> actions, int team, IReadOnlyList<BuilderUpgradeDefinition> upgrades)
    {
        BuilderCard? current = null;
        foreach (var upgrade in upgrades)
        {
            if (upgrade.Card == BuilderCard.Gear) continue;
            if (current != upgrade.Card)
            {
                SelectCard(actions, team, upgrade.Card);
                current = upgrade.Card;
            }
            actions.Add(BuilderAction.Key(upgrade.BuildKey, 200));
        }
    }

    private static int GetRegion(PixelPoint point, ScreenTransform screen, BuilderUnitDefinition definition) =>
        screen.OffsetY(point, definition.SelectionOffsetY).Y <= 15 * screen.ScaleY
            ? 1
            : point.Y >= screen.BottomRegionStart * screen.ScaleY ? 2 : 0;

    private static void AddScroll(List<BuilderAction> actions, ScreenTransform screen, int logicalOffset)
    {
        // Move first, then press the middle button. Pressing it before SetCursorPos
        // turns the jump from the previous unit into an unintended camera drag.
        actions.Add(BuilderAction.Move(screen.Center, ShortDelay));
        actions.Add(BuilderAction.RelativeMove(0, 0, 1, middle: true));
        var remaining = Math.Abs((int)(logicalOffset * screen.ScaleY));
        var direction = Math.Sign(logicalOffset);
        while (remaining > 0)
        {
            var step = Math.Min(8, remaining);
            actions.Add(BuilderAction.RelativeMove(0, step * direction, 1, middle: true));
            remaining -= step;
        }
        actions.Add(BuilderAction.Move(screen.Center, ShortDelay));
    }

    private static void AddSetup(List<BuilderAction> actions, BuilderRequest request, ScreenTransform screen)
    {
        for (var index = 0; index < 5; index++)
        {
            actions.Add(BuilderAction.VirtualKey(NativeMethods.VkPrior, ZoomStepDelay));
        }

        var worker = request.Team == 1 ? '1' : '2';
        // A fresh tutorial map animates the camera while zooming out. Wait before
        // selecting the worker so setup and the first placements use the final view.
        actions.Add(BuilderAction.Key(worker, ZoomSettleDelay));
        actions.Add(BuilderAction.Key(worker, ShortDelay));
        AddChatCommand(actions, "Infinite");
        if (request.Preparation?.ClearUnits == true)
        {
            AddChatCommand(actions, "Clear");
        }
        if (request.Preparation?.ResetResearch == true)
        {
            AddChatCommand(actions, "Reset");
        }
        if (request.Preparation?.ToggleBase == true)
        {
            AddChatCommand(actions, "Base");
        }
        if (request.Preparation?.EnableVision == true)
        {
            AddChatCommand(actions, "Vision");
        }
        AddChatCommand(actions, "Tier");

        if (request.Team == 1)
        {
            AddChatCommand(actions, "Repick");
            var repick = screen.Scale(RepickPosition(request.Commander));
            actions.Add(BuilderAction.Click(repick, 250));
        }
        else
        {
            AddChatCommand(actions, $"enemy {request.Commander.ToString().ToLowerInvariant()}");
        }

        var center = screen.Center;
        actions.Add(BuilderAction.Move(center, 150));
        actions.Add(BuilderAction.Click(center, 100));
        actions.Add(BuilderAction.Key(worker, 200, control: true));
    }

    // DefaultSettingsWorker (bottom) and CommandCardTopRight use different origins.
    internal static PixelPoint RepickPosition(Commander commander) => commander switch
    {
        Commander.Protoss => new(2107, 992),
        Commander.Terran => new(2196, 992),
        Commander.Zerg => new(2285, 992),
        Commander.Stetmann => new(2107, 1080),
        Commander.Mengsk => new(2196, 1080),
        Commander.Artanis => WorkerSlot(0, 0),
        Commander.Vorazun => WorkerSlot(0, 1),
        Commander.Karax => WorkerSlot(0, 2),
        Commander.Alarak => WorkerSlot(0, 3),
        Commander.Fenix => WorkerSlot(0, 4),
        Commander.Raynor => WorkerSlot(1, 0),
        Commander.Swann => WorkerSlot(1, 1),
        Commander.Nova => WorkerSlot(1, 2),
        Commander.Horner => WorkerSlot(1, 3),
        Commander.Tychus => WorkerSlot(1, 4),
        Commander.Kerrigan => WorkerSlot(2, 0),
        Commander.Zagara => WorkerSlot(2, 1),
        Commander.Abathur => WorkerSlot(2, 2),
        Commander.Stukov => WorkerSlot(2, 3),
        Commander.Dehaka => WorkerSlot(2, 4),
        _ => throw new NotSupportedException($"Cannot select {commander}.")
    };

    private static PixelPoint WorkerSlot(int row, int column) => new(2106 + column * 89, 1179 + row * 88);

    internal static void AddChatCommand(List<BuilderAction> actions, string command)
    {
        actions.Add(BuilderAction.VirtualKey(NativeMethods.VkReturn, ShortDelay));
        foreach (var character in command)
        {
            actions.Add(BuilderAction.Key(character, ShortDelay));
        }
        actions.Add(BuilderAction.VirtualKey(NativeMethods.VkReturn, ShortDelay));
    }

    private static void AddBuildUnit(List<BuilderAction> actions, char key, PixelPoint position)
    {
        actions.Add(BuilderAction.Move(position, ShortDelay));
        actions.Add(BuilderAction.Key(key, ShortDelay));
        actions.Add(BuilderAction.Click(position, ShortDelay));
    }

    private static void AddToggle(List<BuilderAction> actions, char key, ScreenTransform screen)
    {
        const string keys = "qwertasdfgzxcvb";
        var index = keys.IndexOf(char.ToLowerInvariant(key));
        if (index < 0)
        {
            return;
        }
        var row = index / 5;
        var column = index % 5;
        var position = screen.Scale(WorkerSlot(row, column));
        actions.Add(BuilderAction.Move(position, 100));
        actions.Add(BuilderAction.RightClick(position, 30));
        actions.Add(BuilderAction.Move(screen.Center, 100));
    }
}

internal sealed class ScreenTransform
{
    private readonly double scaleX;
    private readonly double scaleY;
    private readonly Homography homography;
    private readonly Homography? bottomHomography;
    private readonly int bottomOffset;

    public ScreenTransform(int team, int width, int height)
    {
        scaleX = width / 2560d;
        scaleY = height / 1440d;
        Center = Scale(team == 1 ? new PixelPoint(1410, 470) : new PixelPoint(1278, 581));
        // P4's lower border crosses the interior white line near the old cutoff.
        // Scroll the complete edge segment so adjacent cells share one camera state.
        BottomRegionStart = team == 1 ? 1140 : 1050;
        bottomOffset = team == 1 ? -300 : -400;
        PixelPoint[] destination = team == 1
            ? [new(1124, -110), new(2100, 765), new(1468, 1423), new(485, 437)]
            // The exact opponent right vertex lies on the map boundary. Keep the
            // calibrated click slightly inside so StarCraft accepts the placement.
            : [new(1128, -50), new(2104, 825), new(1469, 1503), new(482, 498)];
        homography = new(
            [new(0, 0), new(17, -17), new(6, -28), new(-11, -11)],
            destination);
        if (team == 2)
        {
            // At the lower camera limit P4 has a slightly flatter perspective,
            // measured from the blue border as +0.936 and -1.013.
            bottomHomography = new(
                [new(0, 0), new(17, -17), new(6, -28), new(-11, -11)],
                [new(1128, -50), new(2104, 860), new(1469, 1503), new(482, 579)]);
        }
    }

    public PixelPoint Center { get; }
    public int BottomRegionStart { get; }
    public double ScaleY => scaleY;
    public PixelPoint Scale(PixelPoint point) => new((int)(point.X * scaleX), (int)(point.Y * scaleY));
    public PixelPoint OffsetY(PixelPoint point, int logicalOffset) => new(point.X, point.Y + (int)(logicalOffset * scaleY));

    public bool WorkerObscures(PixelPoint point, int region)
    {
        // The centered worker and its platform cover roughly 200×200 pixels
        // at 1440p. Allow for small outlaws that have no exposed edge.
        var worker = Scale(new(1280, 581));
        return region == 0 && Math.Abs(point.X - worker.X) <= 120 * scaleX
            && Math.Abs(point.Y - worker.Y) <= 120 * scaleY;
    }

    public PixelPoint MapInRegion(GridPoint point, int footprint, int region)
    {
        var projected = Map(point, footprint, bottomView: region == 2);
        return region switch
        {
            1 => OffsetY(projected, 125),
            2 => OffsetY(projected, bottomOffset),
            _ => projected
        };
    }

    public PixelPoint Map(GridPoint point, int footprint, bool bottomView = false)
    {
        var evenCenterOffset = (footprint & 1) == 0 ? (footprint - 1) / 2d : 0;
        var x = point.X - evenCenterOffset;
        var y = point.Y + evenCenterOffset;
        var transform = bottomView && bottomHomography is not null ? bottomHomography : homography;
        return Scale(transform.Transform(x, y));
    }
}

internal sealed class Homography
{
    private readonly double[] matrix;

    public Homography(ReadOnlySpan<GridPoint> source, ReadOnlySpan<PixelPoint> destination)
    {
        Span<double> augmented = stackalloc double[8 * 9];
        for (var index = 0; index < 4; index++)
        {
            var row = index * 2;
            var x = source[index].X;
            var y = source[index].Y;
            var u = destination[index].X;
            var v = destination[index].Y;
            SetRow(augmented, row, x, y, u, true);
            SetRow(augmented, row + 1, x, y, v, false);
        }

        Solve(augmented);
        matrix = new double[9];
        for (var index = 0; index < 8; index++) matrix[index] = augmented[index * 9 + 8];
        matrix[8] = 1;
    }

    public PixelPoint Transform(double x, double y)
    {
        var denominator = matrix[6] * x + matrix[7] * y + 1;
        return new(
            (int)((matrix[0] * x + matrix[1] * y + matrix[2]) / denominator),
            (int)((matrix[3] * x + matrix[4] * y + matrix[5]) / denominator));
    }

    private static void SetRow(Span<double> data, int row, double x, double y, double target, bool horizontal)
    {
        var offset = row * 9;
        if (horizontal)
        {
            data[offset] = x; data[offset + 1] = y; data[offset + 2] = 1;
            data[offset + 6] = -x * target; data[offset + 7] = -y * target;
        }
        else
        {
            data[offset + 3] = x; data[offset + 4] = y; data[offset + 5] = 1;
            data[offset + 6] = -x * target; data[offset + 7] = -y * target;
        }
        data[offset + 8] = target;
    }

    private static void Solve(Span<double> data)
    {
        for (var pivot = 0; pivot < 8; pivot++)
        {
            var best = pivot;
            for (var row = pivot + 1; row < 8; row++)
            {
                if (Math.Abs(data[row * 9 + pivot]) > Math.Abs(data[best * 9 + pivot])) best = row;
            }
            if (best != pivot)
            {
                for (var column = pivot; column < 9; column++)
                    (data[pivot * 9 + column], data[best * 9 + column]) = (data[best * 9 + column], data[pivot * 9 + column]);
            }
            var divisor = data[pivot * 9 + pivot];
            if (Math.Abs(divisor) < 1e-10) throw new InvalidOperationException("Invalid screen calibration.");
            for (var column = pivot; column < 9; column++) data[pivot * 9 + column] /= divisor;
            for (var row = 0; row < 8; row++)
            {
                if (row == pivot) continue;
                var factor = data[row * 9 + pivot];
                for (var column = pivot; column < 9; column++) data[row * 9 + column] -= factor * data[pivot * 9 + column];
            }
        }
    }
}

internal static class InputPlayer
{
    public static async Task PlayAsync(IReadOnlyList<BuilderAction> actions, CancellationToken cancellationToken)
    {
        var shiftDown = false;
        var controlDown = false;
        var middleDown = false;
        try
        {
            foreach (var action in actions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (action.DelayMs > 0) await Task.Delay(action.DelayMs, cancellationToken).ConfigureAwait(false);
                SetModifier(NativeMethods.VkShift, action.Shift, ref shiftDown);
                SetModifier(NativeMethods.VkControl, action.Control, ref controlDown);
                if (action.Middle != middleDown)
                {
                    NativeMethods.SetMiddleButton(action.Middle);
                    middleDown = action.Middle;
                }
                switch (action.Kind)
                {
                    case BuilderActionKind.Key:
                        NativeMethods.PressKey((byte)action.KeyCode);
                        break;
                    case BuilderActionKind.Move:
                        NativeMethods.SetCursorPos(action.X, action.Y);
                        break;
                    case BuilderActionKind.Click:
                        NativeMethods.SetCursorPos(action.X, action.Y);
                        NativeMethods.Click(false);
                        break;
                    case BuilderActionKind.RightClick:
                        NativeMethods.SetCursorPos(action.X, action.Y);
                        NativeMethods.Click(true);
                        break;
                    case BuilderActionKind.RelativeMove:
                        NativeMethods.MoveRelative(action.X, action.Y);
                        break;
                }
            }
        }
        finally
        {
            if (shiftDown) NativeMethods.KeyUp(NativeMethods.VkShift);
            if (controlDown) NativeMethods.KeyUp(NativeMethods.VkControl);
            if (middleDown) NativeMethods.SetMiddleButton(false);
        }
    }

    private static void SetModifier(byte key, bool requested, ref bool current)
    {
        if (requested == current) return;
        if (requested) NativeMethods.KeyDown(key); else NativeMethods.KeyUp(key);
        current = requested;
    }
}

internal static class NativeMethods
{
    public const int SmCxScreen = 0;
    public const int SmCyScreen = 1;
    public const byte VkShift = 0x10;
    public const byte VkControl = 0x11;
    public const byte VkReturn = 0x0D;
    public const byte VkPrior = 0x21;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;
    private const uint MouseMiddleDown = 0x0020;
    private const uint MouseMiddleUp = 0x0040;
    private const uint MouseMove = 0x0001;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")]
    private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);
    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

    public static void KeyDown(byte key) => keybd_event(key, 0, 0, UIntPtr.Zero);
    public static void KeyUp(byte key) => keybd_event(key, 0, KeyEventKeyUp, UIntPtr.Zero);
    public static void PressKey(byte key) { KeyDown(key); KeyUp(key); }
    public static void Click(bool right)
    {
        mouse_event(right ? MouseRightDown : MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
        mouse_event(right ? MouseRightUp : MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
    }
    public static void SetMiddleButton(bool down) =>
        mouse_event(down ? MouseMiddleDown : MouseMiddleUp, 0, 0, 0, UIntPtr.Zero);
    public static void MoveRelative(int x, int y) =>
        mouse_event(MouseMove, unchecked((uint)x), unchecked((uint)y), 0, UIntPtr.Zero);
}

internal readonly record struct PixelPoint(int X, int Y);
internal enum BuilderActionKind : byte { Key, Move, Click, RightClick, RelativeMove }
internal readonly record struct BuilderAction(BuilderActionKind Kind, int X, int Y, int KeyCode, int DelayMs, bool Shift, bool Control, bool Middle)
{
    public static BuilderAction Key(char character, int delay, bool control = false)
    {
        var upper = char.ToUpperInvariant(character);
        var key = char.IsAsciiLetterUpper(upper) || char.IsAsciiDigit(upper)
            ? upper
            : character == ' ' ? 0x20 : throw new ArgumentOutOfRangeException(nameof(character));
        return new(BuilderActionKind.Key, 0, 0, key, delay, char.IsLetter(character) && char.IsUpper(character), control, false);
    }
    public static BuilderAction VirtualKey(int key, int delay) => new(BuilderActionKind.Key, 0, 0, key, delay, false, false, false);
    public static BuilderAction Move(PixelPoint point, int delay, bool middle = false) => new(BuilderActionKind.Move, point.X, point.Y, 0, delay, false, false, middle);
    public static BuilderAction RelativeMove(int x, int y, int delay, bool middle = false) => new(BuilderActionKind.RelativeMove, x, y, 0, delay, false, false, middle);
    public static BuilderAction Click(PixelPoint point, int delay) => new(BuilderActionKind.Click, point.X, point.Y, 0, delay, false, false, false);
    public static BuilderAction RightClick(PixelPoint point, int delay) => new(BuilderActionKind.RightClick, point.X, point.Y, 0, delay, false, false, false);
}
