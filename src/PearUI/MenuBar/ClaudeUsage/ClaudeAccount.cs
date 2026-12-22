using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PearUI.MenuBar.ClaudeUsage;

/// <summary>Who is signed in to Claude Code on this PC, from its own settings file (no secrets in there are read).</summary>
public sealed record ClaudeAccount(string Name, string Email, string Plan, string Key)
{
    /// <summary>null when nobody is.</summary>
    public static ClaudeAccount Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("oauthAccount", out var a) || a.ValueKind != JsonValueKind.Object) return null;
            string Get(string name) => a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;
            string id = Get("accountUuid") ?? Get("emailAddress");
            if (id == null) return null;
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id + Get("organizationUuid"))))[..16];
            return new(Get("fullName") ?? Get("displayName"), Get("emailAddress"), PlanName(Get("planDisplayName"), Get("organizationType"), Get("userRateLimitTier") ?? Get("organizationRateLimitTier")), key);
        }
        catch (JsonException) { return null; }
    }

    public static string PlanName(string shown, string type, string tier)
    {
        if (shown != null) return "Claude " + shown;
        string name = type switch { "claude_max" => "Claude Max", "claude_pro" => "Claude Pro", "claude_team" => "Claude Team", "claude_enterprise" => "Claude Enterprise", _ => null };
        if (type == "claude_max" && tier != null)
            foreach (string size in new[] { "20x", "5x" })
                if (tier.EndsWith("_" + size, StringComparison.Ordinal)) return name + " " + size;
        return name;
    }
}

/// <summary>Claude Code's folder and files.</summary>
public static class ClaudeFiles
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string Folder { get; } = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } set ? set : Path.Combine(Home, ".claude");
    public static string Projects => Path.Combine(Folder, "projects");
    public const string SignInName = ".credentials.json";
    public static string SignIn => Path.Combine(Folder, SignInName);
    public static bool Installed => Directory.Exists(Folder);

    /// <summary>Claude Code keeps its settings next to its folder or, with a folder of its own, inside it: the one written last counts.</summary>
    public static ClaudeAccount Account()
    {
        foreach (var file in new[] { Path.Combine(Folder, ".claude.json"), Path.Combine(Home, ".claude.json") }.Distinct()
                     .Select(f => new FileInfo(f)).Where(f => f.Exists).OrderByDescending(f => f.LastWriteTimeUtc))
            try { if (ClaudeAccount.Parse(Encoding.UTF8.GetString(Read(file.FullName))) is { } found) return found; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // being written: the next look finds it
        return null;
    }

    /// <summary>Reads without getting in Claude's way.</summary>
    public static byte[] Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[file.Length];
        int n = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return n == bytes.Length ? bytes : bytes[..n];
    }
}
