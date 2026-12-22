using System.Windows;
using PearUI.Core;

namespace PearUI.MenuBar;

/// <summary>Single switches of the bar and the Dock that need no section of their own.</summary>
internal static class BarExtrasPanel
{
    public static FrameworkElement Clipboard() => PanelParts.Section("CLIPBOARD HISTORY",
        PanelParts.Check("Choose several entries with Ctrl+click", SettingsStore.Current.PasteInOrder, on => SettingsStore.Current.PasteInOrder = on, first: true),
        PanelParts.Hint("Each Ctrl+V then pastes the next one. Esc ends it."));

    public static FrameworkElement Dock() => PanelParts.Section("DOCK PREVIEWS",
        PanelParts.Check("Peek at a window when the pointer rests on its preview", SettingsStore.Current.DockPeek, on => SettingsStore.Current.DockPeek = on, first: true),
        PanelParts.Hint("Shows it live at its own place, with everything else darkened."));
}
