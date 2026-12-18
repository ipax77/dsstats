# Unit research in Upgrade Impact

The two dropdowns represent separate armies. A purchase applies to all of its listed units, for both attack directions. Combat Shield starts enabled for Terran and Raynor Marines. Other purchases start disabled. Reset restores the two displayed rosters. Preferences use the commander and purchase ID in browser storage, with a second profile for the defending army in a mirror. Swapping a mirror exchanges those profiles.

The [rules](../common/dsstats.shared/UpgradeImpact/research-v1.json) apply to the existing full-health, single-target volley model. The [roster query](../server/dsstats.dbServices/Builds/BuildsService.UpgradeImpact.cs) supplies the linked upgrade names. A purchase appears once when its commander has the link and all affected units, weapons and specified base values match. The base checks help avoid counting a bonus twice. Each change starts from the original roster.

## Coverage review

Reviewed the local development database and Direct Strike package `2cf9848cb9d2d99f6429b759a5449052705769555927fda7c78bd35b7c58ad03` on 18 December 2026. This is the October package identified in the [breakpoint review](upgrade-breakpoints-review.md). The check used UnitData, UpgradeData, WeaponData, EffectData, BehaviorData and AbilData. The package contains overrides and inherits other game data. Standard upgrades also use [StandardUnitDetails](../server/dsstats.migrations.mysql/Migrations/20261211000000_StandardUnitDetails.Data.cs). No live combat trial was performed.

Of 596 database upgrade rows, 320 had unit links. All 276 unlinked rows duplicated a linked commander, name and description. The 21 selectable rosters produced 46 purchase rules. Linked rows count unit associations, so the two Terran Infernal Pre-Igniter rows produce one toggle.

| Roster | Linked rows | Toggles | Coverage and exceptions |
| --- | ---: | ---: | --- |
| Protoss | 9 | 0 | Speed, range, movement and ability unlocks do not change direct volley counts. |
| Terran | 20 | 2 | Combat Shield and Infernal Pre-Igniter. Lock On is a separate ability. |
| Zerg | 15 | 1 | Chitinous Plating. Adrenal Glands changes attack speed. |
| Abathur | 14 | 4 | Roach armor and Light damage, Locust air targeting and Mutalisk Armored damage. Bounces are secondary hits. |
| Alarak | 16 | 4 | Supplicant shields and shield armor, Vanguard mortars and Wrathwalker air targeting. Sacrifice stacks require combat history. |
| Artanis | 14 | 1 | Dragoon life. Recharge and temporary barriers are excluded. |
| Dehaka | 17 | 3 | Ravasaur, Primal Igniter and Primal Mutalisk damage. Movement conditions and auras are excluded. |
| Fenix | 18 | 1 | Purifier Armaments affects all three suits. Champion abilities and summoned attacks depend on other units or casts. |
| Horner | 16 | 1 | Overcharged Reactor exposes Mini Yamato as a separate weapon. Analyze Weakness requires a lock. |
| Karax | 11 | 1 | Fire Beam adds 5 to the direct hit in UpgradeData. Ground burn is excluded. |
| Kerrigan | 18 | 5 | Four life upgrades and Torrasque armor. Shredding Claws requires a timed debuff. |
| Mengsk | 14 | 2 | Neosteel affects three structures. Scatter Veil grants 100 shields. Nearby armor auras are excluded. |
| Nova | 16 | 1 | Hellbat Ranger only. Magrail Munitions has its own cooldown. |
| Raynor | 13 | 3 | Combat Shield, Firebat life and armor, and siege armor. Advanced Siege Tech assumes a sieged target and restricts the tank to its siege weapon. |
| Stetmann | 20 | 2 | Chitanium Plating and base Erudition Missiles. Egonergy expenditure needs a resource model. |
| Stukov | 13 | 4 | Bunker armor, Banshee life, Acidic Enzymes and Viral Contamination. Delayed plague damage is excluded. |
| Swann | 14 | 5 | Two Hellbat upgrades, both drill levels and Maelstrom Rounds. The roster has no separate Hellion. |
| Tychus | 36 | 3 | Turret Frame, Cannonball damage and Blaze damage cap. Proximity, repeated attacks and other temporary effects are excluded. |
| Vorazun | 13 | 0 | The available shield effects are temporary or require activating an ability. |
| Zagara | 13 | 3 | Swarmling life, Splitterling primary damage and Zagara life. Spawned units and splash are excluded. |
| Zeratul | 0 | 0 | No purchase links in this snapshot. Artifact tiers need a verified mapping before inclusion. |

## Evidence and limits

- **Infernal Pre-Igniter.** Terran uses +5 and +12 against Light. Swann uses +10. For Nova the database tooltip says +12, but `HellbatRangerInfernalPreIgniter` adds 15 to the existing Light total of 45. The result is 60 before weapon levels.
- **Direct hits.** `CrucioShockCannonSwitchRaynor` applies Maelstrom Rounds as a separate 40 damage event before the normal shot. Each passes through armor. `InfestedLiberatorStarlightSet` adds a 7 damage event with no armor deduction. Neither effect changes splash in the calculator.
- **Weapon profiles.** Slicing Glave uses the catalog's air damage of 28 plus 2 per level in place of the stored 21 plus 1. The laser drill uses the roster's displayed beam unit (four ticks), with +10 then +20 from the catalog, and bypasses armor. The database tooltips list those increases in reverse order. Time to fire is outside the model.
- **Defenses.** Adaptive Plating starts on the hit after life drops below half. Percentage reduction and Blaze's cap apply to damage after armor. The turret upgrade uses the catalog's +112.5 life and +14 damage. Exact game rounding and hit timing still need live confirmation.
- **Existing data gaps.** The roster's Vanguard uses nine 8 damage hits. The catalog has an 8 damage display effect (+7) and a 16 damage attack (+14) with double armor deduction. The toggle follows the displayed hit convention. Volatile Infested uses the existing structure totals even though the game has a separate structure effect. Mecha Hydralisk life is 850 in the database and 80 in the package. This review leaves those underlying profiles unchanged.
- **Follow-up effects.** Temporary Raven effects need their own rules for source, duration and stacking. The Theia Raven catalog entry adds 3 per stack to Melee and Ranged while locked. The local standard Anti-Armor Missile description lacks the magnitude. Neither is assumed in the permanent research dropdowns.

## Updating the rules

Keep the ID stable when changing a default or description. Use a new ID when the purchase changes meaning. Check every linked form against its unmodified profile. Damage in a database attribute row already includes base damage. In JSON, `Damage` applies to every target, while `BonusDamage` and `Multiplier` apply on an `Against` match. `BaseBonus` guards the unmodified attribute total. `ExtraHit` represents a separate damage event. Add a regression test for new mechanics, then check the list, both comparison directions, matrix, filters, reset and mirror swap.
