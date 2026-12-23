# Direct Strike Fan Project

Fan Project for analyzing [Starcarft II](https://starcraft2.com) [Direct Strike](https://www.patreon.com/Tya) Replays

## Install instructions

[<img src="images/store.png" alt="store" width="100"/>](https://apps.microsoft.com/detail/9nnnmb503hn5)

Go to the Microsoft Store and install the [sc2dsstats app](https://apps.microsoft.com/detail/9nnnmb503hn5) for free.

The app can be used offline to analyze your stats locally. If you want to upload your replays and contribute to this site, you must give your explicit consent.

The app is distributed via the Microsoft Store to make installation as easy as possible. It is and always will be freely available.

## Website
[dsstats.pax77.org](https://dsstats.pax77.org)

![stats](/images/cmdrstats.png)
![details](/images/playerstats.png)
![replay](/images/replay.png)

## Projects

- **[Server](/src/server)** — Backend database and API (https://dsstats.pax77.org).
- **[Maui](/src/maui)** — .NET MAUI Blazor Hybrid desktop client (Microsoft Store).
- **[mydsstats](/src/mydsstats)** — Blazor WASM PWA for browser-based replay uploads (https://mydsstats.pax77.org).
- **[Service](/src/service)** — Windows Service using the WiX Toolset (deployed to https://github.com/ipax77/dsstats.service)

The shared parser and all replay-decoding products follow the centralized
[parser-aware versioning contract](/VERSIONING.md).

Production releases follow the artifact-promotion procedures in the
[deployment runbook](/DEPLOY.md).


# Contributing

We really like people helping us with the project. Nevertheless, take your time to read our contributing guidelines [here](./CONTRIBUTING.md).

## ChangeLog

<details open="open"><summary>mydsstats v3.4.1 · Service v3.4.1 · MAUI v3.4.2 · Server v3.4.4</summary>

>- Replay build charts now use commander-specific names such as **Shock Division** for Mengsk’s Siege Tank. Playback shows each unit form separately and combines their kills in the summary.
>- On the website’s **Units** page, search by name or filter by commander, then use the left and right arrow keys to browse matching units without closing the details panel.
>- Unit details now include missing movement speeds and tiers for Standard units, along with corrections to base stats and commander weapons.
>- MAUI’s **DS Build** adds experimental support for recreating commander builds in the Direct Strike Tutorial map. Use Grid hotkeys and check the commander, unit forms, and research in StarCraft II.
>- MAUI and mydsstats now show local replay details while ratings load. Unit life and cost are also available offline.
>- **Middle control** now counts multiple captures in the same second.

</details>

<details><summary>v3.4.0</summary>

>- Open **2026 Review** in the website menu or **2026 Year in Review** on the dashboard to explore global records for rated 3v3 games without leavers. Search by player name and region or select a name in a lineup to open a personal recap.
>- Select **2026 Recap** in a player’s profile header to see their peak rating, most frequent teammate, and longest winning and losing streaks. Use **Copy link** on either review to share the selected rating category.
>- **Brawl Commanders** replays now show match modifiers and each player’s Aura picks and bonuses. In MAUI and mydsstats, use **Backfill Brawl data** to recover missing details from your original replay files without uploading them.
>- **Middle control** now shows how many times the middle changed hands. Expand the chart to see when each team held it.
>- MAUI and the Windows service can now find SC2 profiles without shortcuts. In MAUI, use **Settings → SC2 Profiles → Select SC2 folder** to add a custom location.
>- Browsing **Ratings**, **Replays**, and **SC2 Arcade Replays** takes fewer requests because changing pages no longer triggers a recount.

</details>

<details><summary>v3.3.0</summary>

>- Added **TE → Upgrade Impact** on the website. Compare units to see when an upgrade changes the number of volleys needed for a kill and how much extra time a defender gains to fire back.
>- **Builds** now ranks weapon, armor, and shield upgrades by their estimated impact. Select an opponent to see rankings for the whole matchup or for the average armies at a specific point in the game.
>- You can now copy or share links to eligible uploaded replays from the website and MAUI. Existing replay links still work.
>- The parser now reads recording length from replay headers when available. The server uses it to estimate game start times and help identify duplicate recordings.
>- MAUI’s redesigned **Settings** page warns about unsaved changes. Use **Backfill replay metadata** to recover missing random seeds and recording lengths from your original files without uploading them.
>- mydsstats now detects profiles separately for each region and skips players you previously removed.
>- If a stats chart fails to load, the rest of the page stays available and you can reload to try again.

</details>

<details><summary>v3.2.0</summary>

>- Added weapon stats, bonus damage, abilities, and upgrades for 48 Protoss, Terran, and Zerg units in Standard mode.
>- Newly decoded replays now include the game's random seed when available. Uploading the same replay again can fill in a missing seed without changing the replay hash.
>- The server now stores game summary (`.s2gs`) hashes from SC2 Arcade when available.

</details>

<details><summary>mydsstats v3.1.16 · MAUI v3.1.15 · Server v3.1.18</summary>

>- Fix middle chart initialization
>- Improve session progress layout

</details>

<details><summary>mydsstats v3.1.15 · MAUI v3.1.14 · Server v3.1.17</summary>

>- Session Progress in mydsstats and MAUI starts on **Default**, including after an upgrade. It uses each replay’s ladder when available, falls back to **ALL**, and remembers an explicit **ALL** selection. Replay gains and profile ratings show which ladder was used.
>- Both clients show Latest Replay inline on Home. The team tables stay side by side when space allows, with Session Progress moving below them on narrower windows.
>- mydsstats shows the full decoder introduction only when there are no saved folders and no latest replay. With a saved folder and no replays, Home prompts you to run **Decode All**.
>- The replay header shows each team’s final middle-control share. Select the bar to expand the chart below the teams. The viewer remembers that choice.
>- The breakpoint timeline marks when the bunker and cannon fell alongside the decoded breakpoints. Selecting a breakpoint updates the chart, team tables, and open builds. Clicking the chart selects the nearest decoded breakpoint.

</details>

<details><summary>v3.1.2</summary>

>- Include generated IndexedDB JavaScript modules in clean mydsstats release artifacts

</details>

<details><summary>v3.1.1</summary>

>- Fix version labels in the website, mydsstats, and MAUI navigation

</details>

<details><summary>v3.0.11</summary>

>- Add unit modification and scan count

</details>

<details><summary>v3.0.10</summary>

>- Update Sc2DirectStrike.Parser to v0.2.2
>- Improve spawn-unit matching for commander-decorated and Starlight/Lightweight unit names while continuing to exclude produced units
>- Handle AFK duration using the first zero-income stats event after the AFK signal
>- Use each player's final positive-income stats for final killed, lost, and upgrade totals without changing compatibility hashes
>- Special thanks to monkey for reporting the issue

</details>

<details><summary>v3.0.9</summary>

>- Fix maui profiles - allow adding custom folders
>- Fix display of ignored replays
>- Add maui ds build

</details>

<details><summary>v3.0.8</summary>

>- Replay build life and cost
>- Replay build for each spawn
>- better unit pathing for dsplay

</details>

<details><summary>v3.0.7</summary>

>- Add Build Details feature. Thanks to TOMage for the suggestion.
>- Fix maui player stats
>- Add dsplay

</details>

<details><summary>v3.0.6</summary>

>- Update MAUI session progress

</details>

<details><summary>v3.0.5</summary>

>- Fix leaver detection

</details>

<details><summary>v3.0.4</summary>

>- Improve replay decoding speed (~-50%) and memory usage (~-90%)

</details>

<details><summary>v3.0.2</summary>

>- Fix replay income calculation

</details>

<details><summary>v3.0.1</summary>

>- Fix maui save config error

</details>

<details><summary>v3.0.0</summary>

>- Complete rewrite/upgrade to .NET 10
>- RatingType 'All' includes all Direct Strike games (1v1, brawl, ...)

</details>
