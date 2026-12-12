using PearUI.Core;

namespace PearUI.Workspaces;

/// <summary>The apps kept in the Dock right now: the workspace's own, or the usual ones. The two lists are never mixed, so leaving a workspace has nothing to put back.</summary>
public static class DockPins
{
    public static List<PinnedApp> Current
    {
        get => WorkspaceManager.Here is { OwnPins: true } w ? w.Pins ??= new() : SettingsStore.Current.PinnedApps ??= new();
        set
        {
            if (WorkspaceManager.Here is { OwnPins: true } w) w.Pins = value; else SettingsStore.Current.PinnedApps = value;
        }
    }
}
