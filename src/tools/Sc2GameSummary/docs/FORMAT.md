# Format notes

These are implementation notes derived from Talv's published research, not a
complete specification or locally verified semantic decoder. Follow the pinned
[BSN](https://github.com/sc2-arcade-watcher/sc2-file-format-docs/blob/47a4ad3951e36a66ecd78c12b98e0fd24a61e49f/bsn-versioned.md),
[S2GS](https://github.com/sc2-arcade-watcher/sc2-file-format-docs/blob/47a4ad3951e36a66ecd78c12b98e0fd24a61e49f/s2gs.md)
and [depot](https://github.com/sc2-arcade-watcher/sc2-file-format-docs/blob/47a4ad3951e36a66ecd78c12b98e0fd24a61e49f/depot-cache.md)
documents for details and the author's confidence labels.

## Container and identity

An S2GS is a finished-game summary, not an SC2Replay. The depot identity is the
SHA-256 of the entire stored file, including its compression wrapper.

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 4 bytes | ASCII `ZpmC` |
| 4 | 4 bytes | Little-endian version, currently zero |
| 8 | 8 bytes | Little-endian uncompressed payload size |
| 16 | Remaining bytes | Zlib stream containing sequential BSN roots |

Verify the hash over compressed bytes. Bound decompression before allocating
from an untrusted size, then check the actual inflated size against the header.

A depot handle contains a four-byte usage, four-byte region and 32-byte SHA-256.
The region encoded by a referenced handle should guide its download; do not
assume every localization file is hosted in the match's region.

## Schema-driven decoding

BSN Versioned uses tagged values and signed-magnitude variable-length integers.
It differs from replay bit-packed formats. Counts and lengths use unsigned
contexts; field tags, integer types, defaults and choices need schema knowledge.
FourCC and floating-point payloads use big-endian byte order, unlike the ZpmC header.

**A Null choice consumes no payload bytes.** A generic walk that expects a value
after every choice can desynchronize on observers. Preserve slot positions,
including empty, computer and observer slots. Unknown struct fields, absent
fields/defaults and ascending field tags also need explicit handling.

In the pinned Battlenet_Client schema, the documented root sequence is:

| Order | Type | Documented identifier |
| --- | --- | --- |
| 0 | `S2Game::Summary::Data` | 3508 |
| 1 | `Result::DefinitionListContainer` | 3297 |
| 2 | `Result::PlayerListContainer` | 3326 |
| 3 onward | `Result::InstanceListContainer` | 3324, repeated |

Resolve identifiers through the actual schema/catalog. The upstream S2GS document
also uses a different numeric identifier for Summary::Data in a later section;
do not treat numbers from separate schema representations as interchangeable.
Use the reference loader and type names to establish the mapping.

## Statistics and localization

Definitions describe the score-screen catalog, hierarchy and labels. Instances
carry samples, associated by namespace and statistic ID. Values are indexed by
the original player slot. A sample includes value, optional maximum/pair, and
time; keep raw fields alongside any interpreted values.

Labels reference `(fileIndex, id)` in an S2ML XML string table. The working set
contains per-locale file-handle tables; zero handles and missing locales must not
shift indices. Some labels require game-data tags rather than S2ML alone.

Upstream research reports build-order timestamps in 1/4096 units and a packed
pair for supply cap and ordering. The observed list cap is 64 entries per player.
Arcade build orders and custom statistics are not guaranteed to match melee.

## Timing and identity pitfalls

- `m_simulationTime` is a game clock, not a universally valid wall-clock duration.
  Map data, speed scaling and custom score timers affect its meaning. Preserve
  raw units; do not automatically label it real seconds for Direct Strike.
- A summary's game-server instance handle is different from the public lobby
  advert key. Do not equate the two or reconstruct a lobby solely by timestamps.
- Map/version/variant and lobby attributes can be present without map archive
  handles. S2ML and visual references do not imply an embedded map or replay.
- Do not infer Direct Strike commander selections from co-op commander fields
  until the map's own data has been inspected.

Local validation in this folder covers hashes and compression integrity only.
Root decoding, statistic interpretation and localization remain future work.
