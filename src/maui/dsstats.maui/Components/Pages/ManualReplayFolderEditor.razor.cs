using dsstats.shared.Maui;
using Microsoft.AspNetCore.Components;

namespace dsstats.maui.Components.Pages
{
    public partial class ManualReplayFolderEditor
    {
        [Parameter]
        public MauiReplayFolderDto Folder { get; set; } = new();

        [Parameter]
        public EventCallback<MauiReplayFolderDto> OnRemove { get; set; }

        [CascadingParameter]
        private Microsoft.AspNetCore.Components.Forms.EditContext? EditContext { get; set; }

        private string? pickerError;

        private async Task PickFolder()
        {
            try
            {
                var picked = await CommunityToolkit.Maui.Storage.FolderPicker.Default.PickAsync(CancellationToken.None);
                pickerError = picked.Exception is OperationCanceledException ? null : picked.Exception?.Message;
                if (!picked.IsSuccessful) return;
                Folder.Folder = picked.Folder.Path;
                EditContext?.NotifyFieldChanged(new(Folder, nameof(Folder.Folder)));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { pickerError = ex.Message; }
        }

        private async Task OnRemoveClicked()
        {
            await OnRemove.InvokeAsync(Folder);
        }
    }
}
