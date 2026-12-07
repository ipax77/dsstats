# Sc2GameSummary

Starting point for a standalone C#/.NET library that reads StarCraft II Battle.net
game summaries (`.s2gs`). Created on 3 December 2026 from the Talv discussion,
published format research, and live API/depot checks.

**Status: documentation, buildable .NET 10 project scaffold, and five real binary
samples. No parser or public API has been implemented.** The project has no package
dependencies and is not yet packable or included in the server solution.

## Start here

- [Scope and implementation plan](docs/SCOPE.md): proposed boundaries and priorities.
- [Binary format notes](docs/FORMAT.md): container, decoder, statistics and pitfalls.
- [API and raw file access](docs/API_ACCESS.md): verified acquisition path and draft differences.
- [Open questions](docs/OPEN_QUESTIONS.md): decisions and evidence still needed.
- [Sources](docs/SOURCES.md): primary references and preserved conversation attachments.
- [Samples](samples/README.md): five Direct Strike summaries, two paired replays,
  provenance and validation.

Build the scaffold from the repository root:

```powershell
dotnet build src/tools/Sc2GameSummary/Sc2GameSummary.csproj
```

The parser should eventually accept bytes or a stream and return game-summary
data. Network fetching, API authentication, database ingestion and dsstats ratings
belong outside its core. The existing `../sc2arcade.v2test` tool investigates API
ingestion independently.

The linked ChatGPT discussion is research context, not an agreed specification.
These notes distinguish Talv's statements, upstream findings, local observations,
and our proposed design. See the dated evidence before relying on an API detail.
