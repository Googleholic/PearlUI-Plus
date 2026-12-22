using System.IO;
using System.Text;
using PearUI.Core;
using PearUI.Shell;

namespace PearUI.Actions;

/// <summary>
/// Small video jobs that don't need an editor: crop to 9:16, trim, loudness for social video, a contact sheet, and joining clips. Each
/// writes a new file beside the original, with the colours the clip says it has; what can't be kept that way is left alone, with the reason.
/// </summary>
internal static class ReelExports
{
    private const string Film = "\uE714", Sound = "\uE8D6";

    public static Task Crop(IReadOnlyList<string> paths) => FileJob.Each(Loc.T("Cropping to 9:16"), Film, paths, (p, job) =>
    {
        var c = ToEncode(p, job);
        if (ReelArgs.Reel(c) is not { } part) throw new NothingToDo(Loc.T("It is 9:16 already."));
        return job.Save(p, "9x16", ".mp4", to =>
        {
            Export(ReelArgs.Crop(p, c, to), null, c.Seconds, job);
            Check(c, to, c.TenBit, part.W, part.H, c.Seconds, job);
        });
    });

    /// <summary>Asks which part first.</summary>
    public static Task Trim(IReadOnlyList<string> paths)
    {
        if (paths.Count == 1) TrimWindow.Open(paths[0]);
        else ShortcutToast.Show(null, Loc.T("Choose one video to trim."));
        return Task.CompletedTask;
    }

    /// <param name="from">In seconds from the start of the file.</param>
    public static Task Trim(string path, double from, double length) => FileJob.Each(Loc.T("Trimming"), "\uE8C6", new[] { path }, (p, job) =>
    {
        var c = ToEncode(p, job);
        var (w, h) = ReelArgs.TrimSize(c);
        return job.Save(p, "trimmed", ".mp4", to =>
        {
            Export(ReelArgs.Trim(p, c, from, length, to), null, length, job);
            Check(c, to, c.TenBit, w, h, length, job);
        });
    });

    public static Task Loudness(IReadOnlyList<string> paths) => FileJob.Each(Loc.T("Setting the loudness"), Sound, paths, (p, job) =>
    {
        var c = Look(p, job);
        if (!c.HasSound) throw new NothingToDo(Loc.T("There is no sound in it."));
        var log = new StringBuilder();
        Ffmpeg.Export(ReelArgs.Measure(p), null, c.Seconds, job.Token, (f, _) => job.Progress(f / 2), line => { if (log.Length > 200_000) log.Clear(); log.AppendLine(line); });
        var loud = ReelLoudness.Parse(log.ToString()) ?? throw new InvalidOperationException(Loc.T("Couldn't measure it."));
        if (loud.Silent) throw new NothingToDo(Loc.T("It is silent."));
        if (loud.IsRight) throw new NothingToDo(Loc.T("It is at -14 LUFS already."));
        return job.Save(p, "-14 LUFS", ReelArgs.CopyExtension(p), to =>
        {
            Ffmpeg.Export(ReelArgs.SetLoudness(p, c, loud, to), null, c.Seconds, job.Token, (f, _) => job.Progress(0.5 + f / 2));
            CheckLength(Look(to, job), c.Seconds);
        });
    });

    public static Task ContactSheet(IReadOnlyList<string> paths) => FileJob.Each(Loc.T("Making a contact sheet"), "\uF0E2", paths, (p, job) =>
    {
        var c = Look(p, job);
        var (across, down, wide) = ReelArgs.Grid(c);
        int count = (int)Math.Clamp(c.Fps > 0 && c.VideoSeconds > 0 ? Math.Round(c.VideoSeconds * c.Fps) : across * down, 1, across * down);
        var moments = ReelArgs.Moments(c.VideoSeconds, count);
        return job.Save(p, "contact sheet", ".jpg", to =>
        {
            var pictures = new MemoryStream();
            int got = 0;
            Exception wrong = null;
            foreach (double at in moments)
            {
                job.Progress((double)got / (moments.Length + 1), Loc.F("{0} of {1}", got + 1, moments.Length));
                try
                {
                    var one = Ffmpeg.Read(ReelArgs.Tile(p, c, at, wide), job.Token);
                    if (one.Length == 0) continue;   // the sound can go on after the last picture
                    pictures.Write(one);
                    got++;
                }
                catch (InvalidOperationException ex) { wrong = ex; }   // a damaged part: the rest can still be shown
            }
            if (got == 0) throw wrong ?? new InvalidOperationException(Loc.T("ffmpeg found no picture there."));
            Ffmpeg.Export(ReelArgs.Sheet(got, across, to), pictures.ToArray(), 0, job.Token, null);
        });
    });

    public static Task Join(IReadOnlyList<string> paths)
    {
        if (paths.Count < 2) { ShortcutToast.Show(null, Loc.T("Choose two or more videos to join.")); return Task.CompletedTask; }
        var sorted = paths.OrderBy(Path.GetFileName, Comparer<string>.Create(FreeName.NaturalCompare)).ToList();
        return FileJob.Once(Loc.T("Joining clips"), Film, job =>
        {
            var clips = sorted.Select(p => (Path: p, Clip: Look(p, job))).ToList();
            var first = clips[0].Clip;
            double seconds = clips.Sum(c => c.Clip.VideoSeconds);
            if (ReelArgs.CanCopy(clips))
                return job.Save(sorted[0], "joined", ReelArgs.CopyExtension(sorted[0]), to =>
                {
                    Export(ReelArgs.JoinAsTheyAre(first, to), ReelArgs.ConcatList(sorted), seconds, job);
                    CheckLength(Look(to, job), seconds);
                });

            foreach (var (path, clip) in clips) if (Refusal(clip) is { } why) throw new InvalidOperationException(Path.GetFileName(path) + ": " + why);
            if (clips.FirstOrDefault(c => c.Clip.Colours != first.Colours) is { Clip: not null } other)
                throw new InvalidOperationException(Loc.F("“{0}” stores its colours in another way than “{1}”, so one of them would look wrong. Join these in a video editor.", Path.GetFileName(other.Path), Path.GetFileName(sorted[0])));
            if (clips.Count > ReelArgs.MostClips) throw new InvalidOperationException(Loc.F("These clips are not all alike, and then no more than {0} can be joined at once.", ReelArgs.MostClips));
            var (w, h) = ReelArgs.JoinSize(first);
            return job.Save(sorted[0], "joined", ".mp4", to =>
            {
                Export(ReelArgs.Join(clips, to), null, seconds, job);
                Check(first, to, clips.Any(c => c.Clip.TenBit), w, h, seconds, job);
            });
        });
    }

    // ---------------------------------------------------------------- the same for all

    private static ReelClip Look(string path, FileJob job) => Ffmpeg.Look(path, job.Token) ?? throw new InvalidOperationException(Loc.T("Couldn't read the details of this video."));

    private static ReelClip ToEncode(string path, FileJob job)
    {
        var c = Look(path, job);
        return Refusal(c) is { } why ? throw new InvalidOperationException(why) : c;
    }

    private static string Refusal(ReelClip c) => c.Problem switch
    {
        ReelProblem.None => null,
        ReelProblem.Unknown => Loc.T("Couldn't read the details of this video."),
        ReelProblem.DolbyVision => Loc.T("It is Dolby Vision, which would be lost. Use a video editor for this one."),
        ReelProblem.Transparent => Loc.T("Parts of it are transparent, which would be lost. Use a video editor for this one."),
        _ => Loc.T("Its colours (RGB, or more than 10 bits) would be changed. Use a video editor for this one."),
    };

    private static void Export(List<string> args, byte[] input, double seconds, FileJob job) =>
        Ffmpeg.Export(args, input, seconds, job.Token, (f, left) => job.Progress(f, left is double s ? FileActions.Left(s) : null));

    /// <summary>Looks at the finished file before it gets its name: ffmpeg says it went well too when an encoder couldn't do what it was asked.</summary>
    private static void Check(ReelClip source, string made, bool tenBit, int width, int height, double seconds, FileJob job)
    {
        var c = Ffmpeg.Look(made, job.Token);
        CheckLength(c, seconds);
        if (!ReelArgs.Kept(source, c, tenBit, width, height)) throw new InvalidOperationException(Loc.T("This ffmpeg couldn't keep the size and colours of the video, so nothing was saved."));
    }

    private static void CheckLength(ReelClip made, double seconds)
    {
        if (made == null || made.Seconds < seconds * 0.95 - 0.5) throw new InvalidOperationException(Loc.T("The new video came out too short, so nothing was saved."));
    }
}
