namespace PearUI.Core;

public partial class AppSettings
{
    /// <summary>Search: drives and cloud folders whose files are not searched. All others are, also ones that are new.</summary>
    public List<string> SearchPlacesOff { get; set; } = new();
    /// <summary>Search: folders that are never gone through. Empty until the user adds one.</summary>
    public List<string> SearchLeaveAlone { get; set; } = new();
    /// <summary>Search: where "Search the web" goes ("Google", "Bing", "DuckDuckGo" or "Custom", with the address below).</summary>
    public string SearchEngine { get; set; } = "Google";
    /// <summary>An address with {q} where the words go.</summary>
    public string SearchEngineAddress { get; set; } = "";
}
