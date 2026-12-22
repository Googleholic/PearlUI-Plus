using System.Diagnostics;
using System.IO;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.Actions;

/// <summary>Finds and runs the ffmpeg on this PC. PearUI brings none: without it the video actions are not offered.</summary>
internal static class Ffmpeg
{
    private static string _path;
    private static long _lookedAt = -1;
    private static readonly SemaphoreSlim OneAtATime = new(1);

    public static bool Available => Find() != null;

    /// <summary>Looked for once, and again after a few minutes while there is none (it may just have been installed).</summary>
    public static string Find()
    {
        if (_path != null || (_lookedAt >= 0 && Environment.TickCount64 - _lookedAt < 300_000)) return _path;
        _path = Places().Select(d => { try { return Path.Combine(d, "ffmpeg.exe"); } catch { return null; } }).FirstOrDefault(f => f != null && File.Exists(f));
        _lookedAt = Environment.TickCount64;
        return _path;
    }

    private static IEnumerable<string> Places()
    {
        // Only local disks: a missing network drive in the PATH takes seconds to answer.
        var local = new HashSet<char>();
        foreach (var d in DriveInfo.GetDrives()) if (d.DriveType == DriveType.Fixed) local.Add(char.ToUpperInvariant(d.Name[0]));
        bool Local(string p) => p.Length > 2 && p[1] == ':' && local.Contains(char.ToUpperInvariant(p[0]));
        foreach (string p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            if (Local(p.Trim('"', ' '))) yield return p.Trim('"', ' ');
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Links");
        yield return Path.Combine(home, @"scoop\shims");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"chocolatey\bin");
        // Not C:\ffmpeg and the like: any account on the PC can make a folder in the root of a drive and put its own program there. An
        // ffmpeg that was unpacked there is still found when it is in the PATH.
        foreach (char d in local) yield return d + @":\Program Files\ffmpeg\bin";
    }

    private static Process Launch(IEnumerable<string> args, bool input, string program = null)
    {
        var psi = new ProcessStartInfo(program ?? Find() ?? throw new InvalidOperationException(Loc.T("ffmpeg isn't on this PC any more.")))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = input,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        var p = Process.Start(psi);
        ChildProcesses.EndWithUs(p);
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }   // all cores are fine, but not ahead of what is being worked on
        return p;
    }

    /// <summary>Runs one conversion to its end. Throws when it fails, with the reason in plain words where it is a known one.</summary>
    /// <param name="progress">How far it is (0 to 1), and the seconds left when that can be told.</param>
    public static void Convert(MediaJob job, string input, string output, CancellationToken stop, Action<double, double?> progress)
    {
        // Each one uses every core already; two at once would only both be slower.
        OneAtATime.Wait(stop);
        try
        {
            double? length = null;
            var started = Stopwatch.StartNew();
            Run(FfmpegArgs.For(job, input, output), null, stop,
                error => length ??= FfmpegArgs.Duration(error),
                line =>
                {
                    if (FfmpegArgs.Position(line) is not double at || length is not > 0) return;
                    double total = job == MediaJob.Gif ? Math.Min(length.Value, FfmpegArgs.GifSeconds) : length.Value;
                    double f = Math.Min(1, at / total);
                    progress(f, f > 0.02 && started.Elapsed.TotalSeconds > 3 ? started.Elapsed.TotalSeconds * (1 - f) / f : null);
                });
        }
        finally { OneAtATime.Release(); }
    }

    public static void Webp(byte[] png, string output, CancellationToken stop) => Run(FfmpegArgs.Webp(output), png, stop, null, null);

    /// <summary>One of the reel exports, or one pass of it, to its end. Throws like <see cref="Convert"/>.</summary>
    /// <param name="seconds">How long the result will be; 0 when that isn't known.</param>
    /// <param name="said">Gets every line ffmpeg writes about what it does, on another thread but never after this has returned.</param>
    public static void Export(List<string> args, byte[] input, double seconds, CancellationToken stop, Action<double, double?> progress, Action<string> said = null)
    {
        OneAtATime.Wait(stop);
        try
        {
            var started = Stopwatch.StartNew();
            Run(args, input, stop, said, line =>
            {
                if (seconds <= 0 || FfmpegArgs.Position(line) is not double at) return;
                double f = Math.Min(1, at / seconds);
                progress(f, f > 0.02 && started.Elapsed.TotalSeconds > 3 ? started.Elapsed.TotalSeconds * (1 - f) / f : null);
            });
        }
        finally { OneAtATime.Release(); }
    }

    /// <summary>What ffmpeg writes to standard output: a small picture.</summary>
    public static byte[] Read(List<string> args, CancellationToken stop)
    {
        var output = new MemoryStream();
        Run(args, null, stop, null, null, output);
        return output.ToArray();
    }

    /// <summary>What a video is made of; null when that can't be read. Throws when there is no ffprobe beside ffmpeg.</summary>
    public static ReelClip Look(string video, CancellationToken stop)
    {
        string ffprobe = Path.Combine(Path.GetDirectoryName(Find() ?? "") ?? "", "ffprobe.exe");
        if (!Path.IsPathRooted(ffprobe) || !File.Exists(ffprobe)) throw new InvalidOperationException(Loc.T("Video details need ffmpeg, which isn't on this PC."));
        var output = new MemoryStream();
        try { Run(ReelArgs.Probe(video), null, stop, null, null, output, ffprobe); }
        catch (InvalidOperationException) { return null; }
        return ReelClip.Parse(System.Text.Encoding.UTF8.GetString(output.ToArray()));
    }

    /// <param name="raw">Takes standard output as it is, instead of line by line.</param>
    private static void Run(List<string> args, byte[] input, CancellationToken stop, Action<string> onError, Action<string> onOutput, Stream raw = null, string program = null)
    {
        stop.ThrowIfCancellationRequested();
        using var p = Launch(args, input != null, program);
        using var _ = stop.Register(() => { try { p.Kill(true); } catch { } });
        var tail = new Queue<string>();
        var errors = new Thread(() =>
        {
            try
            {
                while (p.StandardError.ReadLine() is { } line)
                {
                    onError?.Invoke(line);
                    lock (tail) { tail.Enqueue(line); if (tail.Count > 12) tail.Dequeue(); }
                }
            }
            catch { }
        }) { IsBackground = true };
        errors.Start();
        if (input != null)
            try { p.StandardInput.BaseStream.Write(input); p.StandardInput.Close(); } catch (IOException) { }   // it gave up early; its message says why
        if (raw != null) p.StandardOutput.BaseStream.CopyTo(raw);
        else while (p.StandardOutput.ReadLine() is { } line) onOutput?.Invoke(line);
        p.WaitForExit();
        errors.Join(2000);
        stop.ThrowIfCancellationRequested();
        if (p.ExitCode != 0) lock (tail) throw new InvalidOperationException(Reason(tail.ToList()));
    }

    private static string Reason(List<string> lines)
    {
        bool Has(string s) => lines.Any(l => l.Contains(s, StringComparison.OrdinalIgnoreCase));
        if (Has("0:a:0' matches no streams")) return Loc.T("There is no sound in it.");
        if (Has("matches no streams")) return Loc.T("There is no video in it.");
        if (Has("No space left")) return Loc.T("The disk is full.");
        if (Has("Permission denied")) return Loc.T("PearUI isn't allowed to save in that folder.");
        if (Has("Invalid data found") || Has("moov atom not found")) return Loc.T("The file is damaged or isn't a video.");
        if (Has("Unknown encoder") || Has("No such filter")) return Loc.T("This ffmpeg can't make that kind of file.");
        return lines.LastOrDefault(l => l.Contains("rror") && !l.StartsWith("Conversion failed")) ?? lines.LastOrDefault() ?? Loc.T("ffmpeg stopped without saying why.");
    }
}
