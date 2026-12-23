# Commander weapon audit, 23 December 2026

The [comparison](commander-weapon-audit.tsv) lists each weapon, its game source, the reviewed values and the action in the [MySQL migration](../server/dsstats.migrations.mysql/Migrations/20261223010000_CommanderWeaponCorrections.cs). The [frozen changes](../server/dsstats.migrations.mysql/Migrations/20261223010000_CommanderWeaponCorrections.Data.cs) include the previous values.

The development snapshot has 238 unit profiles, 243 weapons and 87 attribute bonuses. The migration changes 82 existing profiles, including 11 with changes only to their bonuses. It adds 14 weapons and brings the totals to 257 weapons and 91 bonuses.

| Commander | Unit profiles | Original weapons | Corrected | Added |
|---|---:|---:|---:|---:|
| Abathur | 15 | 16 | 6 | 0 |
| Alarak | 11 | 11 | 4 | 0 |
| Artanis | 10 | 10 | 6 | 0 |
| Dehaka | 17 | 18 | 3 | 0 |
| Fenix | 20 | 23 | 9 | 0 |
| Horner | 12 | 13 | 6 | 1 |
| Karax | 10 | 8 | 2 | 0 |
| Kerrigan | 12 | 12 | 5 | 0 |
| Mengsk | 19 | 19 | 6 | 3 |
| Nova | 14 | 17 | 6 | 0 |
| Raynor | 15 | 18 | 4 | 0 |
| Stetmann | 16 | 16 | 6 | 0 |
| Stukov | 13 | 15 | 6 | 0 |
| Swann | 11 | 14 | 4 | 0 |
| Tychus | 11 | 10 | 2 | 0 |
| Vorazun | 9 | 9 | 2 | 0 |
| Zagara | 14 | 14 | 5 | 0 |
| Zeratul | 9 | 0 | 0 | 10 |
| **Total** | **238** | **243** | **82** | **14** |

## How to read the comparison

The [manifest](../common/dsstats.shared/Units/Data/manifest.json) identifies the replay dependencies. The review used SC2 5.0.17.98745, balance package `3ec7e730b73b` and Direct Strike `2cf9848cb9d2`. Resolve inherited catalog entries before applying overrides. Trace the unit's weapon array, alternate forms and enabled behaviors to WeaponData, then check DisplayEffect against the missile, persistent, switch or damage effect in EffectData. The game source column gives a weapon ID unless prefixed with a different catalog. Unit and weapon names are dsstats labels. Both Nova Railgun Turret profiles are included.

- Damage is per hit against one primary target. Attribute totals include base damage and its increase per weapon level. For example, Slayer deals 13 + 1 per level, plus 5 + 1 against Armored. The Armored row therefore stores 18 and 2. Blink's next-shot bonus is conditional.
- Check both normal and Starlight upgrades. The map scripts grant hidden upgrades with the corresponding weapon level. Commander modifications matter too. Queen modifications add one to Acid Spines range and two against Armored to Talons. Kerrigan's Brood Lord uses 9.5 range. Raynor and Swann use the Raynor branch of the siege cannon switch.
- Intervals are base game periods divided by 1.4 and rounded to two decimals. Melee profiles conventionally use zero for contact range. Attack ranges for carriers describe launch reach. The displayed four-tick drill and phase-one Clolarion beam retain their existing conventions. One-shot attacks use a single activation. Their periods cannot predict sustained damage.
- For Vanguard the displayed eight hits of 8 correspond to four projectiles of 16 with double armor deduction. Stukov's Volatile Infested uses the separate 80 + 8 structure effect. Its 40 damage area effect filters out structures. The siege tank launches that unit at ground targets.
- Mengsk's Hailstorm Trooper uses a ground SMG and a separate anti-air launcher. The Supply Bunker profile represents the default six troopers firing at the aggregate interval. Inferno Volley describes the sieged Blackhammer. Royal Guard veterancy is a percentage modifier and is excluded from weapon research scaling.
- Zeratul weapon increments follow `ZeratulWeapons`. His worker uses `HonorGuardPlace`, whose damage lacks an entry in that line. Enforcer's air missile resolves through `ZeratulImmortalShadowCannonImpactSet`. Artifact effects and additional splash are excluded.
- Horner's Widow Mine uses the auto-cast ability's 40 game-second cooldown and range 5. The shield-only bonus appears in the label because the attribute enum cannot represent shields. Precision Strike uses the cast range and cooldown. Both damage branches specify 175 with no weapon upgrade or structure bonus. The legacy ability description still disagrees. D9 Charge requires a ground structure. Special attacks with unsupported conditions remain excluded from direct-hit calculations.

## Scope and verification

The audit covers the existing Commander roster. It leaves 22 profiles without a direct weapon, including detectors, healers, casters and hosts whose spawned units have separate profiles. It excludes helper weapons, optional proc damage, other ability text, cosmetics, and timing changes from research or temporary buffs. Catalog values have not been verified in live combat.

The migration matches Commander, unit, weapon and the previous stats. It skips ambiguous unit names. Seed keys are independent of imported IDs. Rollback restores matching values and removes unchanged seeded rows. Recreated bonus rows may have different IDs. A pre-existing profile identical to the new values cannot be distinguished from an updated one during rollback.

The full development weapon snapshot was checked in a temporary MySQL database, including a second application and rollback. The [regression tests](../tests/dsstats.tests/CommanderWeaponMigration.Tests.cs) exercise a partial catalog, existing edits and cross-Commander isolation. Apply the migration together with the updated Slicing Glave research rule and Horner versus Nova balance snapshot.

## Follow-up unit stats

The [base stat audit](unit-base-stat-audit.tsv) records 85 field changes across 45 Commander and 16 standard profiles. The [next MySQL migration](../server/dsstats.migrations.mysql/Migrations/20261223020000_UnitBaseStatCorrections.cs) checks the previous value of each field independently. It skips duplicate profiles. Rollback reverses fields that still match the audited new values, including any identical values that predated the migration.

Apply both migrations with the updated catalog and calculator data. The Horner versus Nova snapshot includes both Missile Turret armor changes and Nova's corrected turret life. Mengsk's Neosteel research expects one base armor on the Missile Turret. Regeneration rates and alternate-form reviews are outside this migration.
