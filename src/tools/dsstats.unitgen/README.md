# Maintaining the shared unit catalog

Normal .NET builds use the checked-in C# file. To regenerate it, run these
commands from the repository root with Python 3.10 or later.

```powershell
python src/tools/dsstats.unitgen/unitgen.py generate
python src/tools/dsstats.unitgen/unitgen.py check
python -m unittest discover -s src/tools/dsstats.unitgen
```

Edit the [reviewed JSON](../../common/dsstats.shared/Units/Data/) first.
Keep commander and unit IDs stable. Put current IDs in `units.json`, alternate
forms in `forms.json`, and historical aliases in `legacy-aliases.json`.
An alias target is a unit ID optionally followed by `/form-id`. Unqualified
names of multi-form units remain ambiguous unless they are exact form IDs
in replay data, such as `Thor`. Maintain the size and default palette entry
in `visuals.json`. Include a reason and a source revision for each form or
profile override. Missing stats are null. The generator rejects duplicate
keys, dangling aliases and conflicting targets within a commander.

## Read-only comparison

Only this step needs `mpyq` (tested with 0.2.5). Use local UTF-8 CSV files
with headers. The following read-only queries produce the profile and
observation columns. The latter can scan a large history. Commander values
can be numeric or enum names.

```sql
SELECT Commander, Name, Cost, Life, Shields, UnitType, MovementType
FROM DsUnits ORDER BY Commander, Name;

SELECT t.Race AS Commander, u.Name
FROM (
    SELECT DISTINCT p.Race, su.UnitId
    FROM ReplayPlayers p
    JOIN Spawns s ON p.ReplayPlayerId = s.ReplayPlayerId
    JOIN SpawnUnits su ON s.SpawnId = su.SpawnId
) t
JOIN Units u ON u.UnitId = t.UnitId
ORDER BY t.Race, u.Name;
```

Use a local scratch directory for cache paths, CSV files and output. For
example, set `$replay` and `$cache` to the replay file and Battle.net cache
root and run the following in PowerShell 7.

```powershell
python src/tools/dsstats.unitgen/unitgen.py compare --replay $replay --cache $cache `
    --profiles .tmp/unit-profiles.csv --observed .tmp/unit-observed.csv `
    --builders .tmp/unit-builders.csv --baseline .tmp/unit-baseline.csv `
    | Set-Content -Encoding utf8 .tmp/unit-audit.json
```

Only `--profiles` and an archive source are required. The optional builder
export uses `Commander,Name,Raw,Layer,Footprint` from `BuilderUnitCatalog.GetUnits`
with `Raw` taken from `ReplayName ?? Name`. The optional previous visual
export uses `Commander,Raw,Canonical,Size,Color,Movement,Display` with enum
names. Use `--mod $archive` in place of the replay and cache arguments for
one archive. Supply additional dependency archives with repeated
`--dependency` options in base-to-derived order. Replay mode follows the
cache handles in replay order and checks archive hashes.

Review `sources`, `dependencyIssues`, `unmatchedProfiles` and `duplicates`
first. The tool merges explicit unit fields, indexed attributes and planes,
follows parent IDs, reads enUS labels and lists mineral costs from placement
abilities separately. External standard data pointers are reported. This
comparison cannot infer all SC2 defaults, triggers, discounts or morph
charges. Missing fields are evidence gaps. Keep the approved profile until
a change is reviewed.

Each `entries` key includes commander and raw name. Inspect its observation
flag, status, profile, builder, visual and issues. Compare the next patch
with `--previous .tmp/unit-audit.json` and send output to a different file.
The `changes` object shows added, removed and changed definitions across
all loaded archives, including inherited changes. Recheck `reviewOverrides`
against these changes and remove obsolete exceptions. See the
[pilot decisions](../../../docs/unit-catalog-pilot.md).

After review, update the JSON including the manifest version, source hashes
and export revision. Regenerate, check and run the server, playback and client
checks in [UNIT-PLAN.md](../../../UNIT-PLAN.md). Ship the generated file and
its inputs together. Retain the previous revision in Git for rollback.
