using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PearUI.Core;

namespace PearUI.Automation.Away;

/// <summary>The user's bot and chat, on the drive only as Windows encrypts it for this Windows account. Not in settings.json. Off the UI thread.</summary>
internal static class TelegramAccount
{
    private sealed class Saved { public string Token { get; set; } public string Chat { get; set; } }

    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(SettingsStore.Folder, "telegram.dat");

    /// <summary>Null when nothing is saved, or when it was made by another Windows account.</summary>
    public static (string Token, string Chat)? Read()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                var saved = JsonSerializer.Deserialize<Saved>(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser));
                return AwayLogic.LooksLikeToken(saved?.Token) && AwayLogic.LooksLikeChat(saved.Chat) ? (saved.Token, saved.Chat) : null;
            }
            catch { return null; }   // an exception about this file has no place in the log
        }
    }

    public static bool Write(string token, string chat)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(SettingsStore.Folder);
                AtomicFile.Write(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Saved { Token = token, Chat = chat })), null, DataProtectionScope.CurrentUser));
                return true;
            }
            catch { return false; }
        }
    }

    public static bool Forget()
    {
        lock (Gate)
        {
            try { File.Delete(FilePath); return true; }
            catch { return false; }
        }
    }
}

/// <summary>Sends one message to Telegram and to nowhere else. The token is part of the address there, so no exception of this class leaves it or is logged.</summary>
internal static class TelegramSender
{
    private static readonly Lazy<HttpClient> Client = new(() => new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20) })
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 64 * 1024,
        DefaultRequestVersion = HttpVersion.Version11,
    });

    public static async Task<TelegramReply> SendAsync(string token, string chat, string text)
    {
        if (!AwayLogic.LooksLikeToken(token)) return new(TelegramEnd.WrongToken);
        if (!AwayLogic.LooksLikeChat(chat)) return new(TelegramEnd.WrongChat);
        try
        {
            string json = JsonSerializer.Serialize(new { chat_id = chat, text, link_preview_options = new { is_disabled = true } });
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var answer = await Client.Value.PostAsync("https://api.telegram.org/bot" + token + "/sendMessage", content).ConfigureAwait(false);
            return TelegramReply.From((int)answer.StatusCode, await answer.Content.ReadAsStringAsync().ConfigureAwait(false));
        }
        catch { return new(TelegramEnd.NoAnswer); }
    }
}
