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

/// <summary>The apps pinned to the Dock.</summary>
public partial class SettingsWindow
{
    // ---------- pinned apps ----------
    public void ReloadPins()
    {
        var selected = (PinnedList.SelectedItem as PinRow)?.Pin;
        _pins.Clear();
        foreach (var p in S.PinnedApps)
        {
            var row = new PinRow { Pin = p };
            _pins.Add(row);
            ShellIcons.GetAsync(AppCatalog.Instance.IconFor(p.Target), 48).ContinueWith(t => row.Icon = t.Result,
                TaskScheduler.FromCurrentSynchronizationContext());
            if (p == selected) PinnedList.SelectedItem = row;
        }
    }

    private void PinsChanged()
    {
        SettingsStore.Save();
        ReloadPins();
    }

    private void MovePin(int delta)
    {
        if (PinnedList.SelectedItem is not PinRow row) return;
        int i = S.PinnedApps.IndexOf(row.Pin), j = i + delta;
        if (i < 0 || j < 0 || j >= S.PinnedApps.Count) return;
        (S.PinnedApps[i], S.PinnedApps[j]) = (S.PinnedApps[j], S.PinnedApps[i]);
        PinsChanged();
    }

    private void PinUp_Click(object sender, RoutedEventArgs e) => MovePin(-1);
    private void PinDown_Click(object sender, RoutedEventArgs e) => MovePin(1);

    private void PinRemove_Click(object sender, RoutedEventArgs e)
    {
        if (PinnedList.SelectedItem is not PinRow row) return;
        S.PinnedApps.Remove(row.Pin);
        PinsChanged();
    }

    private async void PinBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (await Pick.File("Add a program to the Dock", "Programs and shortcuts|*.exe;*.lnk;*.appref-ms;*.bat;*.cmd|All files|*.*",
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) is not { } path) return;
        string name = await Task.Run(() =>
        {
            try { if (System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() is { Length: > 0 } said) return said; } catch { }
            return Path.GetFileNameWithoutExtension(path);
        });
        S.PinnedApps.Add(new PinnedApp
        {
            Name = name, Target = path,
            ExePath = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path : null,
        });
        PinsChanged();
    }

    private void PinAdd_Click(object sender, RoutedEventArgs e)
    {
        var entry = AllApps.SelectedItem as AppEntry
                    ?? AppCatalog.Instance.Apps.FirstOrDefault(a => a.Name.Equals(AllApps.Text, StringComparison.CurrentCultureIgnoreCase));
        if (entry == null) return;
        if (S.PinnedApps.Any(p => p.Target.Equals(entry.Target, StringComparison.OrdinalIgnoreCase))) return;
        S.PinnedApps.Add(new PinnedApp { Name = entry.Name, Target = entry.Target, ExePath = entry.ExePath });
        PinsChanged();
    }

    private void PinReset_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Replace the apps in the Dock with the default set?", "Reset Dock",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        S.PinnedApps = null;
        SettingsStore.Save(raiseEvent: false);
        SettingsStore.Load(); // recreates the defaults
        SettingsStore.Save();
        ReloadPins();
        if (_builtPages.Contains("Shortcuts")) BuildShortcuts();     // its rows held the settings from before the reload: changes to them went nowhere
    }
}
