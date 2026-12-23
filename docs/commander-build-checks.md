# Commander builds to check in SC2

Use the Windows MAUI DS Build page and the Direct Strike Tutorial map.
Start at 2560×1440 with Grid hotkeys. Center the workers in positions 1 and 4
and bind them to 1 and 2. Start with a clean board and fresh research.
Copy one whole DSF1 line, validate it and build on side 1. Switch to SC2
during the countdown. Repeat on side 2 with the same string to test mirroring.
Only use Clear or Reset when you intend to erase the current Tutorial setup.

Begin with Artanis to check the main picker, then Stetmann and Mengsk for the
upper picker. Horner checks both Viking forms and the Drone Hangar morph.
Fenix and Dehaka check the X submenu. Dehaka needs an available skill point.
Check the listed results on the board and in the next wave. Report the first
wrong selection or action, side, resolution and map version. A screenshot
of the relevant command card is useful if a button is in a different slot.

The unit list follows the original side's grid from left to right. Each entry
means one placement. Research names are the internal SC2 upgrade IDs.
These samples were checked offline. Individual sections note live SC2 results.

## Artanis

Honor Guard, Dragoon, Phoenix.

Check research for ProtossGroundWeaponsLevel1.

~~~text
DSF1 30 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8a5b14/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/20e8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|a
~~~

## Stetmann

Mecha Zergling, Super Gary, Mecha Hydralisk.

Check research for StetmannMeleeWeaponsLevel1.

~~~text
DSF1 120 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8a11c8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/14e14/29/29/29/29/29/29/29/29/29/29/29/29/29/29|a
~~~

## Mengsk

Flamethrower Dominion Trooper, Warhound, Sky Fury (Fighter), Sky Fury (Assault).

Watch the first Trooper. It should appear away from the destination, then
become a Warhound in the second position. The temporary cell should be empty
after the morph. In the Tutorial, pressing V on a Dominion Trooper opened
Pilot Warhound. The source cell blocked placement when it was inside the
target square. An adjacent empty 2×2 square worked. Retest the automated
sequence on both sides with an empty board.

Check research for MengskTrooperWeaponsLevel1.

~~~text
DSF1 90 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/5c5e11o5/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/17n11/29/29/29/29/29/29/29/29/29/29/29/29/29/29|a
~~~

## Horner

Assault Galleon, Deimos Viking (Fighter), Assault Galleon (Drone Hangar), Deimos Viking (Assault).

The builder should select the third unit by its hull and press D for Drone
Hangar. Check that the first Galleon stays unmodified.

Check research for HornerWeaponsLevel1.

~~~text
DSF1 60 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/23h5/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/5d5g5e11/29/29/29/29/29/29/29/29/29/29/29/29/29/29|a
~~~

## Fenix

Legionnaire, Kaldalis, Fenix - Arbiter.

The builder should place and select the Praetor, press V and target the
same position for Arbiter. Check that the next wave has the flying suit.

Check research for ProtossGroundWeaponsLevel1, KaldalisEmpoweredBlades.

~~~text
DSF1 50 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8a5m14/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/20f8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|aB
~~~

For a separate Dragoon check, use this version on a clean board. The builder
should select the Praetor, press C and target the open 2×2 square to the right
of Kaldalis on side 1. Check that only the Dragoon remains at the end of the
suit change. The other units and research are the same as above.

~~~text
DSF1 50 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8a5m5e8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29|aB
~~~

## Dehaka

Primal Zergling, Dehaka, Tyrannozor.

Check research for DehakaAttacksLevel1, DehakaJumpLevel1.

~~~text
DSF1 40 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8b5a5k8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29|ax
~~~

## Tychus

Crooked Sam, Tychus, James "Sirius" Sykes.

Check research for TychusAttacksLevel1, TychusAttacksLevel2, TychusITCETriggers.

~~~text
DSF1 150 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8b5a5c8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29|abk
~~~

### Outlaw gear

With **Skip upgrades** off, the builder places the outlaws in view, waits
about 2.5 seconds for them to land, then selects and equips each one before
scrolling. Watch for **Research Complete** on each purchase. Outlaws covered
by the worker start on a free 2×2 square. After their gear purchases, the
builder uses **T** (Reposition) to move them to their planned destinations.
Each move needs four charges. The worker should stay fixed throughout.

On a clean board, try the same formation with one different item per outlaw.
Check each selected unit's panel after the build. Tychus should have KD9a
Implosion Core (A), Sam should have Moebius Restraint Matrix (S) and Sirius
should have D99 Detonator (D). Worker research should stay the same.

~~~text
DSF1 150 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8b5a5c8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29|abknsx
~~~

For all twelve items, replace the final `abknsx` with `abknopqrstuvwxy`.
Check that Tier 3 is active for V. Q is the unit ability and stays untouched.

| Selected outlaw | A | S | D | V (Tier 3) |
| --- | --- | --- | --- | --- |
| Tychus | KD9a Implosion Core | Vanadium Shell | Kel-Morian Ripper Rounds | SureShot Networked Helmet |
| Crooked Sam | LarsCorp G7 Charges | Moebius Restraint Matrix | Procyon Shade Suit | Enhanced Hostilities Kit |
| Sirius | SA-55 Thunderbolt Missiles | Moebius M34 Terror Rounds | D99 Detonator | Umojan Turret Frame |

On a clean board, test Blaze, Cannonball and Rattlesnake with all the gear
visible on their panels. This sample includes no worker research.

~~~text
DSF1 150 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8d5e5f8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29|zACDEFGHIJK
~~~

| Selected outlaw | A | S | D | Fourth slot (Tier 3) |
| --- | --- | --- | --- | --- |
| Blaze | High Capacity Containers | Hades Oil | Empty, skipped | XCMC-670 (V) |
| Cannonball | X-71 Impact Boots | Critical Response System | Redline Power Cells | M.A.L.I.C.E. Ammunition (V) |
| Rattlesnake | Umojan Signal Modulator | Moebius Aggression Blend | Secret Stash Stimpack | Hammer Munitions (F) |

Check that Cannonball receives his gear before moving into the center.
After the build, select Rattlesnake and check that he has Hammer Munitions.
The builder clicks the fourth button directly because two commands show F.
Check the tooltip for Blaze's S item against the table. The cached mod also
lists Wildflame Fuel Additives in the third slot, which was empty in SC2.

**Verified in SC2** — Nux kept all four gear items after moving from the
temporary square to his position under the worker.

On a clean board, test Vega, Nux and Nikara with all twelve gear items
and no worker research. Watch Nux receive A, S, D and V on his temporary
square. He should then move under the worker, leaving the temporary square
empty. Check that the next wave has one Nux with his gear and that Vega
and Nikara are still in place. The bottom-row abilities should keep their
default settings.

~~~text
DSF1 150 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8g5h5i8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29|LMNOPQRSTUVW
~~~

| Selected outlaw | A | S | D | V (Tier 3) |
| --- | --- | --- | --- | --- |
| Vega | Psionic Motivator | Neural Disruption Device | Psi Projector | Type-88 Persuader |
| Nux | T-4 Cloudburst Shells | Ultrasonic Booster | Crystalline Amplifiers | N3 Networking |
| Nikara | Umojan Repair Nanites | Procyon Serum | Procyon Twin Heal Beam Gauntlet | XM-77 Matrix Generator |

Use **Edit FEN** to choose individual items. Each equipped outlaw must appear
exactly once. **Skip upgrades** skips both gear and worker research.

## Raynor

Viking (Fighter), Hyperion, Viking (Assault).

Check research for TerranInfantryWeaponsLevel1.

~~~text
DSF1 110 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/20e8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/8d5l14/29/29/29/29/29/29/29/29/29/29/29/29/29/29|a
~~~

## Stukov

Infested Marine, Infested Bunker, Aleksander.

Check research for TerranInfantryWeaponsLevel1.

~~~text
DSF1 130 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8c5k14/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/20l8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|a
~~~

## Kerrigan

Hydralisk, Kerrigan, Lurker.

Check research for ZergMeleeWeaponsLevel1.

~~~text
DSF1 80 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8b5i5c8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29|a
~~~

## Zagara

Swarmling, Aberration, Zagara.

Check research for ZergMeleeWeaponsLevel1, ZergMissileWeaponsLevel1.

~~~text
DSF1 170 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8a5h5e8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29/29|a
~~~

## Abathur

Vile Roach, Swarm Queen, Mutalisk.

Check research for ZergGroundArmorsLevel1.

~~~text
DSF1 10 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8h5a14/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/20b8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|a
~~~

## Alarak

Supplicant, Alarak, Wrathwalker.

Check research for ProtossGroundWeaponsLevel1, ProtossAirWeaponsLevel1.

~~~text
DSF1 20 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8a5i14/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/20g8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|a
~~~

## Karax

Sentinel, Energizer, Purifier Colossus.

Check research for ProtossGroundWeaponsLevel1.

~~~text
DSF1 70 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8a5d14/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/20f8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|a
~~~

## Nova

Elite Marine, Nova, Raven Type-II.

Check research for TerranShipWeaponsLevel1, TerranVehicleWeaponsLevel1.

~~~text
DSF1 100 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8a5i14/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/20j8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|g
~~~

## Swann

Goliath, Wraith, Thor.

Check research for TerranShipWeaponsLevel1, TerranVehicleWeaponsLevel1.

~~~text
DSF1 140 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8d11b8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/14a14/29/29/29/29/29/29/29/29/29/29/29/29/29/29|a
~~~

## Vorazun

Centurion, Stalker, Corsair.

Check research for ProtossGroundWeaponsLevel1.

~~~text
DSF1 160 1 29/29/29/29/29/29/29/29/29/29/29/29/29/29/8a5b14/29/29/29/29/29/29/29/29/29/29/29/29/29/29|29/29/29/29/29/29/29/29/29/29/29/29/29/29/20c8/29/29/29/29/29/29/29/29/29/29/29/29/29/29|a
~~~
