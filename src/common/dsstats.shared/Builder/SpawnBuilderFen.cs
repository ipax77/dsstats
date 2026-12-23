using System.Globalization;
using System.Text;

namespace dsstats.shared.Builder;

public sealed record SpawnBuilderFenResult(
    Commander Commander,
    int Team,
    SpawnDto Spawn,
    IReadOnlyList<UpgradeDto> Upgrades);

public static class SpawnBuilderFen
{
    public const ushort FormatVersion = 1;
    public const int Width = BuildGrid.Width;
    public const int Height = BuildGrid.Height;

    public readonly record struct Cell(int X, int Y);
    private const string Prefix = "DSF1";

    public static string Encode(
        Commander commander,
        int team,
        SpawnDto spawn,
        IReadOnlyList<UpgradeDto>? upgrades = null)
    {
        ArgumentNullException.ThrowIfNull(spawn);
        ValidateMetadata(commander, team);
        if (BuilderUnitCatalog.IsCommander(commander))
            BuilderValidation.ValidateSpawn(commander, team, spawn);

        char[] ground = new char[Width * Height];
        char[] air = new char[Width * Height];
        char[]? colossusLayer = null;

        foreach (var unit in spawn.Units)
        {
            if (!BuilderUnitCatalog.TryGetUnit(commander, unit.Name, out var definition)
                || unit.Positions is not { Count: >= 2 } positions)
            {
                continue;
            }

            var board = definition.Layer switch
            {
                BuildLayer.Colossus => colossusLayer ??= new char[Width * Height],
                BuildLayer.Air => air,
                _ => ground
            };
            for (var index = 0; index + 1 < positions.Count; index += 2)
            {
                if (BuildGrid.TryGetCell(team, new(positions[index], positions[index + 1]), out var normalized))
                {
                    int slot = normalized.Y * Width + normalized.X;
                    if (board[slot] != '\0')
                    {
                        BuilderUnitCatalog.TryGetUnit(commander, board[slot], out var previous);
                        throw new BuilderValidationException(
                            $"DSF1 cannot store both {previous.Name} and {definition.Name} at ({positions[index]}, {positions[index + 1]}) on one layer.");
                    }
                    board[slot] = definition.Symbol;
                }
            }
        }

        // Aberrations and Tyrannozors have their own collision plane. Their
        // symbols identify it even when the DSF1 ground slot is occupied.
        if (colossusLayer != null)
        {
            for (int i = 0; i < colossusLayer.Length; i++)
            {
                if (colossusLayer[i] == '\0') continue;
                if (ground[i] == '\0') ground[i] = colossusLayer[i];
                else if (air[i] == '\0') air[i] = colossusLayer[i];
                else throw new BuilderValidationException(
                    $"DSF1 cannot store all three layers at ({i % Width}, {i / Width}). Use a direct build.");
            }
        }

        // DSF1 originally stored Colossi on the ground layer. Keep existing
        // exports readable by older clients whenever that slot is available.
        // A ground unit sharing the coordinate needs both slots to survive.
        if (commander == Commander.Protoss
            && BuilderUnitCatalog.TryGetUnit(commander, "Colossus", out var colossus))
        {
            for (int i = 0; i < air.Length; i++)
            {
                if (air[i] != colossus.Symbol || ground[i] != '\0') continue;
                ground[i] = air[i];
                air[i] = '\0';
            }
        }

        StringBuilder output = new(160);
        output.Append(Prefix).Append(' ')
            .Append((int)commander).Append(' ')
            .Append(team).Append(' ');
        EncodeBoard(ground, output);
        output.Append('|');
        EncodeBoard(air, output);
        output.Append('|');
        foreach (var upgrade in BuilderValidation.ResolveUpgrades(commander, upgrades))
            output.Append(upgrade.Symbol);
        return output.ToString();
    }

    public static bool TryDecode(string? fen, out SpawnBuilderFenResult result)
    {
        if (string.IsNullOrWhiteSpace(fen))
        {
            result = null!;
            return false;
        }

        try
        {
            result = Decode(fen);
            return true;
        }
        catch (FormatException)
        {
            result = null!;
            return false;
        }
        catch (ArgumentOutOfRangeException)
        {
            result = null!;
            return false;
        }
        catch (OverflowException)
        {
            result = null!;
            return false;
        }
    }

    public static SpawnBuilderFenResult Decode(string fen)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fen);
        fen = fen.Trim();
        var parts = fen.AsSpan();
        var prefixEnd = parts.IndexOf(' ');
        if (prefixEnd < 0 || !parts[..prefixEnd].SequenceEqual(Prefix))
        {
            throw new FormatException("Unsupported builder FEN version.");
        }

        parts = parts[(prefixEnd + 1)..];
        var commanderValue = ReadInt(ref parts);
        var team = ReadInt(ref parts);
        var commander = (Commander)commanderValue;
        ValidateMetadata(commander, team);

        var layerSeparator = parts.IndexOf('|');
        if (layerSeparator < 0)
        {
            throw new FormatException("Builder FEN must contain ground and air layers.");
        }

        var upgradeSeparator = parts[(layerSeparator + 1)..].IndexOf('|');
        var airLayer = upgradeSeparator < 0
            ? parts[(layerSeparator + 1)..]
            : parts.Slice(layerSeparator + 1, upgradeSeparator);
        var upgradeLayer = upgradeSeparator < 0
            ? ReadOnlySpan<char>.Empty
            : parts[(layerSeparator + upgradeSeparator + 2)..];

        Dictionary<char, List<int>> positionsBySymbol = [];
        DecodeBoard(parts[..layerSeparator], commander, false, team, positionsBySymbol);
        DecodeBoard(airLayer, commander, true, team, positionsBySymbol);

        List<UnitDto> units = new(positionsBySymbol.Count);
        foreach (var definition in BuilderUnitCatalog.GetUnits(commander))
        {
            if (positionsBySymbol.TryGetValue(definition.Symbol, out var positions))
            {
                units.Add(new UnitDto
                {
                    Name = definition.Name,
                    Count = positions.Count / 2,
                    Positions = positions
                });
            }
        }

        List<UpgradeDto> upgrades = new(upgradeLayer.Length);
        HashSet<char> seen = [];
        foreach (var symbol in upgradeLayer)
        {
            if (!BuilderUnitCatalog.TryGetUpgrade(commander, symbol, out var definition)
                || (BuilderUnitCatalog.IsCommander(commander) && !seen.Add(symbol)))
            {
                throw new FormatException("Invalid upgrade symbol in builder FEN.");
            }
            upgrades.Add(new() { Name = definition.Name });
        }

        return new(commander, team, new SpawnDto { Units = units }, upgrades);
    }

    public static string Mirror(string fen)
    {
        var decoded = Decode(fen);
        var targetTeam = decoded.Team == 1 ? 2 : 1;
        foreach (var unit in decoded.Spawn.Units)
        {
            var positions = unit.Positions;
            if (positions is null)
            {
                continue;
            }

            for (var index = 0; index + 1 < positions.Count; index += 2)
            {
                if (!BuildGrid.TryGetCell(decoded.Team, new(positions[index], positions[index + 1]), out var cell)
                    || !BuildGrid.TryGetMapPosition(targetTeam, BuildGrid.Mirror(cell), out var target))
                    throw new FormatException("Unit is outside the Direct Strike build area.");
                positions[index] = target.X;
                positions[index + 1] = target.Y;
            }
        }

        return Encode(decoded.Commander, targetTeam, decoded.Spawn, decoded.Upgrades);
    }

    public static BuilderRequest Mirror(BuilderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var mirrored = Decode(Mirror(Encode(
            request.Commander,
            request.Team,
            request.Spawn,
            request.Upgrades)));
        return request with
        {
            Team = mirrored.Team,
            Spawn = mirrored.Spawn,
            Upgrades = mirrored.Upgrades,
            Mirror = false
        };
    }

    private static void EncodeBoard(ReadOnlySpan<char> board, StringBuilder output)
    {
        for (var y = Height - 1; y >= 0; y--)
        {
            var empty = 0;
            for (var x = 0; x < Width; x++)
            {
                var symbol = board[y * Width + x];
                if (symbol == '\0')
                {
                    empty++;
                    continue;
                }

                if (empty > 0)
                {
                    output.Append(empty);
                    empty = 0;
                }
                output.Append(symbol);
            }

            if (empty > 0)
            {
                output.Append(empty);
            }
            if (y > 0)
            {
                output.Append('/');
            }
        }
    }

    private static void DecodeBoard(
        ReadOnlySpan<char> encoded,
        Commander commander,
        bool isAir,
        int team,
        Dictionary<char, List<int>> positionsBySymbol)
    {
        var x = 0;
        var encodedRow = 0;
        for (var index = 0; index <= encoded.Length; index++)
        {
            var value = index < encoded.Length ? encoded[index] : '/';
            if (value == '/')
            {
                if (x != Width || encodedRow >= Height)
                {
                    throw new FormatException("Invalid builder FEN row width.");
                }
                x = 0;
                encodedRow++;
                continue;
            }

            if (char.IsAsciiDigit(value))
            {
                var count = value - '0';
                while (index + 1 < encoded.Length && char.IsAsciiDigit(encoded[index + 1]))
                {
                    count = checked(count * 10 + encoded[++index] - '0');
                }
                x += count;
                continue;
            }

            if (x >= Width || !BuilderUnitCatalog.TryGetUnit(commander, value, out var definition))
            {
                throw new FormatException("Invalid unit symbol in builder FEN.");
            }
            if (definition.IsAir != isAir && !definition.IsColossusLayer
                && !(commander == Commander.Protoss && definition.Name == "Colossus"))
            {
                throw new FormatException("Invalid unit layer in builder FEN.");
            }

            var normalized = new BuildCell(x++, Height - 1 - encodedRow);
            if (!BuildGrid.TryGetMapPosition(team, normalized, out var mapPoint))
            {
                throw new FormatException("Unit is outside the Direct Strike build area.");
            }
            if (!positionsBySymbol.TryGetValue(value, out var positions))
            {
                positions = [];
                positionsBySymbol[value] = positions;
            }
            positions.Add(mapPoint.X);
            positions.Add(mapPoint.Y);
        }

        if (encodedRow != Height)
        {
            throw new FormatException("Invalid builder FEN row count.");
        }
    }

    private static int ReadInt(ref ReadOnlySpan<char> remaining)
    {
        var separator = remaining.IndexOf(' ');
        if (separator <= 0 || !int.TryParse(remaining[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            throw new FormatException("Invalid builder FEN metadata.");
        }
        remaining = remaining[(separator + 1)..];
        return value;
    }

    private static void ValidateMetadata(Commander commander, int team)
    {
        if (!BuilderUnitCatalog.IsSupported(commander))
        {
            throw new ArgumentOutOfRangeException(nameof(commander), commander, "Commander is not supported by the builder.");
        }
        if (team is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(team), team, "Team must be 1 or 2.");
        }
    }

    public static bool TryGetCell(int team, int mapX, int mapY, out Cell cell)
    {
        bool valid = BuildGrid.TryGetCell(team, new(mapX, mapY), out var normalized);
        cell = new(normalized.X, normalized.Y);
        return valid;
    }

    public static bool TryGetMapPosition(int team, Cell cell, out int mapX, out int mapY)
    {
        bool valid = BuildGrid.TryGetMapPosition(team, new(cell.X, cell.Y), out var point);
        mapX = point.X;
        mapY = point.Y;
        return valid;
    }

    public static bool IsValidCell(int team, Cell cell) =>
        team is 1 or 2 && BuildGrid.IsValid(new(cell.X, cell.Y));
}
