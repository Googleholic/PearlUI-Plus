using PearUI.ControlCenter;

namespace PearUI.Workspaces;

/// <summary>The icons and colours a workspace can have, and the ones it starts with.</summary>
public static class WorkspaceLook
{
    public const string Plain = "\uE7C4";      // a desktop that is not a workspace

    public static readonly string[] Glyphs =
    {
        "\uE714", "\uE821", "\uE722", "\uE943", "\uE8D6", "\uE7FC", "\uE715", "\uE8F2", "\uE80F", "\uE7BF", "\uE82D", "\uE734", "\uE9D9", "\uE771", "\uE709", "\uE708",
    };

    public static readonly string[] Colors = { "#0A84FF", "#5E5CE6", "#BF5AF2", "#FF375F", "#FF453A", "#FF9F0A", "#30B158", "#8E8E93" };

    private static readonly (string[] Words, string Glyph, string Color)[] Known =
    {
        (new[] { "edit", "video", "film", "resolve" }, "\uE714", "#BF5AF2"),
        (new[] { "client", "work", "office", "business" }, "\uE821", "#0A84FF"),
        (new[] { "photo", "camera" }, "\uE722", "#FF9F0A"),
        (new[] { "dev", "code", "coding" }, "\uE943", "#30B158"),
        (new[] { "music", "audio" }, "\uE8D6", "#FF375F"),
        (new[] { "game", "gaming", "play" }, "\uE7FC", "#FF453A"),
        (new[] { "mail", "admin" }, "\uE715", "#5E5CE6"),
        (new[] { "home", "personal" }, "\uE80F", "#30B158"),
    };

    /// <summary>Gives modes made before they had an icon one that suits their name. Nothing else about them is touched. True when something changed.</summary>
    public static bool Upgrade(IReadOnlyList<FocusMode> modes)
    {
        bool changed = false;
        for (int i = 0; i < (modes?.Count ?? 0); i++)
        {
            var m = modes[i];
            if (!string.IsNullOrEmpty(m.Glyph) && !string.IsNullOrEmpty(m.Color)) continue;
            var (glyph, color) = For(m.Name, i);
            m.Glyph = string.IsNullOrEmpty(m.Glyph) ? glyph : m.Glyph;
            m.Color = string.IsNullOrEmpty(m.Color) ? color : m.Color;
            changed = true;
        }
        return changed;
    }

    public static (string Glyph, string Color) For(string name, int index)
    {
        foreach (var k in Known)
            if (k.Words.Any(w => (name ?? "").Contains(w, StringComparison.OrdinalIgnoreCase))) return (k.Glyph, k.Color);
        return (Glyphs[^(1 + index % 5)], Colors[index % Colors.Length]);
    }
}
