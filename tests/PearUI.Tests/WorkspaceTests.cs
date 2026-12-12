using System.Text.Json;
using PearUI.ControlCenter;
using PearUI.Workspaces;
using Xunit;

namespace PearUI.Tests;

/// <summary>Workspaces against a made-up Windows: desktops, windows, wallpapers and notifications that only exist here.</summary>
public class WorkspaceTests
{
    private sealed class FakeSettings : IWorkspaceSettings
    {
        public bool WorkspacesEnabled { get; set; } = true;
        public List<FocusMode> FocusModes { get; set; } = new();
        public string ActiveFocus { get; set; }
        public bool QuietBeforeFocus { get; set; }
        public Dictionary<string, string> WallpapersBeforeWorkspaces { get; set; } = new();
    }

    private sealed class FakeWindows : IDesktops, IWorkspaceHost
    {
        public WorkspaceEngine Engine;
        public List<Guid> Desktops = new();
        public Guid Front;
        public Dictionary<IntPtr, Guid> Windows = new();
        public Dictionary<Guid, string> Walls = new();
        public string OneWall = "one.jpg";
        public bool CanCreate = true, CanSwitch = true, Answers = true;
        public bool WallpaperPerDesktop { get; set; } = true;
        public bool QuietNow;
        public int QuietChanges, Changes, WallChanges;
        public List<string> Opened = new(), Renamed = new();

        public Guid Add(string wall = "leaves.jpg") { var id = Guid.NewGuid(); Desktops.Add(id); Walls[id] = wall; return id; }
        /// <summary>The user's own switch, with Task View or Win+Ctrl+arrows.</summary>
        public void Show(Guid id) { Front = id; Engine.DesktopChanged(); }

        public Guid Current => Front;
        public IReadOnlyList<Guid> All => Desktops;
        public Guid Of(IntPtr w) => Windows.GetValueOrDefault(w);
        public Guid Create(string name) => CanCreate ? Add() : Guid.Empty;
        public void CreateAndGo() => Show(Add());
        public bool Go(Guid id, IntPtr bring) { if (!CanSwitch || !Desktops.Contains(id)) return false; Show(id); return true; }
        public bool MoveWindow(IntPtr w, Guid id) { Windows[w] = id; return true; }
        public void Rename(Guid id, string from, string to) => Renamed.Add(from + ">" + to);
        public string GetWallpaper(Guid id) => !Answers ? null : id == Guid.Empty ? OneWall : Walls[id];
        public bool SetWallpaper(Guid id, string file) { if (!Answers) return false; WallChanges++; if (id == Guid.Empty) OneWall = file; else Walls[id] = file; return true; }

        public bool Quiet { get => QuietNow; set { QuietNow = value; QuietChanges++; } }
        public bool FileExists(string path) => path != "gone.jpg";
        public void OpenApps(FocusMode m) => Opened.Add(m.Name);
        public void Changed() => Changes++;
        public void Save() { }
    }

    private readonly FakeWindows _w = new();
    private readonly FakeSettings _s = new();
    private readonly WorkspaceEngine _e;
    private readonly FocusMode _editing = new() { Name = "Editing", Silence = true, Wallpaper = "film.jpg", Apps = { "resolve" } };
    private readonly FocusMode _client = new() { Name = "Client Work", Silence = false };

    public WorkspaceTests()
    {
        _s.FocusModes.AddRange(new[] { _editing, _client });
        _e = NewEngine();
        for (int i = 0; i < 6; i++) _w.Add();      // as on a PC that already uses six desktops
        _w.Front = _w.Desktops[2];
    }

    private WorkspaceEngine NewEngine() => _w.Engine = new WorkspaceEngine(_w, _w, () => _s);

    // ---------------------------------------------------------------- settings from before workspaces
    [Fact]
    public void Old_focus_modes_keep_their_settings_and_get_a_look()
    {
        const string old = """[{"Id":"a1","Name":"Editing","Silence":true,"Apps":["shell:AppsFolder\\Resolve"]},{"Id":"b2","Name":"Client Work","Silence":false,"Apps":[]}]""";
        var modes = JsonSerializer.Deserialize<List<FocusMode>>(old);
        Assert.True(WorkspaceLook.Upgrade(modes));
        Assert.False(WorkspaceLook.Upgrade(modes));      // once

        Assert.Equal(new[] { "a1", "b2" }, modes.Select(m => m.Id));
        Assert.Equal(new[] { "Editing", "Client Work" }, modes.Select(m => m.Name));
        Assert.Equal(new[] { true, false }, modes.Select(m => m.Silence));
        Assert.Equal(@"shell:AppsFolder\Resolve", Assert.Single(modes[0].Apps));
        Assert.All(modes, m =>
        {
            Assert.NotEmpty(m.Glyph);
            Assert.StartsWith("#", m.Color);
            Assert.Equal(Guid.Empty, m.DesktopId);       // no desktop until it is used
            Assert.Null(m.Wallpaper);
            Assert.Empty(m.Always);
        });
        var again = JsonSerializer.Deserialize<List<FocusMode>>(JsonSerializer.Serialize(modes));
        Assert.Equal(modes[0].Glyph, again[0].Glyph);
    }

    [Fact]
    public void Nothing_happens_until_a_workspace_is_used()
    {
        _e.Start();
        foreach (var d in _w.Desktops.ToList()) _w.Show(d);
        Assert.Equal(6, _w.Desktops.Count);
        Assert.Equal(0, _w.QuietChanges + _w.WallChanges + _w.Changes);
        Assert.Empty(_w.Opened);
        Assert.Empty(_s.WallpapersBeforeWorkspaces);
        Assert.False(_e.InUse);
    }

    // ---------------------------------------------------------------- switching
    [Fact]
    public void First_use_makes_the_desktop_and_opens_the_apps_once()
    {
        _e.Start();
        var from = _w.Front;
        Assert.True(_e.Go(_editing));
        Assert.Equal(7, _w.Desktops.Count);
        Assert.Equal(_w.Desktops[6], _editing.DesktopId);
        Assert.Equal(_editing, _e.Here);
        Assert.Equal(_editing, _e.Active);
        Assert.True(_w.QuietNow);
        Assert.Equal("film.jpg", _w.Walls[_editing.DesktopId]);
        Assert.Equal(new[] { "Editing" }, _w.Opened);

        _e.Leave(_editing);
        Assert.Equal(from, _w.Front);
        Assert.Null(_e.Here);
        Assert.Null(_e.Active);
        Assert.False(_w.QuietNow);
        Assert.Equal("film.jpg", _w.Walls[_editing.DesktopId]);     // its own desktop keeps its own picture
        Assert.Equal("leaves.jpg", _w.Walls[from]);

        _e.Go(_editing);
        Assert.Equal(7, _w.Desktops.Count);
        Assert.Single(_w.Opened);
    }

    [Fact]
    public void Windows_own_shortcuts_count_too()
    {
        _e.Start();
        _e.Go(_editing);
        _w.Show(_w.Desktops[0]);
        Assert.False(_w.QuietNow);
        _w.Show(_editing.DesktopId);
        Assert.True(_w.QuietNow);
        Assert.Equal(_editing, _e.Here);
        Assert.Single(_w.Opened);
    }

    [Fact]
    public void From_one_workspace_to_another_and_back_to_what_was_set_before()
    {
        _w.QuietNow = true;       // Do Not Disturb was already on
        _e.Start();
        var from = _w.Front;
        _e.Go(_editing);
        _e.Go(_client);
        Assert.True(_w.QuietNow);
        _w.Show(from);
        Assert.True(_w.QuietNow);
        Assert.Equal(0, _w.QuietChanges);

        _w.QuietNow = false;
        _e.Go(_editing);
        Assert.True(_w.QuietNow);
        _e.Go(_client);
        Assert.False(_w.QuietNow);
        _w.Show(from);
        Assert.False(_w.QuietNow);
    }

    [Fact]
    public void Notifications_turned_on_by_hand_stay_on()
    {
        _e.Start();
        _e.Go(_editing);
        _w.QuietNow = false;       // in Windows, or with the tile
        Assert.Null(_e.Active);
        Assert.Equal(_editing, _e.Here);
        int changes = _w.QuietChanges;
        _w.Show(_w.Desktops[0]);
        Assert.False(_w.QuietNow);
        Assert.Equal(changes, _w.QuietChanges);
    }

    [Fact]
    public void A_removed_desktop_is_made_again_and_the_settings_stay()
    {
        _e.Start();
        _e.Go(_editing);
        var gone = _editing.DesktopId;
        _w.Desktops.Remove(gone);
        _w.Show(_w.Desktops[0]);
        Assert.Null(_e.Here);
        Assert.False(_w.QuietNow);
        Assert.Equal("film.jpg", _editing.Wallpaper);

        _e.Go(_editing);
        Assert.NotEqual(gone, _editing.DesktopId);
        Assert.Equal("film.jpg", _w.Walls[_editing.DesktopId]);
        Assert.Equal(2, _w.Opened.Count);        // a new desktop: the apps again
        Assert.DoesNotContain(gone.ToString(), _s.WallpapersBeforeWorkspaces.Keys);
    }

    [Fact]
    public void A_desktop_Windows_has_yet_to_list_is_not_made_twice()
    {
        _e.Start();
        _w.CanSwitch = false;
        Assert.False(_e.Go(_editing));
        _w.Desktops.Remove(_editing.DesktopId);       // the registry is behind
        Assert.False(_e.Go(_editing));
        Assert.Equal(6, _w.Desktops.Count);
        Assert.Empty(_w.Opened);                      // not opened on the wrong desktop
    }

    [Fact]
    public void Without_the_shells_interface_the_keyboard_made_desktop_is_adopted()
    {
        _w.CanCreate = false;
        _w.WallpaperPerDesktop = false;
        _e.Start();
        var from = _w.Front;
        Assert.True(_e.Go(_editing));
        Assert.Equal(_w.Front, _editing.DesktopId);
        Assert.Equal("film.jpg", _w.OneWall);
        Assert.Single(_w.Opened);
        _w.Show(from);
        Assert.Equal("one.jpg", _w.OneWall);
    }

    [Fact]
    public void A_mode_without_a_desktop_is_the_focus_mode_it_always_was()
    {
        _editing.OwnDesktop = false;
        _e.Start();
        _e.Go(_editing);
        Assert.Equal(6, _w.Desktops.Count);
        Assert.True(_w.QuietNow);
        _w.Show(_w.Desktops[0]);
        Assert.Equal(_editing, _e.Active);            // follows you to any desktop
        Assert.Equal(0, _w.WallChanges);
        _e.Leave(_editing);
        Assert.False(_w.QuietNow);
    }

    // ---------------------------------------------------------------- wallpaper
    [Fact]
    public void Quitting_puts_everything_back_and_starting_again_resumes()
    {
        _e.Start();
        _e.Go(_editing);
        var mine = _editing.DesktopId;
        _e.Stop();
        Assert.Equal("leaves.jpg", _w.Walls[mine]);
        Assert.False(_w.QuietNow);
        Assert.Empty(_s.WallpapersBeforeWorkspaces);
        _e.Stop();                                     // twice does no harm

        NewEngine().Start();
        Assert.Equal("film.jpg", _w.Walls[mine]);
        Assert.True(_w.QuietNow);
        Assert.Single(_w.Opened);
    }

    [Fact]
    public void The_original_survives_a_crash()
    {
        _e.Start();
        _e.Go(_editing);
        var e = NewEngine();                            // no Stop: PearUI was killed
        e.Start();
        Assert.Equal("leaves.jpg", _s.WallpapersBeforeWorkspaces[_editing.DesktopId.ToString()]);
        _w.Show(_w.Desktops[0]);
        Assert.False(_w.QuietNow);                      // notifications too
        e.Stop();
        Assert.Equal("leaves.jpg", _w.Walls[_editing.DesktopId]);
    }

    [Fact]
    public void While_Explorer_does_not_answer_nothing_is_lost()
    {
        _e.Start();
        _w.Answers = false;
        _e.Go(_editing);
        Assert.Empty(_s.WallpapersBeforeWorkspaces);     // no note of a picture we could not read
        _w.Answers = true;
        _e.Sync();
        Assert.Equal("film.jpg", _w.Walls[_editing.DesktopId]);

        _w.Answers = false;                              // Explorer is restarting as PearUI quits
        _e.Stop();
        Assert.Single(_s.WallpapersBeforeWorkspaces);
        _w.Answers = true;
        _editing.Wallpaper = null;
        NewEngine().Start();
        Assert.Equal("leaves.jpg", _w.Walls[_editing.DesktopId]);
        Assert.Empty(_s.WallpapersBeforeWorkspaces);
    }

    [Fact]
    public void Switching_the_feature_off_puts_everything_back()
    {
        _e.Start();
        _e.Go(_editing);
        _e.SetEnabled(false);
        Assert.Equal("leaves.jpg", _w.Walls[_editing.DesktopId]);
        Assert.False(_w.QuietNow);
        Assert.Null(_e.Here);
        Assert.Equal(7, _w.Desktops.Count);             // the desktop and its windows stay
        int walls = _w.WallChanges;
        _e.Go(_client);
        _w.Show(_w.Desktops[1]);
        Assert.Equal(7, _w.Desktops.Count);
        Assert.Equal(walls, _w.WallChanges);
        _e.SetEnabled(true);
        Assert.Equal("film.jpg", _w.Walls[_editing.DesktopId]);
    }

    [Fact]
    public void A_picture_chosen_in_Windows_is_not_fought_over()
    {
        _e.Start();
        _e.Go(_editing);
        _w.Walls[_editing.DesktopId] = "mine.jpg";
        _w.Show(_w.Desktops[0]);
        _w.Show(_editing.DesktopId);
        Assert.Equal("mine.jpg", _w.Walls[_editing.DesktopId]);
    }

    [Fact]
    public void Taking_the_wallpaper_away_or_losing_the_file_brings_the_old_one_back()
    {
        _e.Start();
        _e.Go(_editing);
        _editing.Wallpaper = null;
        _e.Edited(_editing, "Editing");
        Assert.Equal("leaves.jpg", _w.Walls[_editing.DesktopId]);
        _editing.Wallpaper = "gone.jpg";
        _e.Edited(_editing, "Editing");
        Assert.Equal("leaves.jpg", _w.Walls[_editing.DesktopId]);
    }

    // ---------------------------------------------------------------- windows, and changes to the workspaces
    [Fact]
    public void A_window_is_moved_and_followed()
    {
        _e.Start();
        var window = new IntPtr(7);
        _w.Windows[window] = _w.Front;
        Assert.True(_e.MoveWindow(window, _client));
        Assert.Equal(_client.DesktopId, _w.Windows[window]);
        Assert.Equal(_client, _e.Here);
    }

    [Fact]
    public void An_app_that_always_opens_here_goes_home_only_from_elsewhere()
    {
        _client.Always.Add("chrome");
        _e.Start();
        var window = new IntPtr(7);
        _w.Windows[window] = _w.Front;
        Assert.False(_e.WatchesWindows);
        Assert.Null(_e.HomeFor(window, t => t == "chrome"));       // never used: no desktop to send it to
        _e.Go(_client);
        Assert.True(_e.WatchesWindows);
        Assert.Equal(_client, _e.HomeFor(window, t => t == "chrome"));
        Assert.Null(_e.HomeFor(window, t => t == "word"));
        _w.Windows[window] = _client.DesktopId;
        Assert.Null(_e.HomeFor(window, t => t == "chrome"));
        _w.Windows.Remove(window);                                 // on every desktop, or not known
        Assert.Null(_e.HomeFor(window, t => t == "chrome"));
    }

    [Fact]
    public void Making_the_desktop_in_front_a_workspace_takes_effect_at_once()
    {
        _e.Start();
        var m = new FocusMode { Name = "Video Editing", DesktopId = _w.Front, Wallpaper = "film.jpg" };
        _s.FocusModes.Add(m);
        _e.Edited(m, null);
        Assert.Equal(m, _e.Here);
        Assert.True(_w.QuietNow);
        Assert.Equal("film.jpg", _w.Walls[_w.Front]);
        m.Name = "Films";
        _e.Edited(m, "Video Editing");
        Assert.Equal("Video Editing>Films", Assert.Single(_w.Renamed));

        _e.Remove(m);
        Assert.Null(_e.Here);
        Assert.False(_w.QuietNow);
        Assert.Equal("leaves.jpg", _w.Walls[_w.Front]);
        Assert.Equal(6, _w.Desktops.Count);
    }

    [Fact]
    public void A_desktop_belongs_to_one_workspace()
    {
        _e.Start();
        _e.Go(_editing);
        _client.DesktopId = _editing.DesktopId;
        _e.Edited(_client, "Client Work");
        Assert.Equal(_client, _e.Here);
        Assert.Equal(Guid.Empty, _editing.DesktopId);
    }

    // ---------------------------------------------------------------- what Explorer writes in the registry
    [Fact]
    public void Desktop_ids_are_read_from_the_registry_bytes()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Assert.Equal(new[] { a, b }, DesktopList.Parse(a.ToByteArray().Concat(b.ToByteArray()).Concat(new byte[] { 1 }).ToArray()));
        Assert.Empty(DesktopList.Parse(null));
        Assert.Equal(a, DesktopList.One(a.ToByteArray()));
        Assert.Equal(Guid.Empty, DesktopList.One(new byte[3]));
        Assert.Equal(Guid.Empty, DesktopList.Real(new Guid("C2DDEA68-66F2-4CF9-8264-1BFD00FBBBAC")));
        Assert.Equal(a, DesktopList.Real(a));
    }
}
