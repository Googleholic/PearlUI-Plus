namespace PearUI.Core;

public partial class AppSettings
{
    /// <summary>The desktops and screens that arrange their windows by themselves: "desktop id|screen id" to "Main" or "Dwindle".</summary>
    public Dictionary<string, string> Tiling { get; set; } = new();
    /// <summary>The same for a workspace whose desktop was closed: "workspace id|screen id". It counts again once the workspace has a new one.</summary>
    public Dictionary<string, string> TilingWaiting { get; set; } = new();
    /// <summary>The layout last chosen on a screen, for when tiling is switched on there again.</summary>
    public Dictionary<string, string> TilingStyles { get; set; } = new();
    /// <summary>The space between tiled windows and around them.</summary>
    public int TilingGap { get; set; } = 8;
    /// <summary>Program names (for example "spotify.exe") whose windows are never tiled.</summary>
    public List<string> TilingFloatingApps { get; set; } = new();
}
