using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.Themes;

namespace PearUI.Settings;

/// <summary>Shows the settings in the controls, and saves what is changed there.</summary>
public partial class SettingsWindow
{
    private void LoadValues()
    {
        _loading = true;
        StartWithWindows.IsChecked = S.StartWithWindows;
        HideTaskbar.IsChecked = S.HideTaskbar;
        ShakeToFindCursor.IsChecked = S.ShakeToFindCursor;
        QuickLookBox.IsChecked = S.QuickLook;
        AppSwitcherBox.IsChecked = S.MacAppSwitcher;
        ActivityMonitorBox.IsChecked = S.ActivityMonitorForTaskManager;
        ScreenshotBox.IsChecked = S.ScreenshotTool;
        FinderBox.IsChecked = S.FinderOnWinE;
        FoldersInFinderBox.IsChecked = S.FoldersInFinder;
        WindowButtonsBox.IsChecked = S.WindowControlsEnabled;
        WindowButtonsInAppBox.IsChecked = S.InjectWindowControls;
        WindowButtonsInAppBox.IsEnabled = S.WindowControlsEnabled;
        ExcludedAppsPanel.IsEnabled = S.WindowControlsEnabled;
        RebuildExcludedApps();
        WindowAnimationsBox.IsChecked = S.WindowAnimations;
        WindowAnimationsBox.IsEnabled = S.WindowControlsEnabled;
        MacContextMenuBox.IsChecked = S.MacContextMenu;
        ReplaceStartMenu.IsChecked = S.ReplaceStartMenu;
        AutoCheckUpdates.IsChecked = S.AutoCheckUpdates;
        UpdateStatus.Text = S.LastUpdateCheck > DateTime.MinValue ? Loc.F("Last checked {0}", S.LastUpdateCheck.ToLocalTime().ToString("g")) : "";
        ThemeBox.SelectedIndex = S.Theme switch { "Light" => 1, "Dark" => 2, _ => 0 };
        EfficiencyModeBox.SelectedIndex = S.EfficiencyMode switch { "On" => 1, "Off" => 2, _ => 0 };
        AccentBox.SelectedItem = ThemeManager.AccentNames.Contains(S.Accent) ? S.Accent : "System";
        UseBlur.IsChecked = S.UseBlur;
        TerminalOpacity.Value = S.TerminalOpacity;
        TerminalDropdown.IsChecked = S.TerminalDropdown;
        TerminalDropdownAutoHide.IsChecked = S.TerminalDropdownAutoHide;

        MenuBarEnabled.IsChecked = S.MenuBarEnabled;
        MenuBarAllDisplays.IsChecked = S.MenuBarAllDisplays;
        MenuBarAutoHide.IsChecked = S.MenuBarAutoHide;
        MenuBarRevealDelay.Value = S.MenuBarRevealDelayMs;
        MenuBarCornerIgnore.Value = S.MenuBarCornerIgnoreWidth;
        ClockShowDate.IsChecked = S.ClockShowDate;
        ClockShowSeconds.IsChecked = S.ClockShowSeconds;
        Clock24Hour.IsChecked = S.Clock24Hour;
        ClockFormatBox.Text = S.ClockFormat ?? "";
        UpdateClockFormatPreview();
        ClockCentered.IsChecked = S.ClockCentered;
        ShowBatteryPercent.IsChecked = S.ShowBatteryPercent;
        WeatherCityBox.Text = S.WeatherCity ?? "";
        foreach (ComboBoxItem i in WeatherUnitsBox.Items) if ((string)i.Tag == (S.WeatherUnits ?? "Auto")) WeatherUnitsBox.SelectedItem = i;
        ExternalStatusItemsBox.IsChecked = S.ExternalStatusItems;
        ClipboardHistoryBox.IsChecked = S.ClipboardHistory;
        ClipboardImagesBox.IsChecked = S.ClipboardImages;
        MenuBarShowNotifications.IsChecked = S.MenuBarShowNotifications;
        CustomNotifications.IsChecked = S.CustomNotifications;
        NotificationSonoma.IsChecked = !string.Equals(S.NotificationStyle, "BigSur", StringComparison.OrdinalIgnoreCase);
        MenuBarShowDisks.IsChecked = S.MenuBarShowDisks;
        MenuBarShowInputSource.IsChecked = S.MenuBarShowInputSource;
        MenuBarShowBrightness.IsChecked = S.MenuBarShowBrightness;
        MenuBarShowPrivacy.IsChecked = S.MenuBarShowPrivacy;
        MacIconsEnabledBox.IsChecked = S.MacIconsEnabled;
        foreach (ComboBoxItem i in IconStyleBox.Items) if ((string)i.Tag == IconStyles.Global) IconStyleBox.SelectedItem = i;
        MacIconsKeyBox.Password = S.MacIconsApiKey ?? "";

        DockEnabled.IsChecked = S.DockEnabled;
        DockAllDisplays.IsChecked = S.DockAllDisplays;
        DockIconSize.Value = S.DockIconSize;
        DockCornerRadius.Value = S.DockCornerRadius < 0 ? 14 : Math.Min(S.DockCornerRadius, DockCornerRadius.Maximum);
        DockMagnification.IsChecked = S.DockMagnification;
        DockMagnifiedSize.Value = S.DockMagnifiedSize;
        DockAutoHide.IsChecked = S.DockAutoHide;
        DockShowRunningApps.IsChecked = S.DockShowRunningApps;
        DockBadgesBox.IsChecked = S.DockBadges;
        DockMinimizedBox.IsChecked = S.DockMinimizedWindows;
        WindowNumberShortcuts.IsChecked = S.WindowNumberShortcuts;
        VirtualDesktopShortcuts.IsChecked = S.VirtualDesktopShortcuts;

        LauncherEnabled.IsChecked = S.LauncherEnabled;
        HotkeyBox.Text = S.LauncherHotkey;
        foreach (ComboBoxItem i in HotkeyBox.Items) if ((string)i.Content == S.LauncherHotkey) HotkeyBox.SelectedItem = i;
        LauncherSearchFiles.IsChecked = S.LauncherSearchFiles;


        StageManagerEnabled.IsChecked = PearUI.StageManager.StageManager.Instance.Enabled;
        StageStripOnlyAtEdge.IsChecked = S.StageStripOnlyAtEdge;
        StageKeepWindows.IsChecked = S.StageKeepWindows;
        DockShowAllApps.IsChecked = S.DockShowAllApps;
        DockShowMissionControl.IsChecked = S.DockShowMissionControl;
        ShelfEnabledBox.IsChecked = S.ShelfEnabled;
        ShelfEdgeTabBox.IsChecked = S.ShelfEdgeTab;
        WidgetsEnabledBox.IsChecked = S.WidgetsEnabled;
        ServerHostBox.Text = Widgets.ServerWatch.Host;
        ServerPageBox.Text = S.ServerPage;
        if (LanguageBox.Items.Count == 1)
            foreach (var l in Loc.Languages) LanguageBox.Items.Add(new ComboBoxItem { Tag = l.Code, Content = l.Name });
        foreach (ComboBoxItem i in LanguageBox.Items) if ((string)i.Tag == (S.AppLanguage ?? "System")) LanguageBox.SelectedItem = i;
        AllAppsFoldersFirst.IsChecked = S.AllAppsFoldersFirst;
        foreach (ComboBoxItem i in AllAppsHotkeyBox.Items) if ((string)i.Content == S.AllAppsHotkey) AllAppsHotkeyBox.SelectedItem = i;
        foreach (var (box, value) in new[] { (HotTL, S.HotCornerTopLeft), (HotTR, S.HotCornerTopRight), (HotBL, S.HotCornerBottomLeft), (HotBR, S.HotCornerBottomRight) })
            FillHotCorner(box, value);
        TransparencyWarning.Visibility = Backdrop.SystemTransparencyEnabled ? Visibility.Collapsed : Visibility.Visible;

        _loading = false;
    }

    private void WireEvents()
    {
        void Bool(ToggleButton box, Action<bool> set) => box.Click += (_, _) => { set(box.IsChecked == true); Changed(); };

        Bool(StartWithWindows, v => S.StartWithWindows = v);
        Bool(HideTaskbar, v => S.HideTaskbar = v);
        Bool(ShakeToFindCursor, v => S.ShakeToFindCursor = v);
        Bool(QuickLookBox, v => S.QuickLook = v);
        Bool(AppSwitcherBox, v => S.MacAppSwitcher = v);
        Bool(ActivityMonitorBox, v => S.ActivityMonitorForTaskManager = v);
        Bool(ScreenshotBox, v => S.ScreenshotTool = v);
        Bool(FinderBox, v => S.FinderOnWinE = v);
        Bool(FoldersInFinderBox, v => S.FoldersInFinder = v);
        Bool(WindowButtonsBox, v => { S.WindowControlsEnabled = v; WindowButtonsInAppBox.IsEnabled = v; WindowAnimationsBox.IsEnabled = v; ExcludedAppsPanel.IsEnabled = v; });
        Bool(WindowAnimationsBox, v => S.WindowAnimations = v);
        Bool(WindowButtonsInAppBox, v => S.InjectWindowControls = v);
        Bool(MacContextMenuBox, v => S.MacContextMenu = v);
        Bool(ReplaceStartMenu, v => S.ReplaceStartMenu = v);
        Bool(AutoCheckUpdates, v => S.AutoCheckUpdates = v);
        Bool(UseBlur, v => S.UseBlur = v);
        TerminalShellBox.SelectionChanged += (_, _) =>
        {
            if (_loading || TerminalShellBox.SelectedItem is not ComboBoxItem item) return;
            S.TerminalShell = item.Tag as string ?? "";
            Changed();
        };
        Bool(TerminalDropdown, v => S.TerminalDropdown = v);
        Bool(TerminalDropdownAutoHide, v => S.TerminalDropdownAutoHide = v);
        TerminalOpacity.ValueChanged += (_, e) => { if (_loading) return; S.TerminalOpacity = (int)Math.Round(e.NewValue); Changed(); };
        Bool(MenuBarEnabled, v => S.MenuBarEnabled = v);
        Bool(MenuBarAllDisplays, v => S.MenuBarAllDisplays = v);
        Bool(MenuBarAutoHide, v => S.MenuBarAutoHide = v);
        MenuBarRevealDelay.ValueChanged += (_, e) => { if (_loading) return; S.MenuBarRevealDelayMs = (int)Math.Round(e.NewValue); Changed(); };
        MenuBarCornerIgnore.ValueChanged += (_, e) => { if (_loading) return; S.MenuBarCornerIgnoreWidth = (int)Math.Round(e.NewValue); Changed(); };
        Bool(ClockShowDate, v => S.ClockShowDate = v);
        Bool(ClockShowSeconds, v => S.ClockShowSeconds = v);
        Bool(Clock24Hour, v => S.Clock24Hour = v);
        Bool(ClockCentered, v => S.ClockCentered = v);
        ClockFormatBox.TextChanged += (_, _) => { UpdateClockFormatPreview(); if (_loading) return; S.ClockFormat = ClockFormatBox.Text.Trim(); Changed(); };
        WeatherUnitsBox.SelectionChanged += (_, _) =>
        {
            if (_loading || WeatherUnitsBox.SelectedItem is not ComboBoxItem item) return;
            S.WeatherUnits = item.Tag as string ?? "Auto";
            Changed();
        };
        Bool(ShowBatteryPercent, v => S.ShowBatteryPercent = v);
        ExternalStatusItemsBox.Click += (_, _) => { if (ExternalStatusItemsBox.IsChecked == true) MenuBar.MenuBarWindow.EnsureSampleFile(); };
        ExternalOpenFolderButton.Click += (_, _) => MenuBar.MenuBarWindow.OpenExternalItemsFolder();
        ExternalExampleButton.Click += (_, _) => MenuBar.MenuBarWindow.OpenExternalItemsFolder(MenuBar.MenuBarWindow.CreateExampleScript());
        Bool(ExternalStatusItemsBox, v => S.ExternalStatusItems = v);
        Bool(ClipboardHistoryBox, v => S.ClipboardHistory = v);
        Bool(ClipboardImagesBox, v => S.ClipboardImages = v);
        Bool(MenuBarShowNotifications, v => S.MenuBarShowNotifications = v);
        Bool(CustomNotifications, v => S.CustomNotifications = v);
        Bool(NotificationSonoma, v => S.NotificationStyle = v ? "Sonoma" : "BigSur");
        Bool(MenuBarShowDisks, v => S.MenuBarShowDisks = v);
        Bool(MenuBarShowInputSource, v => S.MenuBarShowInputSource = v);
        Bool(MenuBarShowBrightness, v => S.MenuBarShowBrightness = v);
        Bool(MenuBarShowPrivacy, v => S.MenuBarShowPrivacy = v);
        IconStyleBox.SelectionChanged += async (_, _) =>
        {
            if (_loading || IconStyleBox.SelectedItem is not ComboBoxItem item) return;
            S.IconStyle = (string)item.Tag;
            // Choosing a style for everything also sets every app back to it: earlier per-app choices and hand-picked icons are dropped.
            S.IconStyleOverrides = new();
            S.MacIconOverrides = new();
            IconStyleStatus.Text = "";
            if (S.IconStyle is IconStyles.WhiteSur or IconStyles.Mixed)
            {
                try
                {
                    if (AppCatalog.Instance.Apps.Count == 0) await AppCatalog.Instance.LoadAsync();
                    bool done = false;
                    var (found, total) = await WhiteSurIcons.BuildAllAsync(new Progress<string>(m => { if (!done) IconStyleStatus.Text = m; }));
                    done = true;
                    IconStyleStatus.Text = Loc.F("{0} of {1} apps have a WhiteSur icon; the rest got a Big Sur tile.", found, total);
                }
                catch (Exception ex) { IconStyleStatus.Text = Loc.F("Could not get the WhiteSur icons: {0}", ex.Message); }
            }
            Native.ShellIcons.InvalidateAll();
            SettingsStore.Save(raiseEvent: false);
            MacIcons.RaiseChanged();
        };
        Bool(MacIconsEnabledBox, v => { S.MacIconsEnabled = v; RefreshMacIcons(); });
        void KeepIconsKey() { string key = MacIconsKeyBox.Password.Trim(); if (!_loading && key != (S.MacIconsApiKey ?? "")) { S.MacIconsApiKey = key; Changed(); } }
        MacIconsKeyBox.LostKeyboardFocus += (_, _) => KeepIconsKey();
        MacIconsKeyBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) KeepIconsKey(); };
        Closing += (_, _) => KeepIconsKey();
        Bool(DockEnabled, v => S.DockEnabled = v);
        Bool(DockAllDisplays, v => S.DockAllDisplays = v);
        Bool(DockMagnification, v => S.DockMagnification = v);
        Bool(DockAutoHide, v => S.DockAutoHide = v);
        Bool(DockShowRunningApps, v => S.DockShowRunningApps = v);
        Bool(DockBadgesBox, v => S.DockBadges = v);
        Bool(DockMinimizedBox, v => S.DockMinimizedWindows = v);
        Bool(WindowNumberShortcuts, v => S.WindowNumberShortcuts = v);
        Bool(VirtualDesktopShortcuts, v => S.VirtualDesktopShortcuts = v);
        Bool(LauncherEnabled, v => S.LauncherEnabled = v);
        Bool(LauncherSearchFiles, v => S.LauncherSearchFiles = v);
        Bool(DockShowAllApps, v => S.DockShowAllApps = v);
        Bool(DockShowMissionControl, v => S.DockShowMissionControl = v);
        LanguageBox.SelectionChanged += (_, _) =>
        {
            if (_loading || LanguageBox.SelectedItem is not ComboBoxItem item) return;
            S.AppLanguage = (string)item.Tag;
            Changed();
            LanguageRestart.Visibility = Visibility.Visible;
        };
        Bool(AllAppsFoldersFirst, v => S.AllAppsFoldersFirst = v);
        Bool(ShelfEnabledBox, v => S.ShelfEnabled = v);
        Bool(ShelfEdgeTabBox, v => S.ShelfEdgeTab = v);
        Bool(WidgetsEnabledBox, v => S.WidgetsEnabled = v);
        // Saved when finished, not at every letter: half a name would be looked up as a server.
        void Finished(TextBox box, Func<string> saved, Action<string> set)
        {
            void Save() { if (!_loading && box.Text.Trim() != saved()) { set(box.Text.Trim()); Changed(); } }
            box.LostKeyboardFocus += (_, _) => Save();
            box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Save(); };
            Closing += (_, _) => Save();
        }
        Finished(WeatherCityBox, () => S.WeatherCity ?? "", v => S.WeatherCity = v);
        Finished(ServerHostBox, () => Widgets.ServerWatch.Host, v => S.ServerHost = v);
        Finished(ServerPageBox, () => S.ServerPage ?? "", v => S.ServerPage = v);
        WidgetsResetButton.Click += (_, _) => Widgets.WidgetHost.Instance.ResetPositions();
        Bool(StageStripOnlyAtEdge, v => S.StageStripOnlyAtEdge = v);
        Bool(StageKeepWindows, v => S.StageKeepWindows = v);
        StageManagerEnabled.Click += (_, _) => PearUI.StageManager.StageManager.Instance.SetEnabled(StageManagerEnabled.IsChecked == true);
        AllAppsHotkeyBox.SelectionChanged += (_, _) =>
        {
            if (_loading || AllAppsHotkeyBox.SelectedItem is not ComboBoxItem item) return;
            S.AllAppsHotkey = (string)item.Content;
            Changed();
        };
        HotTL.SelectionChanged += (_, _) => HotCornerPicked(HotTL, () => S.HotCornerTopLeft, v => S.HotCornerTopLeft = v);
        HotTR.SelectionChanged += (_, _) => HotCornerPicked(HotTR, () => S.HotCornerTopRight, v => S.HotCornerTopRight = v);
        HotBL.SelectionChanged += (_, _) => HotCornerPicked(HotBL, () => S.HotCornerBottomLeft, v => S.HotCornerBottomLeft = v);
        HotBR.SelectionChanged += (_, _) => HotCornerPicked(HotBR, () => S.HotCornerBottomRight, v => S.HotCornerBottomRight = v);

        ThemeBox.SelectionChanged += (_, _) => { if (_loading) return; S.Theme = ThemeBox.SelectedIndex switch { 1 => "Light", 2 => "Dark", _ => "System" }; Changed(); };
        EfficiencyModeBox.SelectionChanged += (_, _) =>
        {
            if (_loading || EfficiencyModeBox.SelectedItem is not ComboBoxItem item) return;
            S.EfficiencyMode = item.Tag as string ?? "Auto";
            Changed();
        };
        AccentBox.SelectionChanged += (_, _) => { if (_loading) return; S.Accent = AccentBox.SelectedItem as string ?? "System"; Changed(); };
        HotkeyBox.SelectionChanged += (_, _) =>
        {
            if (_loading || HotkeyBox.SelectedItem is not ComboBoxItem item) return;
            S.LauncherHotkey = (string)item.Content;
            Changed();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                HotkeyError.Visibility = App.Instance.LauncherHotkeyOk ? Visibility.Collapsed : Visibility.Visible);
        };
        DockIconSize.ValueChanged += (_, e) => { if (_loading) return; S.DockIconSize = e.NewValue; Changed(); };
        DockCornerRadius.ValueChanged += (_, e) => { if (_loading) return; S.DockCornerRadius = Math.Round(e.NewValue); Changed(); };
        DockMagnifiedSize.ValueChanged += (_, e) => { if (_loading) return; S.DockMagnifiedSize = e.NewValue; Changed(); };
    }

    private void UpdateClockFormatPreview()
    {
        string f = ClockFormatBox.Text.Trim();
        if (f.Length == 0) { ClockFormatPreview.Text = ""; return; }
        try { ClockFormatPreview.Text = Loc.T("Preview") + ": " + DateTime.Now.ToString(f.Length == 1 ? "%" + f : f, System.Globalization.CultureInfo.CurrentCulture); }
        catch (FormatException) { ClockFormatPreview.Text = Loc.T("Not a valid format"); }
    }

    private void Changed()
    {
        if (_loading) return;
        _saveDebounce.Stop();
        _saveDebounce.Start();
    }

    /// <summary>The shells found on this PC, so the terminal's starting shell can be chosen.</summary>
}
