using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Storage;
using dsstats.decode.Discovery;
using dsstats.maui.Services;
using dsstats.shared.Maui;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;

namespace dsstats.maui.Components.Pages;

public partial class ConfigPage : IDisposable
{
    [Inject]
    private DatabaseService DatabaseService { get; set; } = null!;

    private MauiConfigDto? mauiConfig;
    private EditContext? editContext;
    private bool isSaving;
    private bool saveFailed;
    private bool hasChanges;
    private bool metadataBusy, brawlBusy;
    private bool scanning;
    private bool maintenanceBusy => metadataBusy || brawlBusy || scanning;
    private readonly CancellationTokenSource lifetime = new();
    private const int PageSize = 15;
    private int profilePage;
    private string profileFilter = "";
    private Sc2DiscoveryResult? lastScan;
    private IReadOnlySet<string> availableFolders = new HashSet<string>();
    private string? scanError;

    private List<Sc2ProfileDto> FilteredProfiles => mauiConfig!.Sc2Profiles
        .Where(p => p.Name.Contains(profileFilter, StringComparison.OrdinalIgnoreCase)
            || $"{p.ToonId.Region}-S2-{p.ToonId.Realm}-{p.ToonId.Id}".Contains(profileFilter, StringComparison.OrdinalIgnoreCase))
        .OrderBy(p => p.Name).ThenBy(p => p.ToonId.Region).ThenBy(p => p.ToonId.Id).ToList();

    private static string DataDirectory => FileSystem.Current.AppDataDirectory;

    private static Page? CurrentPage =>
        Application.Current?.Windows.FirstOrDefault()?.Page;

    protected override Task OnInitializedAsync() => LoadConfig();

    private async Task LoadConfig()
    {
        mauiConfig = await DsstatsService.GetConfigDto();
        editContext?.OnFieldChanged -= FieldChanged;
        editContext = null;
        lastScan = DsstatsService.LastProfileScan;
        availableFolders = await Sc2ProfileDiscovery.CheckAvailabilityAsync(
            mauiConfig.Sc2Profiles.SelectMany(p => p.ReplayFolders()), lifetime.Token);
        profilePage = 0;
        editContext = new EditContext(mauiConfig);
        editContext.OnFieldChanged += FieldChanged;
        hasChanges = false;
        saveFailed = false;
    }

    private void MarkChanged() => hasChanges = true;

    private void FieldChanged(object? sender, FieldChangedEventArgs e)
    {
        if (!hasChanges)
        {
            MarkChanged();
            StateHasChanged();
        }
    }

    private async Task SaveConfig()
    {
        if (mauiConfig is null || editContext is null || isSaving)
            return;

        isSaving = true;
        saveFailed = false;
        try
        {
            await DsstatsService.SaveSettingsAsync(mauiConfig);
            editContext.MarkAsUnmodified();
            hasChanges = false;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            saveFailed = true;
            return;
        }
        finally
        {
            isSaving = false;
            StateHasChanged();
        }
        await Toast.Make(Loc["Configuration saved successfully"]).Show();
    }

    private async Task CopyDataDirectory()
    {
        try
        {
            await Clipboard.Default.SetTextAsync(DataDirectory);
        }
        catch (Exception)
        {
            await Toast.Make(Loc["Could not copy the path."]).Show();
            return;
        }
        await Toast.Make(Loc["Path copied."]).Show();
    }

    private void AddManualReplayFolder()
    {
        if (mauiConfig is null) return;

        mauiConfig.ManualReplayFolders.Add(new MauiReplayFolderDto
        {
            Active = true,
            Folder = string.Empty,
        });

        editContext?.NotifyFieldChanged(
            new FieldIdentifier(mauiConfig, nameof(mauiConfig.ManualReplayFolders)));
    }

    private void RemoveManualReplayFolder(MauiReplayFolderDto folder)
    {
        if (mauiConfig is null) return;

        mauiConfig.ManualReplayFolders.Remove(folder);

        editContext?.NotifyFieldChanged(
            new FieldIdentifier(mauiConfig, nameof(mauiConfig.ManualReplayFolders)));
    }

    private void RemoveIgnoredReplay(string replayPath)
    {
        if (mauiConfig is null) return;

        mauiConfig.IgnoreReplays = mauiConfig.IgnoreReplays
            .Where(r => !string.Equals(r, replayPath, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        editContext?.NotifyFieldChanged(
            new FieldIdentifier(mauiConfig, nameof(mauiConfig.IgnoreReplays)));
    }

    private async Task PickSc2Folder()
    {
        if (mauiConfig == null) return;
        try
        {
            var picked = await FolderPicker.Default.PickAsync(lifetime.Token);
            scanError = picked.Exception is OperationCanceledException ? null : picked.Exception?.Message;
            if (!picked.IsSuccessful || ReplayFileDiscovery.Normalize(picked.Folder.Path) is not { } path) return;
            if (!mauiConfig.Sc2Directories.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                mauiConfig.Sc2Directories = [.. mauiConfig.Sc2Directories, path];
                MarkChanged();
            }
            await RescanProfilesFromDisk();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { scanError = ex.Message; }
    }

    private void RemoveProfile(Sc2ProfileDto profile)
    {
        mauiConfig!.Sc2Profiles.Remove(profile);
        mauiConfig.RemovedProfiles.Add(profile.ToonId);
        profilePage = 0;
        MarkChanged();
    }

    private async Task RemoveDirectory(string path)
    {
        var activation = mauiConfig!.Sc2Profiles.ToDictionary(p => p.ToonId, p => p.Active);
        db.MauiConfigPersistence.RemoveSc2Directory(mauiConfig, path);
        profilePage = 0;
        MarkChanged();
        await RescanProfilesFromDisk();
        foreach (var profile in mauiConfig.Sc2Profiles)
            if (activation.TryGetValue(profile.ToonId, out var active)) profile.Active = active;
    }

    private async Task RescanProfilesFromDisk()
    {
        if (mauiConfig == null || scanning) return;
        scanning = true;
        scanError = null;
        try
        {
            lastScan = await DsstatsService.RefreshDiscoveredProfilesAsync(mauiConfig, lifetime.Token);
            availableFolders = await Sc2ProfileDiscovery.CheckAvailabilityAsync(
                mauiConfig.Sc2Profiles.SelectMany(p => p.ReplayFolders()), lifetime.Token);
            profilePage = 0;
            profileFilter = "";
            MarkChanged();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { scanError = ex.Message; }
        finally { scanning = false; }
    }

    private async Task BackupDatabase()
    {
        try
        {
            var backupPath = await DatabaseService.BackupDatabase();

            if (!string.IsNullOrEmpty(backupPath))
            {
                await Toast.Make(
                    $"{Loc["Backup successful."]}\n{backupPath}",
                    ToastDuration.Long)
                    .Show();
            }
            else
            {
                await Toast.Make(Loc["Backup failed."]).Show();
            }
        }
        catch (Exception ex)
        {
            await Toast.Make($"{Loc["Backup failed."]}\n{ex.Message}", ToastDuration.Long).Show();
        }
    }

    private async Task RestoreDatabase()
    {
        try
        {
            var filePickerResult = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = Loc["Select a database backup to restore"]
            });

            if (filePickerResult is null)
                return;

            var page = CurrentPage;
            if (page is null)
                return;

            var confirmed = await page.DisplayAlertAsync(
                Loc["Restore Database?"],
                Loc["Are you sure you want to restore the database?"] + "\n\n" +
                Loc["The current data will be overwritten."],
                Loc["Restore"],
                Loc["Cancel"]);

            if (!confirmed)
                return;

            var success = await DatabaseService.RestoreDatabase(filePickerResult.FullPath);

            if (success)
            {
                await LoadConfig();
                await Toast.Make(
                    Loc["Backup restore successful."],
                    ToastDuration.Long)
                    .Show();
            }
            else
            {
                await Toast.Make(Loc["Backup restore failed."]).Show();
            }
        }
        catch (Exception ex)
        {
            await Toast.Make($"{Loc["Backup restore failed."]}\n{ex.Message}", ToastDuration.Long).Show();
        }
    }

    private async Task BeforeNavigation(LocationChangingContext context)
    {
        if (isSaving || scanning)
        {
            context.PreventNavigation();
            return;
        }
        if (!hasChanges)
        {
            return;
        }

        var page = CurrentPage;
        if (page is null)
            return;

        var confirmed = await page.DisplayAlertAsync(
            Loc["Setting changes not saved!"],
            Loc["Would you like to save the changes, now?"],
            Loc["Save"],
            Loc["Cancel"]);
        if (confirmed && !context.CancellationToken.IsCancellationRequested)
        {
            if (editContext?.Validate() == true)
                await SaveConfig();

            if (hasChanges)
                context.PreventNavigation();
        }
    }

    protected override void Dispose(bool disposing)
    {
        editContext?.OnFieldChanged -= FieldChanged;
        lifetime.Cancel();
        lifetime.Dispose();
        base.Dispose(disposing);
    }
}
