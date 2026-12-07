# Scope and implementation plan

## Why this library

In his [27 November 2026 comment](https://github.com/sc2-arcade-watcher/issue-tracker/issues/6#issuecomment-7226806992),
Talv invited help with a C#/.NET library for parsing the S2GS data used by his new
backend. He described access to score-screen statistics and build orders. A
reusable parser can serve his backend and applications such as dsstats.

The original chat proposed a schema-driven decoder plus typed summary models.
That architecture, the name Sc2GameSummary, .NET 10, a NuGet package, and an MIT
license were proposals; Talv has not confirmed them here. The scaffold follows
this repository's .NET 10 convention. Package identity, licensing and release
policy remain undecided.

## Proposed boundaries

| Layer | Responsibility |
| --- | --- |
| Container reader | Recognize ZpmC, validate its header and inflate a bounded payload |
| BSN decoder | Load an explicit protocol schema and decode typed values, defaults and unknown fields |
| S2GS models | Interpret roots as map, players, results, definitions and statistic samples |
| Localization | Resolve S2ML references through a caller-supplied resolver |
| Optional tooling | Depot/cache adapter, diagnostic CLI and JSON export |

These can begin as namespaces in one assembly. Separate packages are not required
to establish the boundaries. Core parsing must work offline with no dsstats,
EF Core, ASP.NET, credentials or installed SC2 dependency.

## Work sequence

1. Review the pinned Python decoder and JSON schema. Decide on schema selection,
   unknown-field representation, bounds policy and error reporting.
2. Implement ZpmC and the schema-driven BSN decoder. Decode the full root sequence
   and compare with the Python reference before interpreting statistics.
3. Add typed models for map/version/variant, player identity, race, result and raw
   clock values. Keep all original player slots and raw enum/FourCC values.
4. Associate statistic definitions and samples by `(namespace, id)`. Preserve
   custom map statistics, unknown definitions and every time-series sample.
5. Add S2ML locale resolution, score-screen grouping, graphs and build orders.
6. Add a CLI and stable JSON comparison output, then decide the public API and
   packaging with Talv. Integrate with dsstats separately.

## Validation plan

- Compare structural decoding against the Python implementation at the source
  revision in [SOURCES.md](SOURCES.md), including exact end-of-input consumption.
- Validate semantic interpretation separately; reference agreement alone does
  not establish that a guessed unit or label is correct.
- Add observer/Null-choice, empty/computer-slot, unknown-field and missing-locale
  cases alongside real fixtures.
- Exercise truncated headers, invalid varints/tags, oversized counts, recursion
  limits and decompression limits. Report contextual parsing failures.
- Treat schema bounds separately from memory/resource limits: the Python
  reference is lenient about some schema bounds while the game client is stricter.
- Compare a Direct Strike summary with its matching replay and score screen
  before promising replay-equivalent analytics or commander identification.

Full replay reconstruction, API migration, rating calculations, database writes
and generic support for all Battle.net file formats are outside the initial
deliverable. A reusable BSN foundation may support other formats later.
