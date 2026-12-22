using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Actions;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Themes;

namespace PearUI.Finder;

/// <summary>The sidebar: Favorites, drives and cloud folders.</summary>
internal sealed partial class FinderWindow
{
    // ---------------------------------------------------------------- the sidebar
    private UIElement BuildSidebar()
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _sidebar, Margin = new Thickness(0, SidebarTop - SidebarInset, 0, 8) };
        if (_rightToLeft) scroll.FlowDirection = FlowDirection.RightToLeft;
        BuildSidebarRows();
        return scroll;
    }

    /// <param name="ask">Ask the drives again; without it, what they said last is drawn.</param>
    private void BuildSidebarRows(bool ask = true)
    {
        _sidebar.Children.Clear();
        _sidebarRows.Clear();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string Known(Environment.SpecialFolder f, string fallback) { var p = Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify); return string.IsNullOrEmpty(p) ? Path.Combine(home, fallback) : p; }

        Section("Favorites");
        Row(Path.GetFileName(home.TrimEnd('\\')), home, "");
        Row("Desktop", Known(Environment.SpecialFolder.DesktopDirectory, "Desktop"), "");
        Row("Documents", Known(Environment.SpecialFolder.MyDocuments, "Documents"), "");
        Row("Downloads", DownloadsFolder.Path, "");
        Row("Pictures", Known(Environment.SpecialFolder.MyPictures, "Pictures"), "");
        Row("Music", Known(Environment.SpecialFolder.MyMusic, "Music"), "");
        Row("Videos", Known(Environment.SpecialFolder.MyVideos, "Videos"), "");

        if (ask)
        {
            CloudFolders.Look();
            _ = Drives.Refresh();
        }
        _sidebarKey = SidebarKey();
        // Only what is known by now. The answers that are still to come bring this here again: see OnAnswers.
        string cloud = CloudFolders.Personal();
        bool oneDrive = cloud != null && Places.There(cloud) != false;
        var google = Drives.Google();
        var work = CloudFolders.Shown();
        if (oneDrive || google.Count > 0 || work.Count > 0) Section("Cloud");
        if (oneDrive) { Row("OneDrive", cloud, ""); Dim(cloud, Places.Waiting(cloud), Places.Late(cloud)); }
        foreach (var w in work)
        {
            Row(w.Name, w.Path, "");
            var take = new MenuItem { Header = Loc.T("Remove from Cloud") };
            take.Click += (_, _) => CloudFolders.Remove(w);
            _sidebarRows[^1].Row.ContextMenu = new ContextMenu { Items = { take } };
            _sidebarRows[^1].Row.ToolTip = w.Path;
            Dim(w.Path, Places.Waiting(w.Path), Places.Late(w.Path));
        }
        foreach (var g in google)
        {
            Row(g.Name, g.Drive.Facts.Inside, "");
            _sidebarRows[^1].Row.ToolTip = g.Drive.Facts.Account;
            Dim(g.Drive.Root, g.Drive.Waiting, g.Drive.Late);
        }

        Section("Locations");
        Row("This PC", ThisPc, "");
        foreach (var d in SidebarDrives())
        {
            Row(d.Name, d.Root, d.Facts?.Type == DriveType.Removable ? "" : "");
            Dim(d.Root, d.Waiting, d.Late);
        }
        Row("Recycle Bin", TrashPath, "");
        AddSidebarTags();
        WireSidebar();
        UpdateSidebarSelection();
    }

    private void Section(string title)
    {
        var t = new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeights.SemiBold, Opacity = 0.5, Margin = new Thickness(18, _sidebar.Children.Count == 0 ? 6 : 16, 8, 4) };
        _sidebar.Children.Add(t);
    }

    private void Row(string label, string path, string glyph, Action click = null)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 15, Width = 22, FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center, Foreground = AccentInk };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
        var text = new TextBlock { Text = label, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(icon);
        line.Children.Add(text);
        var row = new Border { Child = line, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(6, 1, 6, 1), Background = Brushes.Transparent, Cursor = Cursors.Hand, Tag = "nodrag" };
        row.MouseEnter += (_, _) => { if (!IsCurrent(path)) row.Background = InkBrush(0.07); };
        row.MouseLeave += (_, _) => { if (!IsCurrent(path)) row.Background = Brushes.Transparent; };
        row.MouseLeftButtonUp += (_, _) => { if (click != null) click(); else NavigateTo(path); };
        if (path == TrashPath)
        {
            row.AllowDrop = true;
            row.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
            row.Drop += async (_, e) =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
                try
                {
                    await FileOps.RecycleAsync(files);
                    AfterTrash(files);
                }
                catch (Exception quiet) { ErrorLog.Note(quiet); }
                Reload();
            };
        }
        _sidebar.Children.Add(row);
        if (path != null) _sidebarRows.Add((row, path, icon));
    }

    private bool IsCurrent(string path) => path != null && string.Equals(path.TrimEnd('\\'), _path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private void UpdateSidebarSelection()
    {
        foreach (var (row, path, _) in _sidebarRows)
            row.Background = IsCurrent(path) ? InkBrush(0.13) : Brushes.Transparent;
    }
}
