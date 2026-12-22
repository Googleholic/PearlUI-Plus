using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.MenuBar;

/// <summary>What the status items show: battery, network, sound, microphone, camera and the song.</summary>
public partial class MenuBarWindow
{
    private async void UpdateStatus()
    {
        var s = SettingsStore.Current;
        CheckClock();
        NotificationDigest.Focus(StatusFeed.DoNotDisturb);
        ClipboardButton.Visibility = s.ClipboardHistory ? Visibility.Visible : Visibility.Collapsed;
        UpdateExternalItems();

        // More items: notifications, disks, brightness, and the microphone and camera while they are in use.
        NotificationsButton.Visibility = s.MenuBarShowNotifications ? Visibility.Visible : Visibility.Collapsed;
        NotificationsGlyph.Text = StatusFeed.DoNotDisturb ? "\uE7ED" : "\uEA8F";   // a bell, crossed out while Do Not Disturb is on
        DisksButton.Visibility = s.MenuBarShowDisks ? Visibility.Visible : Visibility.Collapsed;
        InputButton.Visibility = s.MenuBarShowInputSource ? Visibility.Visible : Visibility.Collapsed;
        if (s.MenuBarShowInputSource) { if (!_inputTimer.IsEnabled) { _inputTimer.Start(); RefreshInputSource(); } }
        else _inputTimer.Stop();
        BrightnessButton.Visibility = s.MenuBarShowBrightness ? Visibility.Visible : Visibility.Collapsed;
        UpdatePrivacy(s);

        // Battery
        var bat = SystemStatus.GetBattery();
        BatteryButton.Visibility = bat.HasBattery ? Visibility.Visible : Visibility.Collapsed;
        if (bat.HasBattery)
        {
            int idx = Math.Clamp(bat.Percent / 10, 0, 10);
            BatteryGlyph.Text = ((char)((bat.Charging || bat.PluggedIn ? 0xEBAB : 0xEBA0) + idx)).ToString();
            BatteryPercent.Text = s.ShowBatteryPercent ? bat.Percent + "%" : "";
            BatteryPercent.Visibility = s.ShowBatteryPercent ? Visibility.Visible : Visibility.Collapsed;
            BatteryButton.ToolTip = Loc.F(bat.Charging ? "Battery {0}% (charging)" : bat.PluggedIn ? "Battery {0}% (plugged in)" : "Battery {0}%", bat.Percent);
        }

        // Network
        var net = await StatusFeed.NetworkAsync();
        WifiGlyph.Text = net.Connected && !net.IsWifi ? "" : "";
        WifiGlyph.Opacity = net.Connected ? 1 : 0.35;
        WifiButton.ToolTip = net.Connected ? (net.Name ?? Loc.T("Connected")) : Loc.T("Not connected");

        // Bluetooth (only shown while the radio is on)
        BluetoothButton.Visibility = await SystemStatus.GetBluetoothOnCachedAsync() == true
            ? Visibility.Visible : Visibility.Collapsed;

        await UpdateVolumeAsync();

        await UpdateMediaAsync();
        UpdateOverflowButton();
        // The items take another width than when the song's name was last fitted in.
        var widths = (LeftPanel.ActualWidth, RightPanel.ActualWidth);
        if (widths != _fittedFor) { _fittedFor = widths; FitMedia(); }
    }

    private async Task UpdateVolumeAsync()
    {
        var (v, mute) = StatusFeed.VolumeAndMute;
        if (v < 0 && !SoundWatch.Working) { await Task.Delay(150); (v, mute) = AudioVolume.GetVolumeAndMute(); }   // Windows briefly has no answer while it reshuffles audio devices: ask again
        // Once the sound item has shown, it stays: while Windows has no answer (headphones connecting, devices switching) it keeps its last look.
        // It is only hidden on a PC that has never had a sound device.
        if (v >= 0) { _volumeSeen = true; VolumeButton.Visibility = Visibility.Visible; }
        else if (!_volumeSeen) VolumeButton.Visibility = Visibility.Collapsed;
        if (v >= 0) VolumeGlyph.Text = mute ? "" : v <= 0.001 ? "" : v < 0.34 ? "" : v < 0.67 ? "" : "";
        if (v >= 0) VolumeButton.ToolTip = mute ? Loc.T("Muted") : Loc.F("Volume {0}%", (int)Math.Round(v * 100));
    }

    /// <summary>The volume or the mute switch of the sound or the microphones just changed: shown at once.</summary>
    private void OnSoundChanged() => Dispatcher.BeginInvoke(async () =>
    {
        if (!IsVisible) return;
        try { UpdatePrivacy(SettingsStore.Current); await UpdateVolumeAsync(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
    });

    /// <summary>
    /// The song's name is only shown while there is room for it. When the app menus on the left and the items on the right
    /// would run into each other, only the play or pause icon is left.
    /// </summary>
    private void FitMedia()
    {
        try
        {
            FitActivities();
            if (MediaButton.Visibility != Visibility.Visible || ActualWidth <= 0) return;
            MediaText.Visibility = Visibility.Visible;   // measure with the name in place
            var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
            LeftPanel.Measure(inf);
            RightPanel.Measure(inf);
            bool crowded;
            if (SettingsStore.Current.ClockCentered)
            {
                // the song's name gives way first, so the clock can stay in the middle
                double right = RightPanel.DesiredSize.Width;
                if (RightPanel.Children.Contains(ClockButton)) right -= ClockButton.DesiredSize.Width;
                crowded = !ClockPlacement.FitsCentered(ActualWidth, right, CenteredClockWidth);
            }
            else crowded = LeftPanel.DesiredSize.Width + RightPanel.DesiredSize.Width + 40 > ActualWidth;
            MediaText.Visibility = crowded ? Visibility.Collapsed : Visibility.Visible;
            MediaGlyph.Margin = crowded ? new Thickness(0) : new Thickness(0, 0, 6, 0);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    private (double Left, double Right) _fittedFor;
    private (bool There, bool Playing, string Text) _songShown;
    private bool _volumeSeen;
    private bool? _micUsed, _cameraUsed;

    private static readonly Brush MicInUse = Frozen(0xFF, 0x9F, 0x0A), CameraInUse = Frozen(0x30, 0xD1, 0x58);   // orange and green, as on a Mac

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>The microphone shows orange while an app records (and stays while it is muted), the camera green while one uses it.</summary>
    private void UpdatePrivacy(AppSettings s)
    {
        if (!s.MenuBarShowPrivacy) { MicButton.Visibility = CameraButton.Visibility = Visibility.Collapsed; return; }
        var mic = StatusFeed.MicUsers;
        bool muted = StatusFeed.MicMute || PrivacyUsage.AccessOff("microphone");
        MicButton.Visibility = Visibility.Visible;   // always there, so the mute switch can be reached
        InkFor(MicGlyph, mic.Count > 0, MicInUse, ref _micUsed);
        MicGlyph.Text = muted ? "\uF781" : "\uE720";   // a slashed microphone while muted
        MicGlyph.Opacity = 1;
        MicButton.ToolTip = Loc.T(muted ? "Microphone muted" : "Microphone") + (mic.Count > 0 ? " · " + Loc.F("in use by {0}", string.Join(", ", mic)) : "");

        var cam = StatusFeed.CameraUsers;
        bool camOff = PrivacyUsage.AccessOff("webcam");
        CameraButton.Visibility = Visibility.Visible;
        InkFor(CameraGlyph, cam.Count > 0, CameraInUse, ref _cameraUsed);
        CameraSlash.Visibility = camOff ? Visibility.Visible : Visibility.Collapsed;
        CameraGlyph.Opacity = 1;
        CameraButton.ToolTip = Loc.T(camOff ? "Camera off for all apps" : "Camera") + (cam.Count > 0 ? " · " + Loc.F("in use by {0}", string.Join(", ", cam)) : "");
    }

    private static void InkFor(TextBlock glyph, bool used, Brush ink, ref bool? before)
    {
        if (before == used) return;
        before = used;
        if (used) glyph.Foreground = ink; else glyph.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
    }

    /// <summary>Now-playing item; also runs the instant a track or play state changes.</summary>
    private async Task UpdateMediaAsync()
    {
        var media = await StatusFeed.MediaAsync();
        bool there = media != null && !string.IsNullOrWhiteSpace(media.Title);
        var song = (there, there && media.Playing, there ? media.Artist + "\n" + media.Title : null);
        if (song == _songShown) return;
        _songShown = song;
        if (there)
        {
            MediaButton.Visibility = Visibility.Visible;
            MediaGlyph.Text = media.Playing ? "" : "";
            MediaText.Text = string.IsNullOrWhiteSpace(media.Artist) ? media.Title : $"{media.Title} — {media.Artist}";
        }
        else MediaButton.Visibility = Visibility.Collapsed;
        FitMedia();
    }

    private void OnMediaChanged() => Dispatcher.BeginInvoke(async () => { try { await UpdateMediaAsync(); } catch (Exception quiet) { ErrorLog.Note(quiet); } });
}
