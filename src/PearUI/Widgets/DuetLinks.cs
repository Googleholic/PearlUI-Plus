namespace PearUI.Widgets;

/// <summary>Which pages may open inside the Claude Duet chat. Everything else goes to the browser. Plain logic, so it can be tested.</summary>
internal static class DuetLinks
{
    public const string Home = "https://claude.ai/duet";

    // Claude itself, and the sign-in pages its own buttons lead to.
    private static readonly string[] Claude = { "claude.ai", "claude.com", "anthropic.com" };
    private static readonly string[] SignIn = { "accounts.google.com", "accounts.youtube.com", "appleid.apple.com", "login.microsoftonline.com", "login.live.com" };

    public static bool StaysInside(string url)
    {
        if (url is "about:blank") return true;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || u.UserInfo.Length > 0) return false;
        string host = u.IdnHost;
        return SignIn.Contains(host, StringComparer.OrdinalIgnoreCase)
            || Claude.Any(c => host.Equals(c, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + c, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Only a web address may be handed to the browser: never a file or an app's own link.</summary>
    public static bool MayOpenOutside(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme is "https" or "http" or "mailto");

    /// <summary>A saved "left,top,width,height"; null when it makes no sense.</summary>
    public static (int X, int Y, int W, int H)? Bounds(string saved)
    {
        var p = (saved ?? "").Split(',');
        return p.Length == 4 && int.TryParse(p[0], out int x) && int.TryParse(p[1], out int y) && int.TryParse(p[2], out int w) && int.TryParse(p[3], out int h) && w >= 200 && h >= 200
            ? (x, y, w, h) : null;
    }
}
