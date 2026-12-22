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

public partial class AppSettings
{
    /// <summary>Finder: list work and school OneDrive folders, and SharePoint libraries OneDrive syncs, under Cloud by themselves.</summary>
    public bool FinderCloudFindOneDrive { get; set; } = true;
    /// <summary>Finder: folders added to Cloud by hand.</summary>
    public List<FinderCloudFolder> FinderCloudFolders { get; set; } = new();
    /// <summary>Finder: folders found by themselves that were taken off Cloud, by path.</summary>
    public List<string> FinderCloudHidden { get; set; } = new();
    /// <summary>Finder: names given to folders found by themselves, by path.</summary>
    public Dictionary<string, string> FinderCloudNames { get; set; } = new();
}

public sealed class FinderCloudFolder
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
}

public partial class AppSettings
{
    /// <summary>Finder: the size of folders in the list view, worked out in the background.</summary>
    public bool FinderFolderSizes { get; set; }

    /// <summary>Finder: the branch and the changed files of a Git repository. Only when git is installed.</summary>
    public bool FinderGit { get; set; } = true;

    /// <summary>Finder: a line above the Downloads folder, at most once a week, when old downloads could go.</summary>
    public bool FinderTidySuggest { get; set; }
    /// <summary>Where they are moved to; empty until one is chosen.</summary>
    public string FinderTidyFolder { get; set; } = "";
    /// <summary>When it was last suggested (UTC).</summary>
    public DateTime FinderTidyOffered { get; set; }
}
