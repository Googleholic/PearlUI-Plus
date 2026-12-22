using System.Text.RegularExpressions;

namespace PearUI.Core;

/// <summary>
/// The fork's version numbers: the original release it is based on and a count of our own, "1.6.9.2". Plain logic, so it can be tested.
/// </summary>
internal static class ForkVersion
{
    /// <summary>PearlUI+ on GitHub: our own privacy policy, issues and how to contribute. <see cref="ProjectInfo.RepoUrl"/> is the original PearUI.</summary>
    public const string RepoUrl = "https://github.com/Googleholic/PearlUI-Plus";

    /// <summary>The version in a release tag ("v1.6.9", "fork-v1.6.9.2"), always with four parts so two of them can be compared. Null when there is none.</summary>
    public static Version Parse(string tag)
    {
        var m = Regex.Match(tag ?? "", @"\d+\.\d+(\.\d+){0,2}");
        return m.Success && Version.TryParse(m.Value, out var v) ? Full(v) : null;
    }

    public static Version Full(Version v) => new(Math.Max(v.Major, 0), Math.Max(v.Minor, 0), Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    /// <summary>"1.6.9" for an original release, "1.6.9.2" for one of ours.</summary>
    public static string Text(Version v) => v.ToString(v.Revision > 0 ? 4 : 3);
}
