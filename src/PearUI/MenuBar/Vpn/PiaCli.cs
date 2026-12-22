using System.Diagnostics;
using System.IO;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.MenuBar.Vpn;

/// <summary>Private Internet Access's own command-line program. It works for the signed-in user and needs no administrator rights.</summary>
internal static class PiaCli
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Private Internet Access");
    private static string Ctl => Path.Combine(Folder, "piactl.exe");
    private static string Client => Path.Combine(Folder, "pia-client.exe");

    public static bool Installed { get; } = File.Exists(Path.Combine(Folder, "piactl.exe"));

    private static ProcessStartInfo Command(params string[] args)
    {
        var info = new ProcessStartInfo(Ctl) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in args) info.ArgumentList.Add(a);
        return info;
    }

    /// <summary>One command and its answer; null when it failed or took too long.</summary>
    public static async Task<string> RunAsync(params string[] args)
    {
        try
        {
            using var p = await Task.Run(() => Process.Start(Command(args)));
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var error = p.StandardError.ReadToEndAsync(stop.Token);
            try
            {
                string text = await p.StandardOutput.ReadToEndAsync(stop.Token);
                await error;
                await p.WaitForExitAsync(stop.Token);
                return p.ExitCode == 0 ? text.Trim() : null;
            }
            catch (OperationCanceledException) { try { p.Kill(); } catch { } return null; }
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); return null; }
    }

    /// <summary>
    /// Follows a value: piactl prints it now and each time it changes, and costs nothing in between. The callbacks come on other threads.
    /// Null when it could not be started. It ends with PearUI, however that ends.
    /// </summary>
    public static Process Monitor(string what, Action<string> line, Action ended)
    {
        try
        {
            var p = new Process { StartInfo = Command("monitor", what), EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => { if (e.Data != null) line(e.Data); };
            p.Exited += (_, _) => ended();
            p.Start();
            ChildProcesses.EndWithUs(p);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            return p;
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); return null; }
    }

    /// <summary>Connects without waiting for the answer: PearUI is ending.</summary>
    public static void ConnectAndLeave()
    {
        try { Process.Start(new ProcessStartInfo(Ctl, "connect") { CreateNoWindow = true, UseShellExecute = false })?.Dispose(); }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    /// <summary>
    /// A small program of its own that connects after a while if <paramref name="marker"/> is still there: the way back when PearUI is ended by
    /// force during a pause and not started again. Null when it could not be started.
    /// </summary>
    public static Process ConnectLater(TimeSpan after, string marker)
    {
        try
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                $"/d /s /c \"ping -n {(int)after.TotalSeconds + 1} 127.0.0.1 >nul & if exist \"{marker}\" \"{Ctl}\" connect\"") { CreateNoWindow = true, UseShellExecute = false };
            return Process.Start(info);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); return null; }
    }

    public static bool ClientRunning
    {
        get
        {
            var all = Process.GetProcessesByName("pia-client");
            foreach (var p in all) p.Dispose();
            return all.Length > 0;
        }
    }

    /// <summary>Its own window. "piactl connect" only works while this program runs.</summary>
    public static void OpenClient() => Launch.Open(Client);
}
