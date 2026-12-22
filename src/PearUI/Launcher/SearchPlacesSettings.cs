namespace PearUI.Core;

public partial class AppSettings
{
    /// <summary>Search: drives of this PC whose files are not searched. All others are, also ones that are new.</summary>
    public List<string> SearchPlacesOff { get; set; } = new();
    /// <summary>Search: cloud and network places whose files are searched. No others are.</summary>
    public List<string> SearchPlacesOn { get; set; } = new();
    /// <summary>Search: bookmarks of the browsers on this PC.</summary>
    public bool SearchBookmarks { get; set; } = true;
    /// <summary>Search: folders that are never gone through. Empty until the user adds one.</summary>
    public List<string> SearchLeaveAlone { get; set; } = new();
    /// <summary>Search: where "Search the web" goes ("Google", "Bing", "DuckDuckGo" or "Custom", with the address below).</summary>
    public string SearchEngine { get; set; } = "Google";
    /// <summary>An address with {q} where the words go.</summary>
    public string SearchEngineAddress { get; set; } = "";
}
