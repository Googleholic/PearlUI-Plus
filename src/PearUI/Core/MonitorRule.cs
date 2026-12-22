namespace PearUI.Core;

/// <summary>Which monitors may be sent anything over their cable (DDC/CI). Plain C# so the tests can link it.</summary>
public static class MonitorRule
{
    /// <summary>Monitors known to reset when told their brightness. SAM7797: Samsung Odyssey G91SD (OLED G9), seen to drop off at every command.</summary>
    private static readonly string[] Never = { "SAM7797" };

    /// <summary>
    /// <paramref name="ids"/>: maker and model of every monitor on the display (several when it is mirrored), null for one that can't be read.
    /// One that is unknown or on the list is enough to leave the whole display alone, because a command goes to all of them.
    /// </summary>
    public static bool MayUseCable(IReadOnlyCollection<string> ids) =>
        ids is { Count: > 0 } && ids.All(id => !string.IsNullOrEmpty(id) && !Never.Contains(id, StringComparer.OrdinalIgnoreCase));

    /// <summary>The maker and model in a device id like MONITOR\SAM7797\{...}, or null.</summary>
    public static string IdOf(string deviceId)
    {
        var parts = (deviceId ?? "").Split('\\');
        return parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null;
    }
}
