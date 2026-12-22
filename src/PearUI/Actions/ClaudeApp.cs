using System.IO;

namespace PearUI.Actions;

/// <summary>
/// Whether the Claude app is on this PC, and how its links are opened. The app comes as a Windows package, from an installer of its own, or set up
/// for everyone by an administrator, and each says so in another place; the plain claude\shell\open\command alone is missing for the package.
/// Plain C# so the tests can link it.
/// </summary>
internal static class ClaudeApp
{
    /// <param name="Program">Null: Windows knows who opens claude: links. Otherwise the program to give the link to.</param>
    public sealed record Found(string Program);

    /// <summary>What Windows answers. Every one may say null, and may throw.</summary>
    /// <param name="Value">A value in HKEY_CLASSES_ROOT: the key, and the name ("" for the unnamed one).</param>
    /// <param name="Keys">The names of the keys in a key of HKEY_CLASSES_ROOT.</param>
    /// <param name="UserValue">The same in HKEY_CURRENT_USER and, when it has none, HKEY_LOCAL_MACHINE.</param>
    /// <param name="Handler">The app Windows would open a link with, by its app ID.</param>
    /// <param name="There">Whether a program is there.</param>
    public sealed record Windows(Func<string, string, string> Value, Func<string, IEnumerable<string>> Keys, Func<string, string, string> UserValue, Func<string, string> Handler, Func<string, bool> There, string LocalAppData);

    private const string Models = @"Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\";

    public static Found Look(Windows w)
    {
        // Links first: Windows then finds the app itself, also after it was updated.
        if (Any(() => w.Handler("claude"))
            || Any(() => w.Value(@"claude\shell\open\command", ""))
            || Any(() => w.Value(@"claude\shell\open\command", "DelegateExecute"))
            || Any(() => w.UserValue(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\claude\UserChoice", "ProgId"))
            || Any(() => w.Keys(Models + @"PackageRepository\Extensions\windows.protocol\claude")?.FirstOrDefault())
            || Any(() => w.Keys(Models + @"Repository\Packages")?.FirstOrDefault(IsPackage)))
            return new(null);
        // Installed, but the link was never registered or something cleaned it away: the program takes one too.
        foreach (var program in new Func<string>[]
        {
            () => w.UserValue(@"Software\Microsoft\Windows\CurrentVersion\App Paths\claude.exe", "")?.Trim().Trim('"'),
            () => Path.Combine(w.LocalAppData, "AnthropicClaude", "claude.exe"),
        })
        {
            string path = Ask(program);
            if (!string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path) && Any(() => w.There(path) ? path : null)) return new(path);
        }
        return null;
    }

    /// <summary>"Claude_1.2.3.0_x64__publisher". Other apps can have a name that starts the same, so the part up to the version has to be all of it.</summary>
    internal static bool IsPackage(string name) => name.StartsWith("Claude_", StringComparison.OrdinalIgnoreCase) && name.EndsWith("__pzs8sxrjxfjjc", StringComparison.OrdinalIgnoreCase);

    private static bool Any(Func<string> ask) => !string.IsNullOrWhiteSpace(Ask(ask));
    private static string Ask(Func<string> ask) { try { return ask(); } catch { return null; } }
}
