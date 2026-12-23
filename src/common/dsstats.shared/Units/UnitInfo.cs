namespace dsstats.shared.Units;

public sealed record UnitBuildInfo(string Name, UnitSize Size, UnitType Type, int Cost, int Life);
public sealed record UnitMapKey(string UnitName, Commander Commander);