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

/// <summary>Support, contributors, and more apps by the developer.</summary>
public partial class SettingsWindow
{
    // ---------- support and contributors ----------
    private bool _supportLoaded;

    private void SupportLink_Click(object sender, RoutedEventArgs e)
    {
        string url = sender == StarButton ? ProjectInfo.RepoUrl
            : sender == IssuesButton ? Updater.IssuesUrl
            : sender == ContributeButton ? ForkVersion.RepoUrl + "/blob/main/CONTRIBUTING.md"
            : sender == AllContributorsButton ? ProjectInfo.RepoUrl + "/graphs/contributors"
            : (sender as FrameworkElement)?.Tag as string;
        if (!string.IsNullOrEmpty(url) && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps) Core.Launch.Open(u.AbsoluteUri);
    }

    // ---------- more apps by the developer ----------
    private bool _otherAppsShown;

    /// <summary>Shows the built-in list at once, then swaps in the newer list from the repository if there is one.</summary>
    private async Task LoadOtherAppsAsync()
    {
        if (_otherAppsShown) return;
        _otherAppsShown = true;
        FillOtherApps(ProjectInfo.BuiltInApps());
        try
        {
            var latest = await ProjectInfo.GetOtherAppsAsync();
            if (latest.Count > 0) FillOtherApps(latest);
        }
        catch { }
    }

    private void FillOtherApps(List<OtherApp> apps)
    {
        OtherAppsPanel.Children.Clear();
        foreach (var app in apps) OtherAppsPanel.Children.Add(MakeAppCard(app));
    }

    private FrameworkElement MakeAppCard(OtherApp app)
    {
        // icon: a rounded tile with the app's picture (a glyph until it loads, or if it can't)
        var photo = new ImageBrush { Stretch = Stretch.Uniform };
        var tile = new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top, Background = photo, ClipToBounds = true };
        var fallback = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 };
        var frame = new Grid { Width = 52, Height = 52, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        var plate = new Border { CornerRadius = new CornerRadius(12) };
        plate.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        frame.Children.Add(plate);
        frame.Children.Add(fallback);
        frame.Children.Add(tile);
        _ = LoadAppIconAsync(app.Icon, photo, fallback);

        var name = new TextBlock { Text = app.Name, FontSize = 14, FontWeight = FontWeights.SemiBold };
        var platforms = new TextBlock { Text = app.Platforms, Style = (Style)FindResource("Hint"), FontSize = 11, Margin = new Thickness(0, 1, 0, 0) };
        var tagline = new TextBlock { Text = app.Tagline, Style = (Style)FindResource("Hint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 8) };
        var links = new WrapPanel();
        foreach (var link in app.Links)
        {
            var b = new Button { Content = link.Title, Style = (Style)FindResource("FlatButton"), Margin = new Thickness(0, 0, 6, 6), Tag = link.Url, FontSize = 12 };
            b.Click += SupportLink_Click;
            links.Children.Add(b);
        }

        var text = new StackPanel();
        text.Children.Add(name); text.Children.Add(platforms); text.Children.Add(tagline); text.Children.Add(links);
        var row = new Grid { Margin = new Thickness(6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        row.Children.Add(frame);
        row.Children.Add(text);

        var card = new Border { Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(8), CornerRadius = new CornerRadius(12), Child = row };
        card.SetResourceReference(Border.BorderBrushProperty, "Brush.Separator");
        card.BorderThickness = new Thickness(1);
        return card;
    }

    private static async Task LoadAppIconAsync(string url, ImageBrush target, UIElement fallback)
    {
        if (string.IsNullOrEmpty(url)) return;
        var bytes = await ProjectInfo.GetImageAsync(url);
        if (bytes == null) return;
        try
        {
            var img = new System.Windows.Media.Imaging.BitmapImage();
            img.BeginInit();
            img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            img.DecodePixelWidth = 160;   // the pictures are up to 1024 px: keep only what is needed
            img.StreamSource = new MemoryStream(bytes);
            img.EndInit();
            img.Freeze();
            target.ImageSource = img;
            fallback.Visibility = Visibility.Collapsed;
        }
        catch { }
    }

    private void CopyUpi_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(ProjectInfo.UpiId); UpiCopied.Text = "Copied"; }
        catch { UpiCopied.Text = "Couldn't copy"; }
    }

    /// <summary>The UPI QR code is drawn here on this PC, so no outside service sees it.</summary>
    private void ShowUpiQr()
    {
        UpiIdText.Text = ProjectInfo.UpiId;
        try
        {
            using var generator = new QRCoder.QRCodeGenerator();
            using var data = generator.CreateQrCode(ProjectInfo.UpiPayload, QRCoder.QRCodeGenerator.ECCLevel.M);
            var png = new QRCoder.PngByteQRCode(data).GetGraphic(10, new byte[] { 0, 0, 0, 255 }, new byte[] { 255, 255, 255, 255 }, drawQuietZones: true);
            var img = new System.Windows.Media.Imaging.BitmapImage();
            img.BeginInit();
            img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            img.StreamSource = new MemoryStream(png);
            img.EndInit();
            img.Freeze();
            UpiQr.Source = img;
        }
        catch { }
    }

    /// <summary>Fills the Support page the first time it is opened: the funding links and the contributors, both from GitHub.</summary>
    private async Task LoadSupportAsync()
    {
        if (_supportLoaded) return;
        _supportLoaded = true;
        ShowUpiQr();
        SupportStatus.Text = "Loading…";
        ContributorsStatus.Text = "Loading…";

        try
        {
            var links = await ProjectInfo.GetFundingAsync();
            SupportLinks.Children.Clear();
            bool first = true;
            foreach (var link in links)
            {
                var b = new Button { Content = first ? "♥  " + link.Title : link.Title, Margin = new Thickness(0, 0, 8, 8), Tag = link.Url };
                b.Style = (Style)FindResource(first ? "AccentButton" : "FlatButton");
                b.Click += SupportLink_Click;
                SupportLinks.Children.Add(b);
                first = false;
            }
            SupportStatus.Text = "";
        }
        catch { SupportStatus.Text = "Couldn't load the support links. Check your connection and reopen this page."; _supportLoaded = false; }

        try
        {
            var people = await ProjectInfo.GetContributorsAsync();
            ContributorsPanel.Children.Clear();
            foreach (var c in people) ContributorsPanel.Children.Add(MakeContributorTile(c));
            ContributorsStatus.Text = people.Count == 0 ? "No contributors to show yet. Be the first!" : "";
        }
        catch { ContributorsStatus.Text = "Couldn't load the contributors. Check your connection and reopen this page."; _supportLoaded = false; }
    }

    private FrameworkElement MakeContributorTile(Contributor c)
    {
        var photo = new ImageBrush { Stretch = Stretch.UniformToFill };
        var avatar = new System.Windows.Shapes.Ellipse { Width = 56, Height = 56, Fill = photo, HorizontalAlignment = HorizontalAlignment.Center };
        avatar.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Brush.Separator");
        avatar.StrokeThickness = 1;

        var name = new TextBlock { Text = c.Login, FontWeight = FontWeights.SemiBold, FontSize = 12.5, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 8, 0, 0) };
        var count = new TextBlock { Text = c.Contributions == 1 ? "1 contribution" : c.Contributions + " contributions", Style = (Style)FindResource("Hint"), TextAlignment = TextAlignment.Center, FontSize = 11 };

        var stack = new StackPanel();
        stack.Children.Add(avatar); stack.Children.Add(name); stack.Children.Add(count);
        var tile = new Border { Width = 132, Padding = new Thickness(6, 10, 6, 10), Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand, Child = stack, ToolTip = c.ProfileUrl };
        tile.MouseEnter += (_, _) => tile.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        tile.MouseLeave += (_, _) => tile.Background = Brushes.Transparent;
        tile.MouseLeftButtonUp += (_, _) =>
        {
            if (Uri.TryCreate(c.ProfileUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps) Core.Launch.Open(u.AbsoluteUri);
        };

        _ = LoadAvatarAsync(c, photo);
        return tile;
    }

    private static async Task LoadAvatarAsync(Contributor c, ImageBrush target)
    {
        var bytes = await ProjectInfo.GetAvatarAsync(c);
        if (bytes == null) return;
        try
        {
            var img = new System.Windows.Media.Imaging.BitmapImage();
            img.BeginInit();
            img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            img.StreamSource = new MemoryStream(bytes);
            img.EndInit();
            img.Freeze();
            target.ImageSource = img;
        }
        catch { }
    }
}
