using System.Windows.Threading;
using PearUI.Core;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>Live activities: the menu bar item with the progress of things that take a while.</summary>
        public bool LiveActivities { get; set; } = true;
        /// <summary>Also what other apps show on their taskbar button.</summary>
        public bool LiveActivitiesFromApps { get; set; } = true;
        /// <summary>Also files a browser is writing in Downloads.</summary>
        public bool LiveActivitiesDownloads { get; set; } = true;
    }
}

namespace PearUI.MenuBar
{
    /// <summary>Something outside PearUI whose progress can be followed. Must cost nothing while there is none.</summary>
    internal interface IActivitySource
    {
        void Start();
        void Stop();
    }

    /// <summary>Runs the sources that are switched on.</summary>
    internal static class ActivitySources
    {
        private static readonly (Func<AppSettings, bool> Wanted, IActivitySource Source)[] All =
        {
            (s => s.LiveActivitiesFromApps, new TaskbarProgress()),
            (s => s.LiveActivitiesDownloads, new DownloadsWatch()),
        };
        private static readonly HashSet<IActivitySource> On = new();

        /// <summary>Call on the UI thread.</summary>
        public static void Start()
        {
            var ui = Dispatcher.CurrentDispatcher;
            SettingsStore.Changed += () => ui.BeginInvoke(Apply);
            Apply();
        }

        private static void Apply()
        {
            var s = SettingsStore.Current;
            foreach (var (wanted, source) in All)
            {
                bool on = s.LiveActivities && s.MenuBarEnabled && wanted(s);
                if (on && On.Add(source)) source.Start();
                else if (!on && On.Remove(source)) source.Stop();
            }
            Activities.Post();   // the item itself may have been switched on or off
        }
    }
}
