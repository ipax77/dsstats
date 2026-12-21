using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;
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
    private bool maintenanceBusy => metadataBusy || brawlBusy;

    private static string DataDirectory => FileSystem.Current.AppDataDirectory;

    private static Page? CurrentPage =>
        Application.Current?.Windows.FirstOrDefault()?.Page;

    protected override Task OnInitializedAsync() => LoadConfig();

    private async Task LoadConfig()
    {
        mauiConfig = await DsstatsService.GetConfigDto();
        editContext?.OnFieldChanged -= FieldChanged;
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

        if (mauiConfig != null && e.FieldIdentifier.FieldName == nameof(MauiConfigDto.AutoDecode))
        {
            if (mauiConfig.AutoDecode)
            {
                DsstatsService.StartWatching(mauiConfig);
            }
            else
            {
                DsstatsService.StopWatching();
            }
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
            await DsstatsService.SaveConfig(mauiConfig);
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

    private void RescanProfilesFromDisk()
    {
        if (mauiConfig is null) return;

        DsstatsService.RefreshDiscoveredProfiles(mauiConfig);

        editContext?.NotifyFieldChanged(
            new FieldIdentifier(mauiConfig, nameof(mauiConfig.Sc2Profiles)));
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
        if (isSaving)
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
        base.Dispose(disposing);
    }
}
