# Open questions

No additional information is needed to preserve this research or start a decoder.
The following items matter before committing to a public library contract or
production integration.

## With Talv

- Confirm whether the desired contribution is a reusable BSN decoder plus S2GS
  interpretation, or a narrower library. Identify any existing C# components.
- Confirm supported .NET versions, package ownership, naming and license.
- Request representative melee, co-op, observer and older-build fixtures, with
  expected output and relevant S2ML files. Our five fixtures are Direct Strike.
- Clarify current Direct Strike collection enablement/author approval, archive
  access, raw-file retention and any planned mirror. Raw downloads by hash are
  already verified, so the original binary-access blocker is resolved.

## Engineering decisions

- How schemas are selected and distributed; avoid assuming the current build's
  numeric type identifiers are permanent.
- How strict schema bounds interact with compatibility and resource limits.
- How to preserve unknown fields/enums and unresolved string references.
- Which clock units Direct Strike actually records, and how its commander and
  custom-statistic fields map to dsstats concepts.
- Whether encoding/roundtripping is required or only decoding. Encoding is useful
  for validation but was not established as part of Talv's request.

## Fixture coverage still missing

The checked-in files establish container/depot behavior in US and EU and cover
different Direct Strike variants/versions. They do not establish observer,
localization, melee/co-op, historical-version or corruption behavior. No decoded
golden files are included yet. Two matching PAX SC2Replay files are now included;
their six-player rosters and teams were checked against the API records.
