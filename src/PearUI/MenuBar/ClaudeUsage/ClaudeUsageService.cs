using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using PearUI.Core;

namespace PearUI.MenuBar.ClaudeUsage;

/// <summary>
/// Keeps the numbers for every bar and the card. It asks Anthropic when the card opens, on the refresh button, and while Claude Code is being
/// used at most every half hour. Windows says when a transcript changes; after that the watching stops until the next look is due, so a busy
/// conversation costs nothing. Use it on the UI thread.
/// </summary>
internal sealed class ClaudeUsageService
{
    private static readonly TimeSpan Background = TimeSpan.FromMinutes(30), Settle = TimeSpan.FromMinutes(1),
        CardFresh = TimeSpan.FromMinutes(5), ButtonAgain = TimeSpan.FromSeconds(20), WaitWhenLimited = TimeSpan.FromMinutes(15);

    public static ClaudeUsageService Instance { get; } = new(new ClaudeUsageApi());

    private sealed class Saved
    {
        public UsageLedger Ledger { get; set; } = new();
        public LocalMeter Meter { get; set; } = new();
    }

    private static string SavePath => Path.Combine(SettingsStore.Folder, "claude-usage.json");

    private readonly IClaudeUsageSource _source;
    private readonly DispatcherTimer _due = new(), _turn = new();
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private Saved _saved;
    private FileSystemWatcher _transcripts, _signIn;
    private CancellationTokenSource _stop;
    private bool _started;

    public event Action Changed;

    public bool On => _stop != null;
    public bool Syncing { get; private set; }
    public UsageState State { get; private set; } = UsageState.Ok;
    public ClaudeAccount Account { get; private set; }
    public UsageView View => _saved == null ? null : _saved.Ledger.View(DateTimeOffset.Now, _saved.Meter.CostSince);

    private ClaudeUsageService(IClaudeUsageSource source)
    {
        _source = source;
        _due.Tick += (_, _) => { _due.Stop(); _ = SyncAsync(); };
        _turn.Tick += (_, _) => Tell();
    }

    public void Start()
    {
        if (_started) return;
        _started = true;
        SettingsStore.Changed += Apply;
        Apply();
    }

    private void Apply()
    {
        var s = SettingsStore.Current;
        bool on = s.MenuBarEnabled && s.MenuBarShowClaudeUsage && ClaudeFiles.Installed;
        if (on == On) return;
        if (!on)
        {
            _stop.Cancel();
            _stop = null;
            _due.Stop();
            _turn.Stop();
            _transcripts?.Dispose();
            _signIn?.Dispose();
            _transcripts = _signIn = null;
            ClaudeSessionsService.Instance.Stop();
            Changed?.Invoke();
            return;
        }
        _stop = new();
        _ = BeginAsync(_stop.Token);
        ClaudeSessionsService.Instance.Start();
        Changed?.Invoke();
    }

    private async Task BeginAsync(CancellationToken stop)
    {
        var (saved, account) = await Task.Run(() => (_saved ?? Load(), ClaudeFiles.Account()));
        if (stop.IsCancellationRequested) return;
        _saved ??= saved;
        Account = account;
        Watch();
        Tell();
        if (_saved.Ledger.LastAt == null) await SyncAsync();   // nothing to show yet
    }

    private void Watch()
    {
        try
        {
            _signIn = new FileSystemWatcher(ClaudeFiles.Folder, ClaudeFiles.SignInName) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            _signIn.Changed += (_, _) => _ui.BeginInvoke(SignInChanged);
            _signIn.Created += (_, _) => _ui.BeginInvoke(SignInChanged);
            _signIn.Renamed += (_, _) => _ui.BeginInvoke(SignInChanged);
            _signIn.EnableRaisingEvents = true;
            WatchTranscripts();
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    private void WatchTranscripts()
    {
        try
        {
            if (!On) return;
            if (_transcripts == null)
            {
                if (!Directory.Exists(ClaudeFiles.Projects)) return;
                var watcher = new FileSystemWatcher(ClaudeFiles.Projects, "*.jsonl") { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite };
                void Noticed()
                {
                    try { watcher.EnableRaisingEvents = false; } catch (ObjectDisposedException) { return; }
                    _ui.BeginInvoke(ClaudeIsUsed);
                }
                watcher.Changed += (_, _) => Noticed();
                watcher.Created += (_, _) => Noticed();
                watcher.Error += (_, _) => Noticed();
                _transcripts = watcher;
            }
            _transcripts.EnableRaisingEvents = true;
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    private void ClaudeIsUsed()
    {
        if (!On || _due.IsEnabled || Syncing) return;
        var now = DateTimeOffset.Now;
        var next = now + Settle;
        if (_saved?.Ledger.AttemptAt is { } last && last <= now && last + Background > next) next = last + Background;
        if (_saved?.Ledger.RetryAt is { } retry && retry > next) next = retry;
        Due(next - now);
    }

    /// <summary>Claude Code signed in or renewed its sign-in: the reason there were no numbers may be gone.</summary>
    private void SignInChanged()
    {
        if (On && !Syncing && State is UsageState.NotSignedIn or UsageState.SignInExpired or UsageState.Refused) Due(TimeSpan.FromSeconds(5));
    }

    private void Due(TimeSpan wait)
    {
        _due.Stop();
        _due.Interval = wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1);
        _due.Start();
    }

    public void CardOpened()
    {
        if (_saved?.Ledger.AttemptAt is { } last && (DateTimeOffset.Now - last).Duration() < CardFresh) return;
        _ = SyncAsync();
    }

    public void Refresh()
    {
        if (_saved?.Ledger.AttemptAt is { } last && (DateTimeOffset.Now - last).Duration() < ButtonAgain) return;
        _ = SyncAsync();
    }

    private async Task SyncAsync()
    {
        if (Syncing || !On || _saved == null) return;
        var stop = _stop.Token;
        var ledger = _saved.Ledger;
        var meter = _saved.Meter;
        Syncing = true;
        _due.Stop();
        Changed?.Invoke();
        try
        {
            var now = DateTimeOffset.Now;
            bool wait = ledger.RetryAt > now;
            if (!wait) ledger.AttemptAt = now;
            var answer = wait ? new UsageAnswer(UsageState.RateLimited) : await Task.Run(() => _source.ReadAsync(stop), stop);
            var account = await Task.Run(ClaudeFiles.Account, stop);
            // The local count only means something next to a reading, so it starts with the first one. On a thread of its own, out of the way.
            if (answer.Reading != null || ledger.LastAt != null)
                await Task.Factory.StartNew(() =>
                {
                    Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                    meter.Scan(ClaudeFiles.Projects, now, stop);
                }, stop, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            Account = account;
            State = answer.State;
            if (answer.Reading != null) ledger.Add(answer.Reading, account?.Key, meter.CostSince);
            if (!wait) ledger.RetryAt = answer.State != UsageState.RateLimited ? null
                : DateTimeOffset.Now + (answer.RetryAfter is { } after && after > WaitWhenLimited ? after : WaitWhenLimited);
            string json = JsonSerializer.Serialize(_saved);
            await Task.Run(() => { Directory.CreateDirectory(SettingsStore.Folder); SafeFile.Write(SavePath, json); });
        }
        catch (OperationCanceledException) { }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        finally
        {
            Syncing = false;
            WatchTranscripts();
            Tell();
        }
    }

    /// <summary>Tells the bars, and again when a limit starts anew.</summary>
    private void Tell()
    {
        _turn.Stop();
        if (On && _saved?.Ledger.LastAt != null)
        {
            var wait = _saved.Ledger.NextTurn(DateTimeOffset.Now) - DateTimeOffset.Now + TimeSpan.FromSeconds(1);
            _turn.Interval = wait < TimeSpan.FromDays(20) ? wait : TimeSpan.FromDays(20);   // a timer can't wait longer than 24 days
            _turn.Start();
        }
        Changed?.Invoke();
    }

    private static Saved Load() =>
        SafeFile.Read(SavePath, text => JsonSerializer.Deserialize<Saved>(text) is { Ledger: not null, Meter: not null } saved ? saved : null, out _) ?? new Saved();
}
