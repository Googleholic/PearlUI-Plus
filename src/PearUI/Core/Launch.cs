using System.Diagnostics;
using System.IO;
using System.Windows;
using PearUI.Native;

namespace PearUI.Core;

/// <summary>Helpers to start apps, open URIs and perform power actions.</summary>
public static class Launch
{
    public static void Open(string target, string args = null)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        if (Path.IsPathFullyQualified(target)) DriveAnswer.For(target, kind => Open(target, args, kind));
        else Open(target, args, DriveAnswer.Kind.Missing);   // an address, a shell: folder or a program Windows finds by name
    }

    private static void Open(string target, string args, DriveAnswer.Kind kind)
    {
        try
        {
            if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = true });
                return;
            }
            // Straight to Finder, without asking Windows to ask us.
            if (string.IsNullOrEmpty(args) && SettingsStore.Current.FoldersInFinder && kind == DriveAnswer.Kind.Folder) { global::PearUI.Finder.FinderWindow.ShowFolder(target); return; }
            var psi = new ProcessStartInfo(target) { UseShellExecute = true };
            if (!string.IsNullOrEmpty(args)) psi.Arguments = args;
            if (kind == DriveAnswer.Kind.File) psi.WorkingDirectory = Path.GetDirectoryName(target);
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Loc.F("Couldn't open \"{0}\".\n\n{1}", target, ex.Message), "PearUI", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>The program file an app is started from (null for Store apps, which have none Windows can elevate).</summary>
    public static string AdminExe(string exePath, string aumid = null)
    {
        string exe = exePath ?? (aumid != null ? AppCatalog.ResolveAppsFolderPath(aumid) : null);
        return !string.IsNullOrEmpty(exe) && File.Exists(exe) ? exe : null;
    }

    /// <summary>Starts a program with administrator rights (Windows asks for permission). Cancelling that is not an error.</summary>
    public static void RunAsAdmin(string exe)
    {
        if (string.IsNullOrEmpty(exe)) return;
        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(exe) ?? "" });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { }   // the permission prompt was cancelled
        catch (Exception ex)
        {
            MessageBox.Show(Loc.F("Couldn't start \"{0}\" as administrator.\n\n{1}", exe, ex.Message), "PearUI", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Opens PearUI Terminal (in <paramref name="directory"/> when given, as a new tab if it is already open); if it can't start, falls back to Command Prompt.</summary>
    public static void Terminal(bool newTab = false, string directory = null)
    {
        try { global::PearUI.Terminal.TerminalWindow.ShowOrActivate(newTab, directory); }
        catch { try { Process.Start(new ProcessStartInfo("cmd.exe") { UseShellExecute = true }); } catch (Exception quiet) { ErrorLog.Note(quiet); } }
    }

    /// <summary>Shows a file or folder where it is, selected: in Finder when that opens folders (Settings → General), otherwise in File Explorer.</summary>
    public static void Reveal(string path)
    {
        if (!SettingsStore.Current.FoldersInFinder) { RevealInExplorer(path); return; }
        DriveAnswer.For(path, kind =>
        {
            if (kind == DriveAnswer.Kind.Missing) return;
            string folder = Path.GetDirectoryName(path.TrimEnd('\\'));
            if (folder == null) global::PearUI.Finder.FinderWindow.ShowFolder(path); else global::PearUI.Finder.FinderWindow.ShowFolder(folder, new[] { path.TrimEnd('\\') });
        });
    }

    public static string RevealLabel => SettingsStore.Current.FoldersInFinder ? "Show in Finder" : "Show in File Explorer";

    public static void RevealInExplorer(string path)
    {
        DriveAnswer.For(path, kind =>
        {
            if (kind != DriveAnswer.Kind.Missing) Process.Start("explorer.exe", $"/select,\"{path}\"");
        });
    }

    public static void Settings(string page = "") => Open("ms-settings:" + page);

    [System.Runtime.InteropServices.DllImport("powrprof.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.U1)] private static extern bool GetPwrCapabilities(IntPtr caps);

    /// <summary>Whether this PC has a classic sleep state (S1 to S3) or hibernation. Many laptops only have Modern Standby, which the classic call cannot enter.</summary>
    private static bool HasClassicSleep()
    {
        IntPtr caps = System.Runtime.InteropServices.Marshal.AllocHGlobal(128);
        try
        {
            for (int i = 0; i < 128; i++) System.Runtime.InteropServices.Marshal.WriteByte(caps, i, 0);
            if (!GetPwrCapabilities(caps)) return true;   // unknown: just try
            // SYSTEM_POWER_CAPABILITIES: PowerButton, SleepButton, Lid, then SystemS1, S2, S3, S4
            for (int i = 3; i <= 6; i++) if (System.Runtime.InteropServices.Marshal.ReadByte(caps, i) != 0) return true;
            return false;
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(caps); }
    }

    public static void Sleep()
    {
        if (HasClassicSleep()) { Win32.SetSuspendState(false, false, false); return; }
        // Modern Standby has no call that goes there directly: lock the PC (the screen stays on, showing the lock screen),
        // and Windows drops into its low-power state by itself after the idle time set in Windows.
        Lock();
    }

    public static void Lock() => Win32.LockWorkStation();

    /// <summary>Restart, shut down and log out open the full-screen power menu with a countdown (click again to go right away).</summary>
    public static void Restart() => PearUI.App.Instance.ShowPowerMenu(PearUI.Shell.PowerAction.Restart);
    public static void ShutDown() => PearUI.App.Instance.ShowPowerMenu(PearUI.Shell.PowerAction.ShutDown);
    public static void LogOut() => PearUI.App.Instance.ShowPowerMenu(PearUI.Shell.PowerAction.LogOut);

    public static void RestartNow() => Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false });
    public static void ShutDownNow() => Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
    public static void LogOutNow() => Process.Start(new ProcessStartInfo("shutdown", "/l") { CreateNoWindow = true, UseShellExecute = false });
}
