using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>The quiet line above the files of the Downloads folder: at most once a week, only when there is something to suggest and only when switched on.</summary>
internal sealed partial class FinderWindow
{
    private static readonly TimeSpan TidyEvery = TimeSpan.FromDays(7);
    private const int TidyLookAgain = 60 * 60 * 1000;   // nothing found: not looked for again with every change in the folder

    private readonly TextBlock _tidyText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private Border _tidyStrip;
    private long _tidyLooked = -TidyLookAgain;
    private bool _tidyLooking;

    private Border BuildTidyStrip()
    {
        var review = new TextBlock { Text = Loc.T("Review…"), FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Cursor = Cursors.Hand, Tag = "nodrag" };
        review.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Accent");
        review.MouseLeftButtonUp += (_, e) => { HideTidy(); TidyWindow.Open(); e.Handled = true; };
        var close = new TextBlock { Text = "\uE711", FontSize = 10, Opacity = 0.6, Padding = new Thickness(8, 4, 2, 4), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = Loc.T("Close"), Tag = "nodrag" };
        close.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
        close.MouseLeftButtonUp += (_, e) => { HideTidy(); e.Handled = true; };
        var line = new DockPanel();
        DockPanel.SetDock(close, System.Windows.Controls.Dock.Right);
        DockPanel.SetDock(review, System.Windows.Controls.Dock.Right);
        line.Children.Add(close);
        line.Children.Add(review);
        line.Children.Add(_tidyText);
        return _tidyStrip = new Border { Child = line, CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 5, 8, 5), Margin = new Thickness(12, 2, 12, 6), Background = new SolidColorBrush(Color.FromArgb(0x1E, 0x80, 0x80, 0x80)), Visibility = Visibility.Collapsed };
    }

    private void HideTidy() { if (_tidyStrip != null) _tidyStrip.Visibility = Visibility.Collapsed; }

    /// <summary>Another place is on show, or it was switched off.</summary>
    private void KeepTidy() { if (_tidyStrip?.Visibility == Visibility.Visible && (!SettingsStore.Current.FinderTidySuggest || !Same(_path, DownloadsFolder.Path))) HideTidy(); }

    /// <summary>The files are on screen: looks, in the background, whether there is something to suggest.</summary>
    private async void SuggestTidy()
    {
        var s = SettingsStore.Current;
        if (!s.FinderTidySuggest || _tidyLooking || !IsVisible || Environment.TickCount64 - _tidyLooked < TidyLookAgain) return;
        if ((DateTime.UtcNow - s.FinderTidyOffered).Duration() < TidyEvery || !Same(_path, DownloadsFolder.Path)) return;
        string path = _path, to = s.FinderTidyFolder;
        _tidyLooking = true;
        try
        {
            var found = await Disk.Ask(path, () => CloudFiles.LocalDrive(path) == null ? null : DownloadsTidy.Plan(DownloadsTidy.Read(path), DateTime.UtcNow, to), () => _instance == this);
            _tidyLooked = Environment.TickCount64;
            if (found is not { Count: > 0 }) return;
            if (_instance != this || !IsVisible || !Same(_path, path) || !SettingsStore.Current.FinderTidySuggest) { _tidyLooked = -TidyLookAgain; return; }   // not shown, so not offered
            _tidyText.Text = found.Count == 1 ? Loc.F("1 old download, {0}.", Bytes(found[0].Entry.Size)) : Loc.F("{0} old downloads, {1}.", found.Count, Bytes(found.Sum(i => i.Entry.Size)));
            _tidyStrip.Visibility = Visibility.Visible;
            SettingsStore.Current.FinderTidyOffered = DateTime.UtcNow;
            SettingsStore.Save(raiseEvent: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _tidyLooked = Environment.TickCount64; }
        catch (Exception ex) { _tidyLooked = Environment.TickCount64; ErrorLog.Note(ex); }
        finally { _tidyLooking = false; }
    }

    /// <summary>Files were moved from outside this window: their tags go along, and renames from before can't be stepped back over it.</summary>
    internal static void Followed(List<(string From, string To)> names)
    {
        bool tags = Renames.MoveTags(names);
        if (_instance is not { } finder) { if (tags) FinderTags.Save(); return; }
        finder._undo.Clear();
        if (tags) finder.TagsChanged();
    }
}
