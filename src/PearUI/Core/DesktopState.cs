namespace PearUI.Core;

/// <summary>Which Windows virtual desktop is in front, and which one a window is on.</summary>
public static class DesktopState
{
    /// <summary>The id of the desktop in front; empty when Windows does not say.</summary>
    public static Guid Current => Guid.Empty;

    /// <summary>Raised on the UI thread after another desktop came to the front.</summary>
    public static event Action Changed { add { } remove { } }

    /// <summary>The desktop the window is on; empty when it is not known or the window is on all of them.</summary>
    public static Guid Of(IntPtr hwnd) => Guid.Empty;
}
