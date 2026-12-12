using System.Globalization;

namespace PearUI.Widgets;

/// <summary>How a server is doing: fine, worth a look (a service stopped, something getting full) or in trouble (out of reach, nearly full).</summary>
public enum ServerHealth { Good, Warning, Bad }

/// <summary>
/// One look at a Linux server: what the script below prints, read back into numbers. The script only reads, and leaves nothing on the server.
/// Pure logic: this file must not use WPF, WinForms or P/Invoke (the test project compiles it on its own).
/// </summary>
public sealed class ServerReport
{
    /// <summary>Plain sh, so it runs on any distribution. Every block starts with "#name"; anything printed before the first one (a greeting) is ignored.</summary>
    public const string Script = """
        LC_ALL=C; export LC_ALL
        echo '#cpu'; head -n1 /proc/stat; sleep 1; head -n1 /proc/stat
        echo '#cores'; grep -c '^processor' /proc/cpuinfo
        echo '#memory'; grep -E '^Mem(Total|Available):' /proc/meminfo
        echo '#disks'; df -kP 2>/dev/null
        echo '#uptime'; cat /proc/uptime
        echo '#failed'; command -v systemctl >/dev/null 2>&1 && systemctl --failed --type=service --no-legend --plain 2>/dev/null
        echo '#unhealthy'; for d in podman docker; do command -v $d >/dev/null 2>&1 && $d ps --filter health=unhealthy --format '{{.Names}}' 2>/dev/null && break; done
        echo '#end'

        """;

    public const int Warn = 80, Full = 90;

    /// <summary>Percent, 0 to 100.</summary>
    public int Cpu { get; private init; }
    public int Cores { get; private init; }
    public long MemoryTotalKb { get; private init; }
    public long MemoryUsedKb { get; private init; }
    /// <summary>The fullest real disk.</summary>
    public string DiskName { get; private init; } = "/";
    public long DiskTotalKb { get; private init; }
    public long DiskUsedKb { get; private init; }
    public int Disk { get; private init; }
    public TimeSpan Uptime { get; private init; }
    /// <summary>Services that failed and containers that say they are unwell.</summary>
    public IReadOnlyList<string> Stopped { get; private init; } = Array.Empty<string>();

    public int Memory => Percent(MemoryUsedKb, MemoryTotalKb);

    /// <summary>A busy processor is not a fault, so it only ever asks for a look.</summary>
    public ServerHealth Health =>
        Memory >= Full || Disk >= Full ? ServerHealth.Bad
        : Stopped.Count > 0 || Memory >= Warn || Disk >= Warn || Cpu >= Full ? ServerHealth.Warning
        : ServerHealth.Good;

    /// <summary>Null when the text is not a whole report.</summary>
    public static ServerReport Parse(string text)
    {
        var parts = new Dictionary<string, List<string>>();
        List<string> now = null;
        foreach (var raw in (text ?? "").Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith('#')) parts[line[1..]] = now = new List<string>();
            else if (line.Length > 0) now?.Add(line);
        }
        if (!parts.ContainsKey("end")) return null;
        List<string> Part(string name) => parts.TryGetValue(name, out var l) ? l : new List<string>();

        var memory = Part("memory").Select(Words).Where(w => w.Length >= 2).ToDictionary(w => w[0], w => Number(w[1]));
        if (!memory.TryGetValue("MemTotal:", out long total) || total <= 0) return null;
        long free = memory.GetValueOrDefault("MemAvailable:");
        var disk = Fullest(Part("disks"));

        return new ServerReport
        {
            Cpu = Busy(Part("cpu")),
            Cores = (int)Number(Part("cores").FirstOrDefault()),
            MemoryTotalKb = total, MemoryUsedKb = Math.Max(0, total - free),
            DiskName = disk.Name, DiskTotalKb = disk.Total, DiskUsedKb = disk.Used, Disk = disk.Percent,
            Uptime = TimeSpan.FromSeconds(double.TryParse(Words(Part("uptime").FirstOrDefault() ?? "").FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) ? s : 0),
            Stopped = Part("failed").Select(l => Words(l)[0]).Where(n => n.EndsWith(".service")).Select(n => n[..^8]).Concat(Part("unhealthy")).Distinct().ToList(),
        };
    }

    /// <summary>The share of time the processor was not idle between two readings of /proc/stat.</summary>
    private static int Busy(List<string> lines)
    {
        if (lines.Count < 2) return 0;
        // user nice system idle iowait irq softirq steal; the guest columns after them are already counted in user
        long[] a = Words(lines[0]).Skip(1).Take(8).Select(Number).ToArray(), b = Words(lines[1]).Skip(1).Take(8).Select(Number).ToArray();
        if (a.Length < 5 || b.Length < 5) return 0;
        long all = b.Sum() - a.Sum(), idle = b[3] + b[4] - a[3] - a[4];
        return all <= 0 ? 0 : (int)Math.Round(Math.Clamp(1 - (double)idle / all, 0, 1) * 100);
    }

    private static (string Name, long Total, long Used, int Percent) Fullest(List<string> lines)
    {
        var all = lines.Select(Words).Where(w => w.Length >= 6 && w[4].EndsWith('%'))
            .Select(w => (From: w[0], Name: string.Join(' ', w.Skip(5)), Total: Number(w[1]), Used: Number(w[2]), Percent: (int)Number(w[4].TrimEnd('%')))).ToList();
        // Not the small start-up partitions, and not read-only packages, which are always 100% full.
        var real = all.Where(d => d.Name == "/" || d.From.StartsWith("/dev/") && !d.From.StartsWith("/dev/loop") && !d.Name.StartsWith("/boot") && !d.Name.StartsWith("/snap/")).ToList();
        if (real.Count == 0) return ("/", 0, 0, 0);
        var most = real.MaxBy(d => d.Percent);
        return (most.Name, most.Total, most.Used, most.Percent);
    }

    /// <summary>"user@address:2222" as the name and the port. Port 0 = whatever ssh uses by itself. An IPv6 address (more than one colon) is left whole.</summary>
    public static (string Name, int Port) Address(string typed)
    {
        string t = (typed ?? "").Trim();
        int colon = t.IndexOf(':');
        return colon > 0 && colon == t.LastIndexOf(':') && int.TryParse(t[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and < 65536
            ? (t[..colon], port) : (t, 0);
    }

    private static readonly string[] CodeHosts = { "github", "gitlab", "bitbucket", "codeberg", "azure", "git." };

    /// <summary>
    /// The first computer named in an ssh configuration that is a plain name and not a pattern: a good first guess. Not the places that only
    /// keep code, which many people have there: those are not servers to look at. Empty when there is none.
    /// </summary>
    public static string FirstHost(IEnumerable<string> config) =>
        config.Select(Words).Where(w => w.Length > 1 && w[0].Equals("Host", StringComparison.OrdinalIgnoreCase))
              .SelectMany(w => w.Skip(1)).FirstOrDefault(h => !h.Contains('*') && !h.Contains('?') && !h.StartsWith('!')
                  && !CodeHosts.Any(c => h.Contains(c, StringComparison.OrdinalIgnoreCase))) ?? "";

    private static string[] Words(string line) => line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
    private static long Number(string s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : 0;
    private static int Percent(long part, long whole) => whole <= 0 ? 0 : (int)Math.Round(100.0 * part / whole);
}
