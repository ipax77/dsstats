# S2GS samples

Five real Direct Strike summaries were downloaded anonymously on 3 December
2026. Each `.s2gs` is stored under its complete lowercase SHA-256, unchanged from
Blizzard's depot. The adjacent `.match.json` is the response body from SC2 Arcade's
test G1 endpoint, not output from an S2GS parser.

| Label | Region / map | Map version | Variant index | Stored bytes | Inflated bytes |
| --- | --- | --- | --- | --- | --- |
| eu-talv-example | EU / 140436 | 2.82 | 0 | 27,107 | 193,046 |
| us-commanders | US / 208271 | 2.96 | 1 | 26,647 | 192,685 |
| eu-commanders | EU / 140436 | 2.82 | 1 | 26,822 | 192,926 |
| eu-pax-11256 | EU / 140436 | 2.82 | 0 | 26,774 | 192,941 |
| eu-pax-11257 | EU / 140436 | 2.82 | 0 | 26,909 | 193,012 |

The commander labels come from the saved v2 experiment's lobby variant names
(`3V3 Commanders`), not semantic decoding of these binaries. The first file is
Talv's linked example. Map IDs/versions and variant indices come from the saved
API responses.

## Provenance

[manifest.json](manifest.json) records each filename, SHA-256, size, region,
map/version/variant, lobby key, match end time, retrieval time, source API URL,
depot URL, discovery source and validation results. Its `metadataFile` points to
the corresponding complete API response.

The filenames are:

- [EU example](f832a479883421a26422d27535e4ee726bbefd04315f43f47af34038336cff85.s2gs)
- [US commanders](6ab32c79c67c3450b3e0652387c2b1956bfb9b074b0a976900bcd37e0fad2b50.s2gs)
- [EU commanders](787155199d95d1e9434d1e15b160a32cd35d16049dd8d5f05ef8df67d3690803.s2gs)

These are game-data fixtures with public player identifiers, not synthetic data
or project-authored content. The project scaffold's future license does not
establish a license for these third-party bytes. Keep their provenance when moving
them to a separate repository or packaging fixtures.

## What was validated

For all five files:

- SHA-256 equals the API match hash, manifest hash and filename stem.
- Stored size equals the manifest size.
- ZpmC magic and container version zero are present.
- Zlib decompression completes and verifies its checksum.
- Inflated size equals the 64-bit size in the header.
- No trailing compressed bytes or unconsumed input remain.

**No semantic decoding has been performed.** These are inputs for future parser
tests, not golden expected summaries. S2ML localization dependencies are not
included. Matching replay files are included for the two PAX samples below.

## Paired PAX replays

| Replay | S2GS | API lobby |
| --- | --- | --- |
| `Direct Strike (11256).SC2Replay` | [25639752…](25639752cdd284290d9178e4ea1cc5f037c8356c1f24a407140780ce01e35cbd.s2gs) | `2/1786081564/11854694` |
| `Direct Strike (11257).SC2Replay` | [3f768a2e…](3f768a2ed1074eee803a8f36c27af55e207d3884bf9d4e20871f0f592a8660e3.s2gs) | `2/1786081564/11856117` |

Both games include PAX (`2-S2-1-226401`) on 1 December 2026. Replay decoding
confirmed that all six player handles and team assignments match the saved API
records, with one candidate per replay in that snapshot. API end times follow
the replay timestamps by approximately 32 and 73 seconds respectively; timestamp
equality was not used as a pairing requirement. S2GS semantic comparison remains
to be implemented.

The manifest's `replay` objects record the relative replay filenames, SHA-256,
sizes, timestamps and pairing evidence. Both replay copies also pass their
recorded SHA-256 checks.

To repeat the integrity checks offline, run this Python 3 snippet from the
repository root (in a Python interpreter or saved temporary script):

```python
import hashlib
import json
import struct
import zlib
from pathlib import Path

root = Path("src/tools/Sc2GameSummary/samples")
manifest = json.loads((root / "manifest.json").read_text(encoding="utf-8"))
for sample in manifest["samples"]:
    path = root / sample["file"]
    data = path.read_bytes()
    assert hashlib.sha256(data).hexdigest() == sample["sha256"] == path.stem
    assert len(data) == sample["bytes"]
    metadata = json.loads((root / sample["metadataFile"]).read_text(encoding="utf-8"))
    assert metadata["match"]["hash"] == sample["sha256"]
    magic, version, expected = struct.unpack("<4sIQ", data[:16])
    assert magic == b"ZpmC" and version == 0
    assert expected < 16 * 1024 * 1024  # Local fixture validation limit.
    decoder = zlib.decompressobj()
    payload = decoder.decompress(data[16:], expected + 1)
    assert len(payload) == expected and decoder.eof
    assert not decoder.unused_data and not decoder.unconsumed_tail
    print(sample["label"], "OK", len(data), len(payload))
```

Run without Python's `-O` flag so assertions remain enabled. This check is a
fixture integrity aid, not the future .NET parser's input-validation design.
