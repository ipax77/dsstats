namespace dsstats.shared;

public sealed class HostOptions
{
    public HostAppKind Kind { get; set; }
    public string WebOrigin { get; set; } = "https://dsstats.pax77.org";
}

public enum HostAppKind
{
    BlazorServer,
    BlazorWasmPwa,
    MauiBlazor
}
