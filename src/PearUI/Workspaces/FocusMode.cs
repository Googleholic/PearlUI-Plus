namespace PearUI.ControlCenter;

/// <summary>
/// A way of working. It began as a focus mode (what to silence, which apps to have open) and is now a workspace: the same, on a Windows
/// virtual desktop of its own. The names of the first four properties are in people's settings files.
/// </summary>
public partial class FocusMode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public bool Silence { get; set; } = true;
    /// <summary>Apps to open, as in the Dock (AppEntry.Target).</summary>
    public List<string> Apps { get; set; } = new();

    /// <summary>A character of the icon font, and a colour ("#FF9F0A"). Null until the one-time upgrade or the editor gives it one.</summary>
    public string Glyph { get; set; }
    public string Color { get; set; }

    /// <summary>False: only a focus mode, for whatever desktop you are on.</summary>
    public bool OwnDesktop { get; set; } = true;
    /// <summary>Its virtual desktop; empty until it is first used. Windows may have removed it since: then it gets a new one.</summary>
    public Guid DesktopId { get; set; }
    /// <summary>A picture file, or null for the one the desktop has anyway.</summary>
    public string Wallpaper { get; set; }
    /// <summary>Apps whose new windows are moved here, wherever they were opened.</summary>
    public List<string> Always { get; set; } = new();
}
