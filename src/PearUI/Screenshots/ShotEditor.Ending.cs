using System.Windows;
using PearUI.Core;

namespace PearUI.Screenshots;

/// <summary>
/// When PearUI quits or Windows shuts down with marks that were not saved: there is no time to ask, and closing can't be stopped. Each marked
/// screenshot goes to the Screenshots folder as a new file, so nothing is lost and the original stays as it was.
/// </summary>
internal sealed partial class ShotEditor
{
    /// <summary>For all editors together. Windows ends a program that keeps it waiting for about five seconds.</summary>
    private const int Patience = 2000;

    private static readonly List<ShotEditor> Live = new();
    private static bool _listening;

    private Task<string> _writing;     // the file that is being written
    private object _writingMoment;     // and what is in it

    private void KeepMarksWhenPearUIEnds()
    {
        Live.Add(this);
        Closed += (_, _) => Live.Remove(this);
        if (_listening || Application.Current == null) return;
        _listening = true;
        // Windows may end PearUI as soon as this event is over, before any window is closed.
        Application.Current.SessionEnding += (_, _) => KeepAllMarks();
    }

    /// <summary>WPF closes the windows then whatever they answer. It has no property for it, but refuses this setting from that moment on.</summary>
    private static bool PearUIIsEnding
    {
        get
        {
            if (Application.Current is not { } app) return true;
            try { app.ShutdownMode = app.ShutdownMode; return false; }
            catch (InvalidOperationException) { return true; }
        }
    }

    private static void KeepAllMarks()
    {
        try { Task.WaitAll(Live.Select(w => w.KeepMarks()).ToArray(), Patience); }
        catch (Exception ex) { ErrorLog.Note(ex); }
    }

    /// <summary>Must not need the UI thread to finish: that is waiting for it.</summary>
    private Task KeepMarks()
    {
        try
        {
            CommitText();
            if (!_edits.Unsaved) return Task.CompletedTask;
            var writing = _writing;
            bool allInIt = writing != null && ReferenceEquals(_writingMoment, _edits.Moment);
            var picture = Finished();
            _edits.MarkSaved();   // the next window that closes does not start this again
            return Task.Run(async () =>
            {
                if (writing != null)
                    try { await writing.ConfigureAwait(false); if (allInIt) return; }
                    catch (Exception quiet) { ErrorLog.Note(quiet); }
                await ShotStore.SaveAsync(picture, null).ConfigureAwait(false);
            });
        }
        catch (Exception ex) { ErrorLog.Note(ex); return Task.CompletedTask; }
    }
}
