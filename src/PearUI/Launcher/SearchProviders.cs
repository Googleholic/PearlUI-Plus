using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.Launcher;

public sealed class SearchResult : INotifyPropertyChanged
{
    private ImageSource _icon;
    public string Title { get; init; }
    public string Subtitle { get; init; }
    public string Category { get; init; }
    public string Glyph { get; init; }
    public Action Execute { get; init; }
    public string RevealPath { get; init; }
    public double Score { get; init; }
    public string IconSource { get; init; }
    /// <summary>The glyph is a character people copy, not one of the icon font, which only has empty boxes for those.</summary>
    internal bool PlainGlyph { get; init; }
    public FontFamily GlyphFont => PlainGlyph ? PlainFont : Application.Current?.TryFindResource("Font.Icons") as FontFamily;
    private static readonly FontFamily PlainFont = new("Segoe UI, Segoe UI Symbol, Cambria Math");
    /// <summary>Asked first, inside the search window.</summary>
    internal SearchActions.Question Confirm { get; init; }
    /// <summary>Puts this in the search field instead of closing search: there is more to type.</summary>
    internal string Fill { get; init; }
    internal bool FromFiles { get; init; }

    public ImageSource Icon
    {
        get => _icon;
        set { _icon = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon))); }
    }

    public Visibility SubtitleVisibility => string.IsNullOrEmpty(Subtitle) ? Visibility.Collapsed : Visibility.Visible;
    public event PropertyChangedEventHandler PropertyChanged;
}

/// <summary>Search sources for the launcher: apps, calculator, settings pages, commands, files, web.</summary>
public static class SearchProviders
{
    private static readonly (string Name, string Uri, string Keywords)[] SettingsPages =
    {
        ("Wi-Fi", "network-wifi", "wireless internet network"),
        ("Bluetooth & devices", "bluetooth", "devices mouse headphones"),
        ("Display", "display", "brightness resolution screen monitor scale night light"),
        ("Sound", "sound", "volume audio speakers microphone"),
        ("Notifications", "notifications", "focus do not disturb"),
        ("Power & battery", "batterysaver", "energy sleep"),
        ("Installed apps", "appsfeatures", "uninstall programs"),
        ("Default apps", "defaultapps", "browser"),
        ("Background", "personalization-background", "wallpaper desktop"),
        ("Colors", "colors", "dark mode light accent theme"),
        ("Themes", "themes", "personalization"),
        ("Network & internet", "network", "ethernet vpn proxy"),
        ("Windows Update", "windowsupdate", "updates"),
        ("Privacy & security", "privacy", "permissions"),
        ("Accounts", "accounts", "user sign-in password"),
        ("Date & time", "dateandtime", "clock timezone"),
        ("Language & region", "regionlanguage", "keyboard"),
        ("Mouse", "mousetouchpad", "pointer cursor"),
        ("Keyboard", "typing", "typing"),
        ("Storage", "storagesense", "disk space"),
        ("Printers & scanners", "printers", "printer"),
        ("Multitasking", "multitasking", "snap desktops"),
        ("About this PC", "about", "system info specs"),
    };

    private static (string Name, string Glyph, string Keywords, Action Run)[] Commands => new (string, string, string, Action)[]
    {
        ("PearUI Settings", "", "preferences dock menu bar", () => App.Instance.ShowSettings()),
        ("Terminal", "", "command prompt shell cmd powershell console", () => Launch.Terminal()),
        ("Lock Screen", "", "lock", Launch.Lock),
        ("Power Menu", "", "power shutdown restart sleep log out", () => App.Instance.ShowPowerMenu()),
        ("Sleep","", "suspend", Launch.Sleep),
        ("Restart", "", "reboot", Launch.Restart),
        ("Shut Down", "", "power off shutdown", Launch.ShutDown),
        ("Log Out", "", "sign out logout", Launch.LogOut),
        ("Empty Recycle Bin", "", "trash empty", () => Task.Run(() => Win32.SHEmptyRecycleBin(IntPtr.Zero, null, 0x7 /* search has asked */))),
        ("Activity Monitor", "", "task manager force quit processes cpu memory", () => PearUI.ActivityMonitor.ActivityMonitorWindow.ShowWindow()),
        ("Finder", "", "files folders browse explorer", () => PearUI.Finder.FinderWindow.ShowOrActivate()),
        ("Toggle Dark Mode", "", "appearance theme light", () => SystemStatus.SetSystemDark(!SystemStatus.IsSystemDark())),
        ("Quit PearUI", "", "exit close", () => App.Instance.Quit()),
    };

    /// <summary>For a text of PearUI itself: found by its name in the chosen language, and by the English one.</summary>
    private static double ScoreOwn(string text, string query, string keywords)
    {
        double english = Score(text, query, keywords);
        return Loc.Active ? Math.Max(english, Score(Loc.T(text), query)) : english;
    }

    /// <summary>0 = no match; higher = better.</summary>
    public static double Score(string text, string query, string keywords = null)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query)) return 0;
        var ci = CultureInfo.CurrentCulture.CompareInfo;
        const CompareOptions o = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        if (ci.Compare(text, query, o) == 0) return 120;
        if (ci.IsPrefix(text, query, o)) return 100 - Math.Min(text.Length, 30) * 0.3;
        foreach (var word in text.Split(' ', '-', '_', '.', '(', ')'))
            if (word.Length > 0 && ci.IsPrefix(word, query, o)) return 80;
        // Initials: "vsc" -> "Visual Studio Code"
        var initials = new string(text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w[0]).ToArray());
        if (query.Length >= 2 && ci.IsPrefix(initials, query, o)) return 75;
        if (ci.IndexOf(text, query, o) >= 0) return 60;
        if (keywords != null && ci.IndexOf(keywords, query, o) >= 0) return 45;
        // Subsequence (fuzzy)
        int qi = 0;
        string t = text.ToLowerInvariant(), q = query.ToLowerInvariant();
        foreach (char c in t) if (qi < q.Length && c == q[qi]) qi++;
        return qi == q.Length && q.Length >= 3 ? 25 : 0;
    }

    internal static List<SearchResult> Instant(string query, FrontSelection front = null)
    {
        var results = new List<SearchResult>();
        query = query.Trim();
        if (query.Length == 0) return results;

        // Calculator
        var calc = Calculator.TryCalculate(query);
        if (calc != null)
        {
            string value = calc;
            results.Add(new SearchResult
            {
                Title = "= " + value, Subtitle = query + "   " + Loc.T("(Enter to copy)"), Category = Loc.T("Calculator"), Glyph = "", Score = 200,
                Execute = () => SearchActions.Copy(value),
            });
        }

        // Apps
        foreach (var app in AppCatalog.Instance.Apps)
        {
            double s = Score(app.Name, query);
            if (s <= 0) continue;
            var entry = app;
            results.Add(new SearchResult
            {
                Title = app.Name, Category = Loc.T("Application"), Score = s + 10, IconSource = app.IconSource,
                Subtitle = app.ExePath,
                RevealPath = app.ExePath,
                Execute = () => Launch.Open(entry.Target),
            });
        }

        // PearUI commands
        foreach (var c in Commands)
        {
            double s = ScoreOwn(c.Name, query, c.Keywords);
            if (s > 0) results.Add(new SearchResult { Title = Loc.T(c.Name), Category = Loc.T("Command"), Glyph = c.Glyph, Score = s, Execute = c.Run,
                Confirm = c.Name == "Empty Recycle Bin" ? new(Loc.T("Empty the Recycle Bin?"), Loc.T("Everything in it is deleted for good."), Loc.T("Empty")) : null });
        }

        // Settings pages
        foreach (var p in SettingsPages)
        {
            double s = ScoreOwn(p.Name, query, p.Keywords);
            string uri = p.Uri;
            if (s > 0) results.Add(new SearchResult
            {
                Title = Loc.T(p.Name), Subtitle = Loc.T("Settings"), Category = Loc.T("System Settings"), Glyph = "", Score = s - 5,
                Execute = () => Launch.Settings(uri),
            });
        }

        var top = results.OrderByDescending(r => r.Score).Take(12).ToList();
        SearchActions.AddTo(top, query, front);

        // Asking Claude and searching the web are always last.
        if (SearchClaude.Last(query) is { } ask) top.Add(ask);
        string q = query;
        top.Add(new SearchResult
        {
            Title = Loc.F("Search the web for “{0}”", query), Category = Loc.T("Web"), Glyph = "", Score = 1,
            Execute = () => Launch.Open(WebSearch.For(q, SettingsStore.Current.SearchEngine, SettingsStore.Current.SearchEngineAddress)),
        });
        return top;
    }
}
