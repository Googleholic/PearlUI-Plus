using PearUI.Core;
using PearUI.Native;

namespace PearUI.Shell;

/// <summary>The shortcuts for the sound output and the microphone. Windows can take a while over these, so they are never asked on the UI thread.</summary>
internal static class SoundActions
{
    private static readonly object OneAtATime = new();   // two quick presses go two outputs on

    /// <summary>Makes the next playback device the one in use, and says which it is.</summary>
    public static Task<ActionResult> NextOutput() => Task.Run(() =>
    {
        lock (OneAtATime)
        {
            var all = AudioVolume.GetOutputs();
            if (all.Count == 0) return ActionResult.Failed(Loc.T("No sound output found"));
            if (all.Count == 1) return ActionResult.Failed(Loc.F("{0} is the only sound output", all[0].Name));
            var next = all[(all.FindIndex(d => d.IsDefault) + 1) % all.Count];
            bool taken = AudioVolume.SetDefaultOutput(next.Id);
            // What Windows says now, not what was asked for. It can be a moment behind.
            for (int i = 0; i < 8; i++)
            {
                if (AudioVolume.GetOutputs().Any(d => d.IsDefault && d.Id == next.Id))
                    return taken ? ActionResult.Done(next.Name) : ActionResult.Failed(Loc.F("{0} is on, but not for every kind of sound", next.Name));
                Thread.Sleep(60);
            }
            return ActionResult.Failed(Loc.F("Couldn't switch the sound to {0}", next.Name));
        }
    });

    /// <summary>Mutes every microphone, or turns them all on when they are all muted.</summary>
    public static async Task<ActionResult> ToggleMicrophone()
    {
        var result = await Task.Run(() =>
        {
            lock (OneAtATime)
            {
                bool mute = !AudioVolume.GetMicMute();
                AudioVolume.SetMicMute(mute);
                // Without a microphone this stays "not muted" as well.
                if (AudioVolume.GetMicMute() != mute) return ActionResult.Failed(mute ? Loc.T("Couldn't mute the microphone. Is one connected?") : Loc.T("Couldn't turn the microphone on"));
                return ActionResult.Done(mute ? Loc.T("Microphone muted") : Loc.T("Microphone on"));
            }
        });
        MenuBar.StatusFeed.Forget();   // the menu bar shows it at its next look
        return result;
    }
}
