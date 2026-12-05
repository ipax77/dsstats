# Sources and evidence

Research consolidated on 3 December 2026.

## Primary sources

- [Talv's invitation, 27 November 2026](https://github.com/sc2-arcade-watcher/issue-tracker/issues/6#issuecomment-7226806992):
  C# parser help, map-specific collection, author approval and the example lobby.
- [Current test API reference](https://test.sc2arcade.com/info/api#v2/description/introduction)
  and [OpenAPI JSON](https://test.sc2arcade.com/api/v2/openapi/v2.json): live contract,
  which has evolved beyond the original draft.
- [API v2 overview](https://tmp.talv.space/sc2arcade/api-v2/),
  [access](https://tmp.talv.space/sc2arcade/api-v2/contract/),
  [resources](https://tmp.talv.space/sc2arcade/api-v2/resources/),
  [consumers](https://tmp.talv.space/sc2arcade/api-v2/consumers/),
  [roadmap](https://tmp.talv.space/sc2arcade/api-v2/roadmap/),
  [technical roadmap](https://tmp.talv.space/sc2arcade/api-v2/roadmap/technical/),
  [open questions](https://tmp.talv.space/sc2arcade/api-v2/open/): historical draft
  links, not promises that every described route has shipped.

## Pinned format/reference implementation

Repository: `sc2-arcade-watcher/sc2-file-format-docs`.
Revision used for the format notes: `47a4ad3951e36a66ecd78c12b98e0fd24a61e49f`.

| Resource | Purpose |
| --- | --- |
| [s2gs.md](https://github.com/sc2-arcade-watcher/sc2-file-format-docs/blob/47a4ad3951e36a66ecd78c12b98e0fd24a61e49f/s2gs.md) | Summary interpretation, statistics, clocks, lobby attributes and open findings |
| [bsn-versioned.md](https://github.com/sc2-arcade-watcher/sc2-file-format-docs/blob/47a4ad3951e36a66ecd78c12b98e0fd24a61e49f/bsn-versioned.md) | Wire grammar, schema behavior, roots and container |
| [depot-cache.md](https://github.com/sc2-arcade-watcher/sc2-file-format-docs/blob/47a4ad3951e36a66ecd78c12b98e0fd24a61e49f/depot-cache.md) | Handles, URLs, hashing and local cache layout |
| [bsn_versioned.py](https://github.com/sc2-arcade-watcher/sc2-file-format-docs/blob/47a4ad3951e36a66ecd78c12b98e0fd24a61e49f/scripts/bsn_versioned.py) | Schema-driven decoder/encoder and self-tests |
| [s2gs_summary.py](https://github.com/sc2-arcade-watcher/sc2-file-format-docs/blob/47a4ad3951e36a66ecd78c12b98e0fd24a61e49f/scripts/s2gs_summary.py) | Semantic views, JSON output, score/build/graph interpretation |
| [bnet_cache.py](https://github.com/sc2-arcade-watcher/sc2-file-format-docs/blob/47a4ad3951e36a66ecd78c12b98e0fd24a61e49f/scripts/bnet_cache.py) | Cache/depot resolver |
| [bsn-versioned-schema-96921.json](https://github.com/sc2-arcade-watcher/sc2-file-format-docs/blob/47a4ad3951e36a66ecd78c12b98e0fd24a61e49f/data/bsn-versioned-schema-96921.json) | Machine-readable schema |

Reference code and schema are linked, not vendored or executed as part of this
scaffold. Review upstream licensing before copying them into a distributed package.

## Conversation and supplied documents

[Identify Talv's Request](chatgpt-conversation://6b112e35-107c-83ea-89c2-70c4a454a97e)
was read with all three available turns and both attached text files. Its assistant
responses are proposals and interpretations, not primary evidence.

The supplied 14 November 2026 pages (private design revision `fd3f37f`) are kept as
Markdown source snapshots:

- [Resources](sources/api-v2-resources-2026-11-14.md), originally `Pasted text (2).txt`.
- [Consumers](sources/api-v2-consumers-2026-11-14.md), originally `Pasted text.txt`.

The original plain-text layout is preserved after a provenance header; tables in
those snapshots may therefore be tab-separated. These documents can be read
offline even if the temporary draft site is unavailable.

## Corrections to the original chat

- Raw summary access is now demonstrated using API hash/region plus the depot.
- Real Direct Strike binaries are now present; fixture acquisition is no longer
  wholly blocked on Talv.
- Draft duration fields and G2-G5/event routes were not in the live contract we
  inspected. Treat them as draft design, not implementation instructions.
- Do not assume summary time means wall-clock seconds or that API player results
  are complete. Preserve missing data and raw values.
- .NET 10, MIT, NuGet distribution and proposed method names were never agreed
  with Talv. They must not be presented as his requirements.

Fixture discovery also used the existing local v2 experiment snapshot
`artifacts/sc2arcade-v2test/20261203T084319282Z-e3573ab0/snapshot.json`.
The sample manifest stores the public URLs and refreshed match responses, so that
ignored local artifact is not required to use the samples.
