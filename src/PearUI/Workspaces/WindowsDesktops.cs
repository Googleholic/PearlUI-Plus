using System.Runtime.InteropServices;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;

namespace PearUI.Workspaces;

/// <summary>The real virtual desktops, for <see cref="WorkspaceEngine"/>. Used on the UI thread.</summary>
internal sealed class WindowsDesktops : IDesktops
{
    public Guid Current => DesktopState.Current;
    public IReadOnlyList<Guid> All => DesktopState.All;
    public Guid Of(IntPtr window) => DesktopState.Of(window);
    public Guid Create(string name) => VirtualDesktopApi.Create(name);
    public void CreateAndGo() => VirtualDesktops.CreateWithKeys();
    public bool Go(Guid desktop, IntPtr bring) => VirtualDesktops.GoTo(desktop, bring);
    public bool MoveWindow(IntPtr window, Guid desktop) => VirtualDesktopApi.MoveWindowTo(window, desktop);

    public void Rename(Guid desktop, string from, string to)
    {
        if (VirtualDesktopApi.GetName(desktop) == from) VirtualDesktopApi.SetName(desktop, to);
    }

    public bool WallpaperPerDesktop => VirtualDesktopApi.ById || VirtualDesktopApi.MayBeLater;

    public string GetWallpaper(Guid desktop)
    {
        if (WallpaperPerDesktop)
            return VirtualDesktopApi.GetWallpaper(desktop) is not { } path ? null : path.Length > 0 ? path : DesktopWallpaper.CurrentPath() ?? "";
        return DesktopWallpaper.ReadAll();
    }

    public bool SetWallpaper(Guid desktop, string file) =>
        WallpaperPerDesktop ? VirtualDesktopApi.SetWallpaper(desktop, file) : DesktopWallpaper.WriteAll(file);

    /// <summary>"Desktop 3", or the name it has in Task View.</summary>
    public static string NameOf(Guid id)
    {
        string name = null;
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops\Desktops\" + id.ToString("B").ToUpperInvariant());
            name = k?.GetValue("Name") as string;
        }
        catch { }
        return string.IsNullOrWhiteSpace(name) ? Loc.F("Desktop {0}", DesktopState.All.ToList().IndexOf(id) + 1) : name;
    }
}
