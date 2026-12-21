# SC2 replay discovery

Both Windows clients look for the SC2 **data** directory. A custom installation of the game usually needs no configuration. The standard layout below is enough to find a profile even when no Windows shortcuts exist.

    StarCraft II\Accounts\<account>\<region>-S2-<realm>-<id>\Replays\Multiplayer

## MAUI

In **Settings → SC2 Profiles**, use **Select SC2 folder** to add a data directory. You can also select Accounts, a single account or profile, Replays, or Multiplayer. Select the data directory to include future accounts. Choosing a single profile limits discovery from that selection to that profile.

After creating accounts or changing player names, use **Rescan SC2 Profiles from Disk**, check the results, then **Save**. Search by name or ToonId. The scan summary expands to show the paths checked and errors. Availability is checked when Settings opens and when you rescan. Searching or paging through profiles reuses that snapshot. The last saved settings remain in effect until you save.

When auto decode is on, a recovered folder is checked for missed replays after any running import finishes. Only active folders participate. Files already imported or ignored are skipped.

MAUI checks the current Windows Documents folder, the local profile's Documents folder, and Documents under the current OneDrive, OneDriveConsumer and OneDriveCommercial roots. You can select a redirected or localized folder explicitly. If a folder is temporarily missing, the profile keeps its active setting. You can remove a missing profile or disable one you no longer want to process.

## Windows service

Edit the existing `%ProgramData%\dsstats.worker\workerconfig.json` file. Merge these optional arrays into your existing settings and keep your AppGuid, exclusions and upload preference.

```json
{
  "Sc2Directories": ["D:\\Game data\\StarCraft II"],
  "CustomFolders": ["E:\\Replay archive"]
}
```

Use absolute paths accessible to the service. Sc2Directories adds profile discovery roots. CustomFolders adds recursive replay archives, like **Manual Replay Folders** in MAUI. Ignored identities are excluded even under overlapping archive roots when their profile directory is identifiable.

The service refreshes profiles at each import cycle. It uses local Windows profile paths and, when loaded, each user's Documents and OneDrive registry settings. It reads shortcuts for names and only scans configured or discovered roots. For a profile stored outside these roots, add its location explicitly.

An existing configuration must explicitly set `UploadCredential` to `true` to allow uploads. A file containing only runtime properties such as `Sc2Profiles` is invalid. If the machine configuration is unreadable, processing and update checks stop for that cycle. Correct the existing file. Legacy files are migration sources when the machine configuration is absent. Deleting the machine configuration can restore first-run defaults, including enabled uploads.

## Names and availability

The full region, realm and ID identify a player. Multiple locations for that identity share one activation setting. The newest readable SC2 shortcut pointing to a discovered profile folder supplies the name. MAUI keeps an existing name if the shortcut is missing. Both clients can use names from the local player database. A profile can be discovered before its name is known.

Disabling a profile or ignoring a replay also excludes matching pending uploads. Both clients check the saved path and the recorded uploader identity when available. They leave excluded items pending so they can be uploaded after re-enabling them.

Both clients skip online-only replay files during discovery. Make them available locally before rescanning. Overlapping paths are scanned once per pass. Copies of the same replay at distinct paths still go through normal replay identity checks.
