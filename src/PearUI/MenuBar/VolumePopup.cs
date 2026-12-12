using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearUI.Native;
using PearUI.Shell;

namespace PearUI.MenuBar;

/// <summary>Sound popup: a volume slider (its speaker is the mute switch), the outputs and the apps.</summary>
public sealed class VolumePopup : BarPopup
{
    private readonly PillSlider _slider = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly SoundSlider _sound;

    private readonly StackPanel _apps = new();
    private readonly StackPanel _outputs = new();

    public VolumePopup() : base(320)
    {
        FallbackCornerRadius = 20;
        var title = new TextBlock { Text = "Sound", FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 0, 0, 10) };

        _sound = new SoundSlider(_slider, AudioVolume.GetVolume, AudioVolume.SetVolume, AudioVolume.GetMute, AudioVolume.SetMute);

        var root = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
        root.Children.Add(title);
        root.Children.Add(_slider);
        root.Children.Add(_outputs);
        root.Children.Add(_apps);
        Content = root;
        Refresh();
        BuildOutputs();
        BuildApps();
        if (AudioVolume.GetVolume() < 0 || AudioVolume.GetOutputs().Count == 0) _ = RetryWhileReshuffling();
    }

    /// <summary>Windows briefly has no answer while it reshuffles audio devices (plugging in earphones, switching output): ask again a few times so the popup does not stay stuck on "muted".</summary>
    private async Task RetryWhileReshuffling()
    {
        foreach (int wait in new[] { 150, 400, 900, 2000 })
        {
            await Task.Delay(wait);
            if (!IsVisible) return;
            if (AudioVolume.GetVolume() < 0) continue;
            Refresh();
            BuildOutputs();
            BuildApps();
            return;
        }
    }

    /// <summary>The playback devices (speakers, headset...): click one to make it the default.</summary>
    private void BuildOutputs()
    {
        _outputs.Children.Clear();
        var devices = AudioVolume.GetOutputs();
        if (devices.Count < 2) return;   // nothing to choose between
        _outputs.Children.Add(new TextBlock { Text = Core.Loc.T("Output"), FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 16, 0, 6) });
        foreach (var d in devices)
        {
            var device = d;
            var check = new TextBlock { Text = device.IsDefault ? "\uE73E" : "", Width = 18, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            check.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
            var name = new TextBlock { Text = device.Name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var line = new DockPanel();
            DockPanel.SetDock(check, System.Windows.Controls.Dock.Left);
            line.Children.Add(check);
            line.Children.Add(name);
            var item = new Border { Padding = new Thickness(6, 5, 6, 5), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, Background = System.Windows.Media.Brushes.Transparent, Child = line, ToolTip = device.Name };
            item.MouseEnter += (_, _) => item.SetResourceReference(Border.BackgroundProperty, "Brush.Track");
            item.MouseLeave += (_, _) => { item.ClearValue(Border.BackgroundProperty); item.Background = System.Windows.Media.Brushes.Transparent; };
            item.MouseLeftButtonUp += (_, _) =>
            {
                if (!device.IsDefault) AudioVolume.SetDefaultOutput(device.Id);
                Refresh();
                BuildOutputs();
                BuildApps();
            };
            _outputs.Children.Add(item);
        }
    }

    /// <summary>The volume mixer: one slider per app that has an audio session.</summary>
    private void BuildApps()
    {
        _apps.Children.Clear();
        var sessions = AppAudio.GetSessions();
        _apps.Children.Add(new TextBlock { Text = "Apps", FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 16, 0, 8) });
        if (sessions.Count == 0)
        {
            _apps.Children.Add(new TextBlock { Text = "No apps are playing sound", Opacity = 0.5, FontSize = 12 });
            return;
        }
        foreach (var s in sessions)
        {
            var session = s;
            var icon = new Image { Width = 22, Height = 22, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            if (session.ExePath != null) ShellIcons.LoadInto(icon, session.ExePath, 48);
            var name = new TextBlock { Text = session.Name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 4) };
            var slider = new PillSlider();
            _ = new SoundSlider(slider, () => session.Volume, (v, unmute) => { if (unmute) session.Volume = v; else session.SetVolumeQuietly(v); }, () => session.Muted, m => session.Muted = m);

            var col = new StackPanel();
            col.Children.Add(name);
            col.Children.Add(slider);
            var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(icon);
            Grid.SetColumn(col, 1);
            row.Children.Add(col);
            _apps.Children.Add(row);
        }
    }

    private void Refresh() => _sound.Refresh();
}
