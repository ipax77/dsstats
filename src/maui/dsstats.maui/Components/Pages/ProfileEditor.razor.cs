using dsstats.shared.Maui;
using Microsoft.AspNetCore.Components;

namespace dsstats.maui.Components.Pages
{
    public partial class ProfileEditor
    {
        [Parameter]
        public EventCallback<Sc2ProfileDto> OnRemove { get; set; }

        [Parameter, EditorRequired]
        public IReadOnlySet<string> AvailableFolders { get; set; } = null!;

        [Parameter]
        public Sc2ProfileDto Profile { get; set; } = new();
    }
}
