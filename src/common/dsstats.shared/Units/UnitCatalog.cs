using System.Collections.Frozen;

namespace dsstats.shared.Units;

public enum ChartUnitSize { Default, VerySmall, Small, Normal, Big, Hero, VeryBig }

public readonly record struct CatalogKey(Commander Commander, string UnitId, string FormId = "");

public readonly record struct UnitStats(int? Cost, int? Life, int? Shields, int? Attributes);

public readonly record struct ResolvedUnitRepresentation(
    CatalogKey Key,
    string CanonicalName,
    string ProfileName,
    string Form,
    ChartUnitSize ChartSize,
    WeaponTarget MovementType,
    string Color,
    bool Ambiguous,
    int? Cost,
    int? Life,
    int? Shields,
    DsUnitType? Attributes)
{
    public bool IsKnown => !string.IsNullOrEmpty(Key.UnitId);
    public string DisplayName => CanonicalName;
    public string FormLabel => string.IsNullOrEmpty(Form) ? DisplayName : $"{DisplayName} {Form}";
    public string GroupId => IsKnown ? Key.UnitId : "raw:" + CanonicalName;
    public double Radius => ChartSize == ChartUnitSize.Default ? 12
        : BaseRadius + (MovementType.HasFlag(WeaponTarget.Air) ? 2 : 0);

    private int BaseRadius => ChartSize switch
    {
        ChartUnitSize.VerySmall => 3,
        ChartUnitSize.Small => 6,
        ChartUnitSize.Normal => 10,
        ChartUnitSize.Big => 15,
        ChartUnitSize.Hero => 20,
        ChartUnitSize.VeryBig => 25,
        _ => throw new ArgumentOutOfRangeException()
    };

    // Compatibility for callers using the original size and movement enums.
    public UnitSize Size => ChartSize switch
    {
        ChartUnitSize.VerySmall => UnitSize.VerySmall,
        ChartUnitSize.Small => UnitSize.Small,
        ChartUnitSize.Normal => UnitSize.Normal,
        ChartUnitSize.Big => UnitSize.Big,
        ChartUnitSize.Hero => UnitSize.Hero,
        ChartUnitSize.VeryBig => UnitSize.VeryBig,
        _ => UnitSize.None
    };

    public UnitType Type => MovementType switch
    {
        WeaponTarget.Air => UnitType.Air,
        WeaponTarget.Ground => UnitType.Ground,
        WeaponTarget.Air | WeaponTarget.Ground => UnitType.AirAndGround,
        _ => UnitType.None
    };
}

public static partial class UnitCatalog
{
    private static readonly FrozenDictionary<CatalogKey, ResolvedUnitRepresentation> ByKey;
    private static readonly FrozenDictionary<(Commander, string), ResolvedUnitRepresentation> ByName;

    static UnitCatalog()
    {
        var index = new Index();
        Populate(index);
        ByKey = index.Keys.ToFrozenDictionary();
        ByName = index.Names.ToFrozenDictionary();
    }

    public static IEnumerable<ResolvedUnitRepresentation> Units => ByKey.Values;
    public static bool TryGet(CatalogKey key, out ResolvedUnitRepresentation unit) =>
        ByKey.TryGetValue(key, out unit);

    public static ResolvedUnitRepresentation Resolve(string rawName, Commander commander) =>
        ByName.TryGetValue((commander, rawName), out var unit) ? unit :
        new(new(commander, ""), rawName, rawName, "", ChartUnitSize.Default, WeaponTarget.None,
            "#EC7063", false, null, null, null, null);

    private sealed class Index
    {
        public readonly Dictionary<CatalogKey, ResolvedUnitRepresentation> Keys = [];
        public readonly Dictionary<(Commander, string), ResolvedUnitRepresentation> Names = [];

        public void Add(Commander commander, string id, string name, string profile,
            ChartUnitSize size, UnitColor color, WeaponTarget movement, UnitStats stats,
            string[] names, bool hasForms)
        {
            Register(new(new(commander, id), name, profile, "", size, movement, GetUnitColor(color),
                hasForms, stats.Cost, stats.Life, stats.Shields, (DsUnitType?)stats.Attributes), names);
        }

        public void AddForm(Commander commander, string id, string formId, string label,
            WeaponTarget movement, UnitColor color, string[] names)
        {
            var parent = Keys[new(commander, id)];
            Register(parent with
            {
                Key = new(commander, id, formId),
                Form = label,
                MovementType = movement,
                Color = GetUnitColor(color),
                Ambiguous = false
            }, names);
        }

        private void Register(ResolvedUnitRepresentation unit, string[] names)
        {
            Keys.Add(unit.Key, unit);
            foreach (var name in names)
                Names.Add((unit.Key.Commander, name), unit);
        }
    }

    public static string GetUnitColor(UnitColor unitColor) =>
        unitColor switch
        {
            UnitColor.Color1  => "#C0392B",
            UnitColor.Color2  => "#9B59B6",
            UnitColor.Color3  => "#2980B9",
            UnitColor.Color4  => "#1ABC9C",
            UnitColor.Color5  => "#F1C40F",
            UnitColor.Color6  => "#D35400",
            UnitColor.Color7  => "#ECF0F1",
            UnitColor.Color8  => "#38b1ba",
            UnitColor.Color9  => "#943126",
            UnitColor.Color10 => "#5B2C6F",
            UnitColor.Color11 => "#21618C",
            UnitColor.Color12 => "#0E6655",
            UnitColor.Color13 => "#9C640C",
            UnitColor.Color14 => "#797D7F",
            UnitColor.Color15 => "#515A5A",
            _                 => "#F9EBEA"
        };
}
