using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PearUI.MenuBar.ClaudeUsage;

/// <summary>
/// Adds up what Claude Code uses on this PC, from the token counts in its transcripts. Only what is added after the first look is read: the
/// transcripts that are already there can be many gigabytes. Tokens are weighed by their price, so that models and cached text compare
/// (https://platform.claude.com/docs/en/about-claude/pricing). Saved as JSON. Plain C# so the tests can link it.
/// </summary>
public sealed class LocalMeter
{
    private const int Slot = 600, FirstBuffer = 1 << 20, LongestLine = 1 << 26;   // seconds; bytes
    private static readonly TimeSpan Keep = TimeSpan.FromDays(9);

    public DateTimeOffset? StartedAt { get; set; }
    /// <summary>How far each transcript has been read.</summary>
    public Dictionary<string, long> Offsets { get; set; } = new();
    /// <summary>Cost per ten minutes (Unix time / 600).</summary>
    public Dictionary<long, double> Costs { get; set; } = new();

    [JsonIgnore] private readonly Dictionary<string, double> _seen = new();   // an answer is written once for each of its parts, with the same count
    private readonly object _gate = new();

    /// <summary>From the first whole ten minutes after <paramref name="since"/>.</summary>
    public double CostSince(DateTimeOffset since)
    {
        long from = (since.ToUnixTimeSeconds() + Slot - 1) / Slot;
        lock (_gate) return Costs.Where(c => c.Key >= from).Sum(c => c.Value);
    }

    /// <summary>Not on the UI thread.</summary>
    public void Scan(string folder, DateTimeOffset now, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder)) return;
        bool first = StartedAt == null;
        StartedAt ??= now;
        var found = new HashSet<string>();
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.jsonl", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetRelativePath(folder, file.FullName);
            found.Add(name);
            try
            {
                long length = file.Length;
                if (first) { Offsets[name] = length; continue; }
                long offset = Offsets.GetValueOrDefault(name);
                if (length > offset) Offsets[name] = ReadFrom(file.FullName, offset, ct);
                else if (length < offset) Offsets[name] = length;   // written anew
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // gone or locked: next time
        }
        foreach (string gone in Offsets.Keys.Where(k => !found.Contains(k)).ToList()) Offsets.Remove(gone);
        long oldest = (now - Keep).ToUnixTimeSeconds() / Slot;
        lock (_gate) foreach (long old in Costs.Keys.Where(k => k < oldest).ToList()) Costs.Remove(old);
        if (_seen.Count > 20000) _seen.Clear();
    }

    /// <summary>Reads whole lines and returns where the next one starts.</summary>
    private long ReadFrom(string path, long offset, CancellationToken ct)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        file.Position = offset;
        var buffer = new byte[(int)Math.Clamp(file.Length - offset, 4096, FirstBuffer)];
        int have = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (have == buffer.Length)
            {
                if (buffer.Length >= LongestLine) return file.Length;
                Array.Resize(ref buffer, buffer.Length * 2);
            }
            int n = file.Read(buffer, have, buffer.Length - have);
            if (n == 0) return offset;   // what is left is a line still being written
            have += n;
            int at = 0;
            for (int end; (end = buffer.AsSpan(at, have - at).IndexOf((byte)'\n')) >= 0; at += end + 1) AddLine(buffer.AsMemory(at, end));
            offset += at;
            have -= at;
            if (at > 0) Buffer.BlockCopy(buffer, at, buffer, 0, have);
        }
    }

    public void AddLine(ReadOnlyMemory<byte> line)
    {
        if (line.Span.IndexOf("\"type\":\"assistant\""u8) < 0 || line.Span.IndexOf("\"usage\""u8) < 0) return;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return;
            if (!message.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return;
            if (!root.TryGetProperty("timestamp", out var t) || t.ValueKind != JsonValueKind.String || !t.TryGetDateTimeOffset(out var at) || at < StartedAt) return;   // a copy of an older conversation
            double cost = Cost(Text(message, "model"), usage);
            if (cost <= 0) return;
            if (Text(message, "id") is { } id)
            {
                double before = _seen.GetValueOrDefault(id);
                if (cost <= before) return;
                _seen[id] = cost;
                cost -= before;
            }
            long slot = at.ToUnixTimeSeconds() / Slot;
            lock (_gate) Costs[slot] = Costs.GetValueOrDefault(slot) + cost;
        }
        catch (JsonException) { }
    }

    /// <summary>In dollars at the list price: only compared with itself.</summary>
    public static double Cost(string model, JsonElement usage)
    {
        model ??= "";
        bool Is(string family) => model.Contains(family, StringComparison.OrdinalIgnoreCase);
        var (input, cached) = Is("fable") || Is("mythos") ? (8.0, 0.2) : Is("sonnet") ? (2.0, 0.1) : Is("haiku") ? (0.1, 0.01) : (4.0, 0.2);
        double written = Count(usage, "cache_creation_input_tokens"), hour = 0;
        if (usage.TryGetProperty("cache_creation", out var c) && c.ValueKind == JsonValueKind.Object) hour = Math.Min(written, Count(c, "ephemeral_1h_input_tokens"));
        return (Count(usage, "input_tokens") * input + Count(usage, "output_tokens") * input * 5 + Count(usage, "cache_read_input_tokens") * cached
            + (written - hour) * input * 1.25 + hour * input * 2) / 1e6;
    }

    private static double Count(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    private static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
