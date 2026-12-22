using System.Globalization;
using System.Windows;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;

namespace PearUI.Actions;

/// <summary>Pastes a saved text into the window that was in front when search opened. Nothing listens to the keyboard: a code is only typed in search.</summary>
internal static class Snippets
{
    public static async void Paste(UserAction snippet, string typed, IntPtr window)
    {
        try
        {
            string clipboard = null;
            if (SnippetText.Uses(snippet.Target, "clipboard")) try { clipboard = Clipboard.GetText(); } catch { }   // another program holds it
            var (text, back) = SnippetText.Fill(snippet.Target, typed, clipboard, DateTime.Now, CultureInfo.CurrentCulture);
            if (text.Length == 0) return;
            try { Clipboard.SetText(text); }
            catch { Outcome.Failed(null, snippet.Name, UserActions.Glyph(snippet.Kind), Loc.T("Another program is using the clipboard. Try again.")); return; }
            if (window == IntPtr.Zero || !Win32.IsWindow(window)) { ShortcutToast.Show(null, Loc.T("Copied. Press Ctrl+V where you want it.")); return; }
            Win32.ActivateWindow(window);
            for (int i = 0; i < 25 && Win32.GetForegroundWindow() != window; i++) await Task.Delay(15);
            await Task.Delay(60);   // the window gives the focus back to its field
            // Never into another window than the one it was meant for.
            if (Win32.GetForegroundWindow() != window) { ShortcutToast.Show(null, Loc.T("Copied. Press Ctrl+V where you want it.")); return; }
            Win32.PressKeys(Keys.Ctrl, (byte)'V');
            if (back == 0) return;
            await Task.Delay(250);
            for (int i = 0; i < back && Win32.GetForegroundWindow() == window; i++) Win32.PressKeys(0x25 /* left */);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }
}
