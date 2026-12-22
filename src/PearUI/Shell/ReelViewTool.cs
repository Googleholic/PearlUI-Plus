using System.Diagnostics;
using System.IO;
using System.Text;
using PearUI.Actions;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.Shell;

/// <param name="Details">Null when they couldn't be had; <paramref name="Why"/> says so in one line.</param>
internal sealed record ReelViewAnswer(ReelViewDetails Details, string Why);

/// <summary>Runs ffprobe and ffmpeg for Reel view: away from the UI thread, without a window, for a limited time, and no longer than they are wanted.</summary>
internal static class ReelViewTool
{
    private const int ProbeTime = 15_000, FrameTime = 60_000, LoudnessTime = 300_000;   // ms; the last reads all of the sound

    /// <summary>Never throws: without an answer it says why.</summary>
    public static Task<ReelViewAnswer> Probe(string video, CancellationToken stop) => Away(() =>
    {
        try
        {
            string ffprobe = Path.Combine(Path.GetDirectoryName(Ffmpeg.Find() ?? "") ?? "", "ffprobe.exe");
            if (!Path.IsPathRooted(ffprobe) || !File.Exists(ffprobe)) return new(null, Loc.T("Video details need ffmpeg, which isn't on this PC."));
            var (output, _) = Run(ffprobe, ReelViewArgs.Probe(video), ProbeTime, stop);
            if (ReelViewDetails.Parse(Encoding.UTF8.GetString(output)) is { } details) return new ReelViewAnswer(details, null);
        }
        catch { }
        return new(null, Loc.T("Couldn't read the details of this video."));
    });

    /// <summary>One frame, as a bitmap file in memory.</summary>
    public static Task<byte[]> Still(string video, ReelViewDetails d, int frame, int maxWidth, int maxHeight, CancellationToken stop) =>
        Away(() => Run(Ffmpeg.Find(), ReelViewArgs.Still(video, d, frame, maxWidth, maxHeight), FrameTime, stop).Output);

    /// <summary>Null when ffmpeg gave no summary.</summary>
    public static Task<ReelViewLoudness?> Loudness(string video, CancellationToken stop) =>
        Away(() => ReelViewLoudness.Parse(Run(Ffmpeg.Find(), ReelViewArgs.Loudness(video), LoudnessTime, stop).Log));

    /// <summary>Saves one frame beside the video, under a name that is free. Says itself how it went, like the other file actions.</summary>
    public static Task SaveFrame(string video, ReelViewDetails d, int frame, CancellationToken stop) =>
        FileJob.Once(Loc.T("Saving the frame"), "\uE722", job => job.Save(video, "frame " + (frame + 1), ".png", part =>
        {
            using var either = CancellationTokenSource.CreateLinkedTokenSource(job.Token, stop);
            Run(Ffmpeg.Find(), ReelViewArgs.Save(video, d, frame, part), FrameTime, either.Token);
            if (!File.Exists(part)) throw new InvalidOperationException(Loc.T("ffmpeg found no picture there."));
        }));

    private static Task<T> Away<T>(Func<T> work) => Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static (byte[] Output, string Log) Run(string exe, List<string> args, int ms, CancellationToken stop)
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(stop);
        end.CancelAfter(ms);
        stop.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(exe ?? throw new InvalidOperationException(Loc.T("ffmpeg isn't on this PC any more.")))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        ChildProcesses.EndWithUs(p);
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        using var _ = end.Token.Register(() => { try { p.Kill(true); } catch { } });

        var tail = new Queue<string>();
        var errors = new Thread(() =>
        {
            try { while (p.StandardError.ReadLine() is { } line) lock (tail) { tail.Enqueue(line); if (tail.Count > 60) tail.Dequeue(); } } catch { }
        }) { IsBackground = true };
        errors.Start();
        var output = new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(output);
        p.WaitForExit();
        errors.Join(2000);
        stop.ThrowIfCancellationRequested();
        if (end.IsCancellationRequested) throw new TimeoutException(Loc.T("ffmpeg took too long and was stopped."));
        string log;
        lock (tail) log = string.Join("\n", tail);
        if (p.ExitCode != 0) throw new InvalidOperationException(log.Length > 0 ? log.Split('\n')[^1] : Loc.T("ffmpeg stopped without saying why."));
        return (output.ToArray(), log);
    }
}
