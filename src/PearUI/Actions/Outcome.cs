using System.Windows;
using PearUI.Core;
using PearUI.MenuBar;
using PearUI.Shell;

namespace PearUI.Actions;

/// <summary>Tells how something ended: in the menu bar when live activities can be seen there, otherwise in a banner. From any thread.</summary>
internal static class Outcome
{
    private static bool Wanted => SettingsStore.Current is { LiveActivities: true, MenuBarEnabled: true };

    /// <summary>UI thread. False with live activities or the menu bar switched off, and while the bar is out of sight.</summary>
    public static bool ActivitiesShow => Wanted && Application.Current?.Windows.OfType<MenuBarWindow>().Any(w => w.IsVisible) == true;

    /// <param name="activity">The one that was started for it; null when it was over too soon for that.</param>
    public static void Done(IActivity activity, string title, string message)
    {
        activity?.Done(message);
        OnUi(() =>
        {
            if (activity == null) ShortcutToast.Show(null, message);
            else if (!ActivitiesShow) Banner(title, message);
        });
    }

    public static void Failed(IActivity activity, string title, string glyph, string message)
    {
        if (activity == null && Wanted) activity = Activities.Start(title, glyph);
        activity?.Fail(message);
        OnUi(() => { if (!ActivitiesShow) Banner(title, message); });
    }

    private static async void Banner(string title, string message)
    {
        try
        {
            while (GameDetector.IsGameInFront()) await Task.Delay(5000);   // banners stay away from games; this one waits for the end
            NotificationBanners.ShowOwn(title, message);
        }
        catch { }
    }

    private static void OnUi(Action show) => Application.Current?.Dispatcher.BeginInvoke(show);
}
