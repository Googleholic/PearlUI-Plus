using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using PearUI.Core;
using PearUI.Native;
using Forms = System.Windows.Forms;

namespace PearUI.Shell;

/// <summary>
/// The Shelf: a place to gather files while you work, like Dropover or Yoink on a Mac. Drag files onto it from anywhere
/// (or onto the thin tab at the right edge of the screen), switch apps, then drag them all out together.
/// It holds links to the files only: it never copies, moves or deletes one. "Remove from Shelf" forgets the link.
/// The list survives restarts in shelf.json next to settings.json.
///
/// Call <see cref="Start"/> once when the feature is on and <see cref="Stop"/> when it goes off or the app exits;
/// <see cref="Toggle"/> is what a shortcut or hot corner calls.
/// </summary>
public static partial class ShelfWindow
{
    private const double PanelWidth = 280, PanelHeight = 420, EdgeMargin = 8;
    private const double TabWidth = 4, TabHeight = 72;

    private static readonly string FilePath = Path.Combine(SettingsStore.Folder, "shelf.json");
    private static ShelfStore _store;
    private static SavedFileState _fileState; // Unreadable: shelf.json is kept as it is for this session (see SavedFile)
    private static ShelfPanel _panel;
    private static EdgeTab _tab;
    private static bool _started;

    /// <summary>Is the Shelf panel on screen?</summary>
    public static bool IsOpen => _panel != null;

    /// <summary>Loads the saved Shelf and, when Settings asks for it, puts the edge tab on the screen. Safe to call twice.</summary>
    public static void Start()
    {
        if (_started) return;
        _started = true;
        EnsureLoaded();
        if (!SettingsStore.Current.ShelfEdgeTab) return;
        _tab = new EdgeTab();
        WindowTracker.Instance.ForegroundChanged += UpdateTab;
        SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
        UpdateTab();
    }

    /// <summary>Saves the Shelf and closes the panel and the edge tab. Start can be called again afterwards (for example after a settings change).</summary>
    public static void Stop()
    {
        WindowTracker.Instance.ForegroundChanged -= UpdateTab;
        SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
        if (_store != null) Save();
        _panel?.CloseShelf();
        _panel = null;
        _tab?.Close();
        _tab = null;
        _started = false;
    }

    /// <summary>
    /// Shows the Shelf at the right edge of the display under the pointer. <paramref name="fromDrag"/> = opened by a drag passing over
    /// the edge tab: the window does not take the focus from the app the files come from, and it goes away again if nothing is dropped.
    /// Otherwise (keyboard, hot corner) it is activated and the list has the keyboard focus.
    /// </summary>
    public static void Show(bool fromDrag = false, bool hover = false)
    {
        EnsureLoaded();
        if (_panel != null)
        {
            if (!fromDrag && !hover) _panel.ActivateAndFocus();
            return;
        }
        var panel = new ShelfPanel(fromDrag, hover);
        _panel = panel;
        panel.Closed += (_, _) => { if (_panel == panel) _panel = null; };
        panel.ShowAtPointer();
    }

    public static void Hide() => _panel?.CloseShelf();

    public static void Toggle()
    {
        if (IsOpen) Hide();
        else Show(false);
    }

    // ===================== the list and its file =====================
    private static void EnsureLoaded()
    {
        if (_store != null) return;
        var store = new ShelfStore(p => File.Exists(p) || Directory.Exists(p));
        _fileState = SavedFile.Load(FilePath, File.Exists, p => store.FromJson(File.ReadAllText(p)));
        _store = store;
    }

    private static void Save()
    {
        // A shelf.json that couldn't be read (locked or damaged) is never replaced by this session's list.
        if (!SavedFile.MayOverwrite(_fileState)) return;
        try
        {
            Directory.CreateDirectory(SettingsStore.Folder);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, _store.ToJson());
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }

    private static ShelfStore Store
    {
        get { EnsureLoaded(); return _store; }
    }

    private static void AddFiles(IReadOnlyCollection<string> paths)
    {
        if (paths == null || paths.Count == 0) return;
        if (Store.Add(paths) > 0) Save();
        _panel?.Rebuild(paths);
    }

    private static void RemoveFiles(IEnumerable<string> paths)
    {
        bool changed = false;
        foreach (var p in paths.ToList()) changed |= Store.Remove(p);
        if (changed) Save();
        _panel?.Rebuild();
    }

    private static void ClearAll()
    {
        Store.Clear();
        Save();
        _panel?.Rebuild();
    }

    /// <summary>After a drag out: files that were moved somewhere else are no longer where the Shelf points, so they leave it.</summary>
    private static void PruneMissing()
    {
        if (Store.PruneMissing() > 0) Save();
        _panel?.Rebuild();
    }

    private static string[] DroppedFiles(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;

    /// <summary>
    /// The effect a drop onto the Shelf reports back to where the files came from. Never Move: a source that sees Move deletes its
    /// copy, and the Shelf only keeps a link. Link says that most honestly; Copy when the source does not offer Link.
    /// </summary>
    private static DragDropEffects DropEffect(DragEventArgs e)
    {
        if (DroppedFiles(e) is not { Length: > 0 }) return DragDropEffects.None;
        if (e.AllowedEffects.HasFlag(DragDropEffects.Link)) return DragDropEffects.Link;
        if (e.AllowedEffects.HasFlag(DragDropEffects.Copy)) return DragDropEffects.Copy;
        return DragDropEffects.None;
    }

    // ===================== edge tab =====================
    private static void OnDisplaysChanged(object sender, EventArgs e) =>
        Application.Current?.Dispatcher.BeginInvoke(() => { if (_tab != null) _tab.Place(); });

    /// <summary>The tab stays out of the way of games, films and presentations: hidden while a full-screen app is in front.</summary>
    private static void UpdateTab()
    {
        if (_tab == null) return;
        if (FullScreenGuard.IsFullScreenAppActive())
        {
            if (_tab.IsVisible) _tab.Hide();
        }
        else if (!_tab.IsVisible)
        {
            _tab.Place();
            _tab.Show();
            _tab.Place();
        }
    }

    private static string Glyph(int codePoint) => char.ConvertFromUtf32(codePoint);

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    private static bool AnyMouseButtonDown() =>
        (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;

    private static string DisplayName(string path)
    {
        string name = Path.GetFileName(path.TrimEnd('\\', '/'));
        return string.IsNullOrEmpty(name) ? path : name;
    }
}
