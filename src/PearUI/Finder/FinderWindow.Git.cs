using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>The small marks on files git knows as changed. Each has a shape of its own, not only a colour.</summary>
internal static class GitArt
{
    private static readonly ImageSource New = Draw(Color.FromRgb(0x30, 0xB0, 0x50), "M5,1 V9 M1,5 H9", fill: false);
    private static readonly ImageSource Changed = Draw(Color.FromRgb(0xF0, 0x90, 0x10), "M5,0.8 L9.2,5 L5,9.2 L0.8,5 Z", fill: true);
    private static readonly ImageSource Conflict = Draw(Color.FromRgb(0xFF, 0x45, 0x3A), "M5,0.6 L9.6,9.2 H0.4 Z", fill: true);

    public static ImageSource Sign(GitMark mark) => mark switch { GitMark.New => New, GitMark.Changed => Changed, GitMark.Conflict => Conflict, _ => null };

    private static ImageSource Draw(Color colour, string shape, bool fill)
    {
        var brush = new SolidColorBrush(colour);
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 10, 10));   // all of them the same size
            dc.DrawGeometry(fill ? brush : null, fill ? new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), 0.5) : new Pen(brush, 2), Geometry.Parse(shape));
        }
        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }
}

internal sealed partial class FinderItem
{
    private GitMark _git;
    public ImageSource GitSign => GitArt.Sign(_git);
    public Visibility GitVisibility => _git == GitMark.None ? Visibility.Collapsed : Visibility.Visible;
    public string GitTip => _git switch { GitMark.New => Loc.T("New: not in Git yet"), GitMark.Changed => Loc.T("Changed since the last commit"), GitMark.Conflict => Loc.T("Has a merge conflict"), _ => null };

    public void SetGit(GitMark mark)
    {
        if (_git == mark) return;
        _git = mark;
        Tell(nameof(GitSign));
        Tell(nameof(GitVisibility));
        Tell(nameof(GitTip));
    }
}

/// <summary>
/// The branch and the changed files of the repository the shown folder is in. Git is asked once the files are on screen, one question at a
/// time, and again when the folder or the repository's index or HEAD changes.
/// </summary>
internal sealed partial class FinderWindow
{
    private const int GitRest = 500;                    // ms between two questions, and longer for a repository that takes long
    private const int GitSlowRest = 10 * 60 * 1000;     // one that took too long is left alone for a while
    private static readonly ConcurrentDictionary<string, long> GitTooSlow = new(StringComparer.OrdinalIgnoreCase);

    private readonly TextBlock _gitText = new() { FontSize = 11.5, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private Border _gitChip;
    private DispatcherTimer _gitTimer;
    private GitRepo _gitRepo;
    private GitStatus _git;
    private FolderWatch _gitWatch;
    private CancellationTokenSource _gitStop;
    private bool _gitRunning, _gitAgain;
    private long _gitDue;

    private bool GitWanted => _instance == this && IsVisible && SettingsStore.Current.FinderGit && !IsVirtual;

    /// <summary>For the bar at the bottom, before the number of items.</summary>
    private Border BuildGitChip()
    {
        _gitChip = new Border { Child = _gitText, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Visibility = Visibility.Collapsed, Tag = "nodrag", Background = InkBrush(0.07) };
        _gitChip.MouseEnter += (_, _) => _gitChip.Background = InkBrush(0.14);
        _gitChip.MouseLeave += (_, _) => _gitChip.Background = InkBrush(0.07);
        _gitChip.MouseLeftButtonUp += (_, e) => { OpenGitMenu(); e.Handled = true; };
        _gitChip.MouseRightButtonUp += (_, e) => { OpenGitMenu(); e.Handled = true; };
        return _gitChip;
    }

    private void OpenGitMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _gitChip, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var item in GitChoices()) menu.Items.Add(item);
        if (menu.Items.Count > 0) menu.IsOpen = true;
    }

    private IEnumerable<MenuItem> GitChoices()
    {
        if (_git is not { } git) yield break;
        if (git.Web is { } web) yield return Choice("Open on GitHub", () => Launch.Open(web));
        if (!git.Detached && git.Branch.Length > 0) yield return Choice("Copy Branch Name", () => { try { Clipboard.SetText(git.Branch); } catch { } });
    }

    /// <summary>Another place is on show: what was said about a repository goes at once, unless the place is in it too.</summary>
    private void KeepGit()
    {
        if (!GitWanted || _gitRepo != null && !IsInside(_path, _gitRepo.Folder)) LeaveGit();
    }

    private void LeaveGit()
    {
        _gitStop?.Cancel();
        _gitStop = null;
        _gitTimer?.Stop();
        _gitWatch?.Dispose();
        _gitWatch = null;
        if (_gitRepo == null) return;
        _gitRepo = null;
        _git = null;
        PaintGit();
    }

    /// <summary>The files are on screen: marks them with what is known, and asks git again.</summary>
    private void ShowGit()
    {
        KeepGit();
        if (!GitWanted || !_columns && _shownPath != _path) return;
        if (_git != null) PaintGit();
        if (_gitRunning) { _gitAgain = true; return; }
        if (_gitTimer == null)
        {
            _gitTimer = new DispatcherTimer(DispatcherPriority.Background);
            _gitTimer.Tick += (_, _) => { _gitTimer.Stop(); if (GitWanted && (_columns || _shownPath == _path)) ReadGit(); };
        }
        if (_gitTimer.IsEnabled) return;
        _gitTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_gitDue - Environment.TickCount64, 30, 5 * GitRunner.Patience));
        _gitTimer.Start();
    }

    private async void ReadGit()
    {
        string path = _path;
        var stop = _gitStop ??= new CancellationTokenSource();
        _gitRunning = true;
        _gitAgain = false;
        long began = Environment.TickCount64;
        try
        {
            var (repo, exe) = await Disk.Ask(path, () => FindRepo(path), () => !stop.IsCancellationRequested);
            if (stop.IsCancellationRequested) return;
            if (repo == null || exe == null || GitTooSlow.TryGetValue(repo.Folder, out long until) && Environment.TickCount64 < until) { LeaveGit(); return; }
            if (_gitRepo != repo)
            {
                _gitWatch?.Dispose();
                _gitRepo = repo;
                _git = null;
                _gitWatch = new FolderWatch(repo.Git, () => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (_gitRepo == repo) ShowGit(); }), "index", "HEAD");
            }
            began = Environment.TickCount64;
            var (status, tooSlow) = await Task.Run(() => GitRunner.Read(exe, repo, stop.Token));
            if (tooSlow) GitTooSlow[repo.Folder] = Environment.TickCount64 + GitSlowRest;
            if (stop.IsCancellationRequested || _gitRepo != repo) return;
            _git = status;
            PaintGit();
        }
        catch (Exception ex) { ErrorLog.Note(ex); }
        finally
        {
            _gitRunning = false;
            long now = Environment.TickCount64;
            _gitDue = now + Math.Max(GitRest, 5 * (now - began));
            if (_gitAgain) ShowGit();
        }
    }

    /// <summary>Only on this PC, and not in a folder a cloud service looks after: comparing a file there could fetch it. Asks the disk.</summary>
    private static (GitRepo Repo, string Exe) FindRepo(string path)
    {
        try
        {
            if (CloudFiles.LocalDrive(path) == null || GitRepo.Of(path) is not { } repo) return default;
            if (CloudFiles.LocalDrive(repo.Git) == null || CloudFiles.InCloud(repo.Folder) || CloudFiles.InCloud(repo.Git)) return default;
            return (repo, GitRunner.Exe());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
    }

    private void PaintGit()
    {
        string folder = _gitRepo?.Folder.TrimEnd('\\');
        void Mark(FinderItem it) => it.SetGit(_git != null && folder != null && IsInside(it.Path, folder) ? _git.Of(it.Path[folder.Length..]) : GitMark.None);
        foreach (var it in _items) Mark(it);
        foreach (var c in _cols) foreach (var it in c.Items) Mark(it);
        if (_gitChip == null) return;
        _gitChip.Visibility = _git == null ? Visibility.Collapsed : Visibility.Visible;
        if (_git == null) return;
        _gitChip.Background = InkBrush(_gitChip.IsMouseOver ? 0.14 : 0.07);
        _gitText.Text = _git.Count == 0 ? _git.Branch : _git.Branch + "  ·  " + Loc.F("{0} changed", _git.Count);
        _gitChip.ToolTip = _git.Detached ? Loc.F("Not on a branch: commit {0}", _git.Branch) : Loc.F("Git branch: {0}", _git.Branch);
    }
}
