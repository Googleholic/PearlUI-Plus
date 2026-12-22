using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using PearUI.Actions;
using PearUI.Core;

namespace PearUI.Widgets;

/// <summary>
/// Looks at the server for the Server widgets: one ssh connection at a time, shared by all of them, with the keys and names Windows' own ssh
/// already uses. It never asks for a password and never accepts a server it does not know yet.
/// </summary>
internal static class ServerWatch
{
    /// <summary>What the last look found. Report is null when it failed; Problem then says why, in a few words.</summary>
    public sealed record Look(string Host, ServerReport Report, string Problem, bool PcOffline, DateTime At);

    private static Task<Look> _running;
    private static string _runningFor;

    public static Look Last { get; private set; }

    /// <summary>The saved server, or the first one in this PC's ssh configuration until one is chosen.</summary>
    public static string Host
    {
        get
        {
            string saved = (SettingsStore.Current.ServerHost ?? "").Trim();
            return saved.Length > 0 ? saved : Guess.Value;
        }
    }

    private static readonly Lazy<string> Guess = new(() =>
    {
        try { return ServerReport.FirstHost(File.ReadLines(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config"))); }
        catch { return ""; }   // no such file: nothing to guess from
    });

    /// <summary>
    /// Time for another look: once an hour, for another server, or while the last one failed because this PC was offline (as long as it still
    /// is, that look stops before it reaches for the server). Being unlocked or leaving full screen is no reason by itself.
    /// </summary>
    public static bool IsDue(string host) =>
        Last is not { } l || l.Host != host || l.PcOffline || (DateTime.Now - l.At).Duration() >= TimeSpan.FromHours(1);

    /// <summary>Call on the UI thread. Widgets that ask at the same moment get the same answer.</summary>
    public static async Task<Look> LookAsync(string host)
    {
        if (Last is { } l && l.Host == host && (DateTime.Now - l.At).Duration() < TimeSpan.FromSeconds(10)) return l;
        if (_running == null || _running.IsCompleted || _runningFor != host)
        {
            _runningFor = host;
            _running = Task.Run(() => TwiceAsync(host));
        }
        var look = await _running;
        if (_runningFor == host) Last = look;
        return look;
    }

    /// <summary>One lost connection is not a server that is down: try again a few seconds later before saying so.</summary>
    private static async Task<Look> TwiceAsync(string host)
    {
        var first = await OnceAsync(host);
        if (first.Report != null || first.PcOffline) return first;
        await Task.Delay(5000);
        return await OnceAsync(host);
    }

    /// <summary>Windows' own ssh, that never asks for anything and opens no tunnels.</summary>
    /// <param name="name">Checked by the caller: it must not begin like an option.</param>
    internal static ProcessStartInfo Ssh(string name, int port, string run)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "-T", "-o", "BatchMode=yes", "-o", "ConnectTimeout=10", "-o", "ClearAllForwardings=yes" }) start.ArgumentList.Add(a);
        if (port > 0) foreach (var a in new[] { "-p", port.ToString(System.Globalization.CultureInfo.InvariantCulture) }) start.ArgumentList.Add(a);
        start.ArgumentList.Add(name);
        start.ArgumentList.Add(run);
        return start;
    }

    private static async Task<Look> OnceAsync(string host)
    {
        Look Failed(string why, bool pc = false) => new(host, null, why, pc, DateTime.Now);
        var (name, port) = ServerReport.Address(host);
        if (!ActionTemplate.IsHost(name)) return Failed("Not a server name");
        if (!NetworkInterface.GetIsNetworkAvailable()) return Failed("This PC is offline", pc: true);

        var start = Ssh(name, port, "sh -s");
        if (!File.Exists(start.FileName)) return Failed("Windows' OpenSSH is missing");

        using var p = new Process { StartInfo = start };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            p.Start();
            var output = p.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = p.StandardError.ReadToEndAsync(limit.Token);
            try
            {
                await p.StandardInput.WriteAsync(ServerReport.Script.Replace("\r", ""));
                p.StandardInput.Close();
            }
            catch (IOException) { }   // ssh gave up already: its message says why
            string text = await output, error = await errors;
            await p.WaitForExitAsync(limit.Token);
            return ServerReport.Parse(text) is { } report ? new Look(host, report, null, false, DateTime.Now) : Failed(Why(error));
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }   // it ended by itself just now
            return Failed("No answer");
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); return Failed("No connection"); }
    }

    internal static string Why(string error)
    {
        bool Says(string s) => error.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Says("Permission denied")) return "Sign-in refused";
        if (Says("Host key verification failed")) return "Server not trusted yet";
        if (Says("Could not resolve")) return "Server not found";
        if (Says("timed out")) return "No answer";
        if (Says("refused")) return "Connection refused";
        return "No connection";
    }
}
