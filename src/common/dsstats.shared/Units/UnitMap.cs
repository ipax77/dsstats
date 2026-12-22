namespace dsstats.shared.Units;

public static class UnitMap
{
    public static string GetNormalizedUnitName(string name, Commander commander) =>
        UnitCatalog.Resolve(name, commander).CanonicalName;

    public static UnitInfo GetUnitInfo(string name, Commander commander)
    {
        var unit = UnitCatalog.Resolve(name, commander);
        return new(unit.DisplayName, unit.Size, unit.Type);
    }

    public static bool IsKnownName(string name) =>
        UnitCatalog.Units.Any(unit => unit.CanonicalName == name);
}

public sealed record UnitInfo(string Name, UnitSize Size, UnitType Type);
