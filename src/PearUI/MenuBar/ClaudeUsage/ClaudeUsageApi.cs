using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace PearUI.MenuBar.ClaudeUsage;

/// <summary>
/// The limits as Claude Code's /usage screen gets them: one request to Anthropic with the sign-in Claude Code keeps on this PC. The sign-in is a
/// secret. It is read for the request and dropped after it, goes to Anthropic's own host over HTTPS only, and nothing about it is logged: that is
/// why failures here become a state and never an error text. The file is only read; renewing the sign-in is left to Claude Code.
/// </summary>
internal sealed class ClaudeUsageApi : IClaudeUsageSource
{
    private static readonly Uri Address = new("https://api.anthropic.com/api/oauth/usage");
    private const int LongestAnswer = 1 << 20;

    // No redirects: the sign-in must not follow one to another host.
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = LongestAnswer };

    public async Task<UsageAnswer> ReadAsync(CancellationToken ct)
    {
        try
        {
            using var ask = new HttpRequestMessage(HttpMethod.Get, Address);
            var state = SignIn(ask);
            if (state != UsageState.Ok) return new(state);
            ask.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
            ask.Headers.TryAddWithoutValidation("User-Agent", "PearUI/1");
            using var answer = await Http.SendAsync(ask, ct).ConfigureAwait(false);
            switch (answer.StatusCode)
            {
                case HttpStatusCode.OK:
                    var reading = UsageJson.Parse(await answer.Content.ReadAsStringAsync(ct).ConfigureAwait(false), DateTimeOffset.Now);
                    return reading == null ? new(UsageState.Unreadable) : new(UsageState.Ok, reading);
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden: return new(UsageState.Refused);
                case HttpStatusCode.TooManyRequests:
                    var after = answer.Headers.RetryAfter;
                    return new(UsageState.RateLimited, RetryAfter: after?.Delta ?? (after?.Date is { } date ? date - DateTimeOffset.Now : null));
                default: return new(UsageState.Offline);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return new(UsageState.Offline); }
    }

    /// <summary>Puts the sign-in on the request.</summary>
    private static UsageState SignIn(HttpRequestMessage ask)
    {
        byte[] file = null;
        try
        {
            if (!File.Exists(ClaudeFiles.SignIn)) return UsageState.NotSignedIn;
            file = ClaudeFiles.Read(ClaudeFiles.SignIn);
            using var doc = JsonDocument.Parse(file);
            if (!doc.RootElement.TryGetProperty("claudeAiOauth", out var o) || o.ValueKind != JsonValueKind.Object) return UsageState.NotSignedIn;
            if (!o.TryGetProperty("accessToken", out var token) || token.ValueKind != JsonValueKind.String || token.ValueEquals("")) return UsageState.NotSignedIn;
            if (o.TryGetProperty("expiresAt", out var e) && e.TryGetInt64(out long until) && until <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) return UsageState.SignInExpired;
            return ask.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token.GetString()) ? UsageState.Ok : UsageState.NotSignedIn;
        }
        catch { return UsageState.NotSignedIn; }
        finally { if (file != null) CryptographicOperations.ZeroMemory(file); }
    }
}
