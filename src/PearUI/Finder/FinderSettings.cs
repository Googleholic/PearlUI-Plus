namespace PearUI.Core;

public partial class AppSettings
{
    /// <summary>Finder: the view picked in a folder ("Icons", "List", "Columns"), by its path in lower case. Folders inside it follow.</summary>
    public Dictionary<string, string> FinderViews { get; set; } = new();
    /// <summary>The preview at the right of the icon and list views, and the one at the end of the columns.</summary>
    public bool FinderPreview { get; set; }
    public bool FinderColumnPreview { get; set; } = true;
    public double FinderPreviewWidth { get; set; } = 270;
    public double FinderColumnWidth { get; set; } = 230;
}
