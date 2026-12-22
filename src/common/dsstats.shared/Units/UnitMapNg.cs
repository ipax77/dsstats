namespace dsstats.shared.Units;

// Compatibility surface for existing consumers.
public static class UnitMapNg
{
    public static string GetUnitColor(UnitColor color) => UnitCatalog.GetUnitColor(color);

    public static ResolvedUnitRepresentation Resolve(string unitName, Commander commander) =>
        UnitCatalog.Resolve(unitName, commander);

    public static (double radius, string color) GetColorAndRadius(string unitName, Commander commander)
    {
        var unit = Resolve(unitName, commander);
        return (unit.Radius, unit.Color);
    }
}
