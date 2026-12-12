using System.Globalization;
using System.Text.RegularExpressions;

namespace PearUI.MenuBar;

/// <summary>A file a browser is still writing: what it will be called, how big it is by now and how fast it grows. Free of WPF, for the tests.</summary>
internal sealed class PartialDownload
{
    public static readonly string[] Extensions = { ".crdownload", ".part", ".partial", ".opdownload", ".tmp" };

    // Firefox puts eight random characters before the extension: "film.Ab3dEf9h.mp4.part"
    private static readonly Regex Firefox = new(@"^(?<name>.+)\.[A-Za-z0-9_-]{8}(?<ext>\.[^.]+)$", RegexOptions.Compiled);

    private long _size = -1;
    private int _grown;
    private DateTime _first, _at, _lastGrowth;
    private double _speed;

    public long Size => Math.Max(0, _size);
    /// <summary>Bytes a second, evened out.</summary>
    public double Speed => _speed;
    /// <summary>It has been growing long enough to be worth showing. A leftover, or a small file that is there at once, never gets this far.</summary>
    public bool Started { get; private set; }

    public static bool IsPartial(string file) => Extensions.Any(x => file.EndsWith(x, StringComparison.OrdinalIgnoreCase));

    /// <summary>The name the file will get, or null while the browser has not settled on one.</summary>
    public static string NameOf(string file)
    {
        string ext = Extensions.FirstOrDefault(x => file.EndsWith(x, StringComparison.OrdinalIgnoreCase));
        if (ext == null) return file;
        if (ext == ".tmp" || file.StartsWith("Unconfirmed ", StringComparison.OrdinalIgnoreCase)) return null;
        string name = file[..^ext.Length];
        if (ext == ".part" && Firefox.Match(name) is { Success: true } m) name = m.Groups["name"].Value + m.Groups["ext"].Value;
        return name.Length == 0 ? null : name;
    }

    public void Add(long size, DateTime now)
    {
        if (_size < 0) { (_size, _first, _at, _lastGrowth) = (size, now, now, now); return; }
        double dt = (now - _at).TotalSeconds;
        if (dt < 0.2) return;
        double pace = Math.Max(0, size - _size) / dt;
        _speed = _grown == 0 ? pace : _speed + (1 - Math.Exp(-dt / 4)) * (pace - _speed);
        if (size > _size) { _grown++; _lastGrowth = now; }
        if (_grown >= 2 && (now - _first).TotalSeconds >= 1.5) Started = true;
        (_size, _at) = (size, now);
    }

    /// <summary>How long nothing has come in.</summary>
    public TimeSpan Quiet(DateTime now) => _size < 0 ? TimeSpan.Zero : now - _lastGrowth;

    /// <summary>"1.4 GB", counted like File Explorer does.</summary>
    public static string Bytes(double n)
    {
        string[] units = { "bytes", "KB", "MB", "GB", "TB" };
        int u = 0;
        while (n >= 1000 && u < units.Length - 1) { n /= 1024; u++; }
        return n.ToString(u >= 2 && n < 10 ? "0.0" : "0", CultureInfo.CurrentCulture) + " " + units[u];
    }
}
