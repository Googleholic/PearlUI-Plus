namespace PearUI.Launcher;

/// <summary>The address to search the web for something. Plain C# so the tests can link it.</summary>
internal static class WebSearch
{
    public const string Custom = "Custom", Default = "Google";

    public static readonly (string Name, string Address)[] Engines =
    {
        ("Google", "https://www.google.com/search?q={q}"),
        ("Bing", "https://www.bing.com/search?q={q}"),
        ("DuckDuckGo", "https://duckduckgo.com/?q={q}"),
    };

    /// <summary>A custom address that can't be used falls back to the first engine.</summary>
    public static string For(string query, string engine, string custom)
    {
        string address = engine == Custom && Works(custom) ? custom.Trim() : Engines.FirstOrDefault(e => e.Name == engine).Address ?? Engines[0].Address;
        return address.Replace("%s", "{q}").Replace("{q}", Uri.EscapeDataString(query));
    }

    /// <summary>A web address (nothing else is ever opened) with a place for the words: {q}, or %s as browsers write it.</summary>
    public static bool Works(string address)
    {
        address = address?.Trim() ?? "";
        if (!address.Contains("{q}") && !address.Contains("%s")) return false;
        return Uri.TryCreate(address.Replace("%s", "q").Replace("{q}", "q"), UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http") && uri.Host.Length > 0 && uri.Host != "q";
    }
}
