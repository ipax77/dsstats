# API v2 and raw summary access

## Verified on 3 December 2026

Raw summary acquisition works through two services:

```text
SC2 Arcade API v2 lobby/match -> match.hash and regionId
                            -> Blizzard regional depot/{hash}.s2gs
                            -> offline S2GS parser
```

The [test API](https://test.sc2arcade.com/api/v2/lobbies/2/1786081564/11435100/match)
returned Talv's example lobby with state `match`, region 2 and hash
`f832a479883421a26422d27535e4ee726bbefd04315f43f47af34038336cff85`.
The corresponding [EU depot file](http://eu-s2-depot.classic.blizzard.com/f832a479883421a26422d27535e4ee726bbefd04315f43f47af34038336cff85.s2gs)
returned HTTP 200, 27,107 bytes, a ZpmC header and the exact expected SHA-256.
Both requests were anonymous. Two additional US/EU Direct Strike samples have
since been downloaded into [samples](../samples/README.md).

No dedicated raw-S2GS route appeared in the inspected
[v2 OpenAPI document](https://test.sc2arcade.com/api/v2/openapi/v2.json).
The verified bytes came from Blizzard's depot. These observations establish a
working acquisition path for these matches, not a coverage or retention guarantee.

## Depot locations

Talv's [resolver documentation](https://github.com/sc2-arcade-watcher/sc2-file-format-docs/blob/47a4ad3951e36a66ecd78c12b98e0fd24a61e49f/depot-cache.md#11-depot-endpoints-for-tools)
lists these tool endpoints:

| Region | API regionId | Base URL |
| --- | --- | --- |
| US | 1 | `http://us-s2-depot.classic.blizzard.com` |
| EU | 2 | `http://eu-s2-depot.classic.blizzard.com` |
| KR | 3 | `http://kr-s2-depot.classic.blizzard.com` |
| CN | 5 | `http://cn-s2-depot.necdn.leihuo.netease.com` |

Append `/{lowercase-sha256}.s2gs`. Only US and EU were exercised here. Hash
validation is essential, including when files are cached. S2ML handles found
inside a decoded summary can be resolved similarly with the `s2ml` usage.

## The older draft is not the deployed contract

The conversation's 14 November draft described G1-G5: lobby match, match by hash,
map matches, profile matches and incremental synchronization. It also proposed
`durationSeconds` and the `lobby.match` event feed. Its consumer table identified
dsstats as a keyed consumer using L5/L7 and matches, subject to map-author approval.

The live OpenAPI inspected on 3 December listed G1 and a Match model with
`hash`, `regionId`, map/version, variant, type, end time, players, lobby attribution,
observation time and source. It did not list G2-G5 or the draft event routes, and
the Match model did not include `durationSeconds`. A player's result can be absent
when that player's own history has not been read. The example response has such
missing results. Do not carry the earlier chat's stronger API claims into code.

The current model defines match identity within a region. Use `(regionId, hash)`
for API records, while identical file content can be cached by hash.

## Scope and operational questions

Talv's November comment says richer map-specific collection needs operator
enablement and the map author's approval. The older collector/deployment status
in that comment is historical; the successful G1 calls now prove some matches
are available. They do not prove continuous collection of every Direct Strike
game or access to an entire historical archive.

Open items: collection coverage, depot expiration, long-term mirroring,
production/test parity, available synchronization routes, and applicable keyed
or partner terms. A missing file should be an acquisition error, separate from a
binary parse failure.
