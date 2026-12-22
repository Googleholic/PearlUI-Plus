using System.IO;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.Win32;

namespace PearUI.Core;

/// <summary>
/// Passes a click on a notification on to the app that sent it, the way Windows does: with the app's own note about what the notification was
/// for, so the app opens that message, file or page instead of only coming to the front. There are three ways an app can ask for this:
///  • a web address or app link in the notification itself;
///  • a "toast activator", a COM class named in the registry, in the app's Start menu shortcut or in its package;
///  • for Store apps without one, starting the app with the note.
/// </summary>
internal static class ToastClick
{
    [ComImport, Guid("53E31837-6600-4A81-9395-75CFFE746F94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface INotificationActivationCallback
    {
        [PreserveSig] int Activate([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string invokedArgs, IntPtr data, uint count);
    }

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint processId);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct PropertyKey { public Guid Set; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVariant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Pointer; }

    [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr result);
    [DllImport("ole32.dll")] private static extern int CoAllowSetForegroundWindow(IntPtr unknown, IntPtr reserved);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bind, uint flags, ref Guid iid, out IPropertyStore store);

    private static readonly Guid AppModelSet = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    private static readonly Guid ActivationManager = new("45BA127D-10A8-46EA-8AB7-56EA9078943C");

    /// <summary>True when the app has taken the click. False when it offers no way to: then the caller brings the app to the front instead.</summary>
    public static async Task<bool> TryAsync(NotificationItem n)
    {
        try
        {
            if (string.Equals(n.ActivationType, "protocol", StringComparison.OrdinalIgnoreCase))
                return Uri.TryCreate(n.Launch, UriKind.Absolute, out var link) && !link.IsFile && await Windows.System.Launcher.LaunchUriAsync(link);

            return await Task.Run(() =>
            {
                string launch = n.Launch ?? "";
                var (activator, storeApp) = Find(n.Aumid);
                if (activator is { } id) return Activate(id, n.Aumid, launch);
                return storeApp && launch.Length > 0 && Start(n.Aumid, launch);
            });
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); return false; }
    }

    private static bool Activate(Guid clsid, string aumid, string launch)
    {
        var iid = typeof(INotificationActivationCallback).GUID;
        if (CoCreateInstance(ref clsid, IntPtr.Zero, 4 /* CLSCTX_LOCAL_SERVER */, ref iid, out IntPtr p) != 0 || p == IntPtr.Zero) return false;
        try
        {
            CoAllowSetForegroundWindow(p, IntPtr.Zero);   // the click was here, so the app may come to the front
            return ((INotificationActivationCallback)Marshal.GetObjectForIUnknown(p)).Activate(aumid, launch, IntPtr.Zero, 0) >= 0;
        }
        finally { Marshal.Release(p); }
    }

    private static bool Start(string aumid, string launch)
    {
        var manager = (IApplicationActivationManager)Activator.CreateInstance(Type.GetTypeFromCLSID(ActivationManager));
        return manager.ActivateApplication(aumid, launch, 0, out _) >= 0;
    }

    // ---------- which class an app answers with ----------
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (Guid? Activator, bool StoreApp)> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Looks up how an app takes clicks as soon as it shows a notification: reading the Start menu's shortcuts takes a second or so, too long to wait for after the click.</summary>
    public static void Prepare(string aumid)
    {
        if (string.IsNullOrEmpty(aumid) || Known.ContainsKey(aumid)) return;
        Task.Run(() => { try { Find(aumid); } catch (Exception quiet) { ErrorLog.Note(quiet); } });
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> Unanswered = new(StringComparer.OrdinalIgnoreCase);
    private const long AskAgain = 10 * 60_000;   // ms

    /// <summary>Remembered for good once found. An app without one may still be installing or updating: it is looked up again after a while.</summary>
    private static (Guid? Activator, bool StoreApp) Find(string aumid)
    {
        if (Known.TryGetValue(aumid, out var known)) return known;
        if (Unanswered.TryGetValue(aumid, out long since) && Environment.TickCount64 - since < AskAgain) return (null, false);
        var found = LookUp(aumid);
        if (found.Activator != null || found.StoreApp) Known[aumid] = found;
        else Unanswered[aumid] = Environment.TickCount64;
        return found;
    }

    private static (Guid? Activator, bool StoreApp) LookUp(string aumid)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var k = root.OpenSubKey(@"Software\Classes\AppUserModelId\" + aumid);
            if (Guid.TryParse(k?.GetValue("CustomActivator") as string, out var id)) return (id, false);
        }
        return aumid.Contains('!') ? FromPackage(aumid) : (FromShortcut(aumid), false);
    }

    private static (Guid?, bool) FromPackage(string aumid)
    {
        int bang = aumid.IndexOf('!');
        string family = aumid[..bang], app = aumid[(bang + 1)..];
        var package = new Windows.Management.Deployment.PackageManager().FindPackagesForUser("", family).FirstOrDefault();
        if (package == null) return (null, false);
        return ReadManifest(XDocument.Load(Path.Combine(package.InstalledLocation.Path, "AppxManifest.xml")), app);
    }

    /// <summary>The activator of one app of a package, and whether it is a real Store app (a desktop program in a package gets its note on the command line, where it may mean something else).</summary>
    internal static (Guid? Activator, bool StoreApp) ReadManifest(XDocument manifest, string appId)
    {
        var app = manifest.Descendants().FirstOrDefault(e => e.Name.LocalName == "Application" && string.Equals((string)e.Attribute("Id"), appId, StringComparison.OrdinalIgnoreCase));
        if (app == null) return (null, false);
        string clsid = app.Descendants().Select(e => (string)e.Attribute("ToastActivatorCLSID")).FirstOrDefault(v => v != null);
        string entry = (string)app.Attribute("EntryPoint");
        bool desktop = string.IsNullOrEmpty(entry) || entry.Equals("Windows.FullTrustApplication", StringComparison.OrdinalIgnoreCase)
                       || app.Attributes().Any(a => a.Name.LocalName is "TrustLevel" && a.Value == "mediumIL");
        return (Guid.TryParse(clsid, out var id) ? id : null, !desktop);
    }

    private static readonly object Scanning = new();
    private static Dictionary<string, Guid> _shortcuts;
    private static DateTime _scanned;

    private static Guid? FromShortcut(string aumid)
    {
        lock (Scanning)   // one look through the Start menu serves every app; look again only for one that may have been installed since
        {
            if (_shortcuts == null || !_shortcuts.ContainsKey(aumid) && DateTime.UtcNow - _scanned > TimeSpan.FromMinutes(1))
            {
                _shortcuts = ScanShortcuts();
                _scanned = DateTime.UtcNow;
            }
            return _shortcuts.TryGetValue(aumid, out var id) ? id : null;
        }
    }

    private static Dictionary<string, Guid> ScanShortcuts()
    {
        var found = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[] { Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu })
        {
            var files = new DirectoryInfo(Environment.GetFolderPath(folder)).EnumerateFiles("*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });
            foreach (var f in files)
            {
                try
                {
                    var iid = typeof(IPropertyStore).GUID;
                    if (SHGetPropertyStoreFromParsingName(f.FullName, IntPtr.Zero, 0, ref iid, out var store) != 0) continue;
                    try
                    {
                        if (Read(store, 5 /* the app's id */, p => p.Type == 31 ? Marshal.PtrToStringUni(p.Pointer) : null) is not { Length: > 0 } app) continue;
                        if (Read(store, 26 /* its activator */, p => p.Type == 72 ? Marshal.PtrToStructure<Guid>(p.Pointer) : (Guid?)null) is { } id) found.TryAdd(app, id);
                    }
                    finally { Marshal.ReleaseComObject(store); }
                }
                catch (Exception quiet) { ErrorLog.Note(quiet); }
            }
        }
        return found;
    }

    private static T Read<T>(IPropertyStore store, uint id, Func<PropVariant, T> convert)
    {
        var key = new PropertyKey { Set = AppModelSet, Id = id };
        if (store.GetValue(ref key, out var value) != 0) return default;
        try { return convert(value); }
        finally { PropVariantClear(ref value); }
    }
}
