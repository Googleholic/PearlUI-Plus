namespace PearUI.Workspaces;

/// <summary>Reads what Explorer writes about its virtual desktops in the registry: ids of 16 bytes, one after the other.</summary>
public static class DesktopList
{
    // Windows gives these "desktops" to a window, or to all windows of an app, that is shown on every desktop.
    private static readonly Guid PinnedWindow = new("C2DDEA68-66F2-4CF9-8264-1BFD00FBBBAC"), PinnedApp = new("BB64D5B7-4DE3-4AB2-A87C-DB7601AEA7DC");

    public static Guid[] Parse(byte[] ids)
    {
        if (ids == null) return Array.Empty<Guid>();
        var list = new Guid[ids.Length / 16];
        for (int i = 0; i < list.Length; i++) list[i] = new Guid(ids.AsSpan(i * 16, 16));
        return list;
    }

    public static Guid One(byte[] id) => id is { Length: 16 } ? new Guid(id) : Guid.Empty;

    /// <summary>The desktop a window is on, or empty for a window that is on all of them.</summary>
    public static Guid Real(Guid id) => id == PinnedWindow || id == PinnedApp ? Guid.Empty : id;
}
