using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PearUI.Core;

/// <summary>What a Dock badge says: null is no badge, "" a plain dot, anything else the text.</summary>
public static class BadgeText
{
    private static readonly Regex Leading = new(@"^\s*[\(\[](\d{1,5})\+?[\)\]]\s*\S", RegexOptions.Compiled);
    private static readonly string[] Browsers = { "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen", "iexplore" };

    public static string Number(int n) => n <= 0 ? null : n > 99 ? "99+" : n.ToString();

    /// <summary>The number chat and mail apps put in front of their window title: "(3) WhatsApp". In a browser it is about one tab, so it says nothing there.</summary>
    public static int FromTitle(string title, string exePath)
    {
        if (string.IsNullOrEmpty(title)) return 0;
        string exe = exePath == null ? "" : System.IO.Path.GetFileNameWithoutExtension(exePath);
        if (Browsers.Contains(exe, StringComparer.OrdinalIgnoreCase)) return 0;
        var m = Leading.Match(title);
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    /// <summary>A badge an app gave Windows for its taskbar button: &lt;badge value="3"/&gt;, or a name such as "alert" for a symbol.</summary>
    public static string FromXml(string xml)
    {
        try
        {
            string v = (string)XElement.Parse(xml).Attribute("value");
            if (int.TryParse(v, out int n)) return Number(n);
            return v is "alert" or "attention" or "newMessage" or "error" ? "" : null;   // the others say "busy", "playing"…
        }
        catch { return null; }
    }
}
