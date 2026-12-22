using System.Globalization;
using System.Text.Json;

namespace PearUI.MenuBar.ClaudeUsage;

/// <summary>One limit: how much is used (0-100) and when it starts again.</summary>
public sealed record UsageWindow(double Percent, DateTimeOffset? ResetsAt);

/// <summary>A weekly limit of one model, by the name Anthropic gives it.</summary>
public sealed record ModelUsage(string Name, double Percent);

/// <summary>What Anthropic said the limits were at one moment. A limit that doesn't apply to the account is null.</summary>
public sealed record UsageReading(DateTimeOffset At, UsageWindow Session, UsageWindow Weekly, IReadOnlyList<ModelUsage> Models);

public enum UsageState { Ok, NotSignedIn, SignInExpired, Refused, RateLimited, Offline, Unreadable }

public sealed record UsageAnswer(UsageState State, UsageReading Reading = null, TimeSpan? RetryAfter = null);

/// <summary>Where the limits come from.</summary>
public interface IClaudeUsageSource
{
    Task<UsageAnswer> ReadAsync(CancellationToken ct);
}

/// <summary>Reads the answer Claude Code's own /usage screen is made from. Plain C# so the tests can link it.</summary>
public static class UsageJson
{
    /// <summary>null when there is no limit in it that is understood.</summary>
    public static UsageReading Parse(string json, DateTimeOffset at)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var session = Window(root, "five_hour", "utilization");
            var weekly = Window(root, "seven_day", "utilization");
            var models = new List<ModelUsage>();
            if (root.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Array)
                foreach (var limit in limits.EnumerateArray())
                {
                    if (limit.ValueKind != JsonValueKind.Object) continue;
                    var window = Read(limit, "percent");
                    if (window == null) continue;
                    switch (Text(limit, "kind"))
                    {
                        case "session": session ??= window; break;
                        case "weekly_all": weekly ??= window; break;
                        case "weekly_scoped": if (ModelName(limit) is { } name) models.Add(new(name, window.Percent)); break;
                    }
                }
            if (models.Count == 0)
                foreach (var (key, name) in new[] { ("seven_day_opus", "Opus"), ("seven_day_sonnet", "Sonnet") })
                    if (Window(root, key, "utilization") is { } w) models.Add(new(name, w.Percent));
            return session == null && weekly == null ? null : new(at, session, weekly, models);
        }
        catch (JsonException) { return null; }
    }

    private static UsageWindow Window(JsonElement root, string name, string percent) =>
        root.TryGetProperty(name, out var w) && w.ValueKind == JsonValueKind.Object ? Read(w, percent) : null;

    private static UsageWindow Read(JsonElement w, string percent)
    {
        if (!w.TryGetProperty(percent, out var p) || p.ValueKind != JsonValueKind.Number || !p.TryGetDouble(out double used)) return null;
        DateTimeOffset? resets = DateTimeOffset.TryParse(Text(w, "resets_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var r) ? r : null;
        return new(Math.Clamp(used, 0, 100), resets);
    }

    private static string ModelName(JsonElement limit) =>
        limit.TryGetProperty("scope", out var scope) && scope.ValueKind == JsonValueKind.Object
        && scope.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.Object ? Text(model, "display_name") : null;

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
