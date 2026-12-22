using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace PearUI.Core;

/// <summary>A newer PearUI release found on GitHub.</summary>
internal sealed record ReleaseInfo(Version Version, string Tag, string Notes, string PageUrl, string AssetName, string AssetUrl, long AssetSize, string Sha256);

/// <summary>
/// Over-the-air updates: asks GitHub whether a newer release exists, downloads its installer, checks it, and runs it quietly
/// so PearUI restarts on the new version. Only the project's own GitHub releases are trusted.
/// </summary>
internal static class Updater
{
    // Fork: a copy people downloaded from us follows our releases. One built from source follows the original project's, see ForkUpdate.
    private static readonly string ForkRepo = typeof(Updater).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "PearUI.ForkRelease")?.Value;
    private static readonly string Repo = string.IsNullOrEmpty(ForkRepo) ? "guruswarupa/PearUI" : ForkRepo;
    private static readonly HttpClient Http = CreateClient();

    // For testing the update flow against a local server. Not in the app people install: a setting that any program can change must not decide where
    // updates come from.
#if DEBUG || PEARUI_TESTS
    private static string TestServer => Environment.GetEnvironmentVariable("PEARUI_UPDATE_API");
#else
    private static string TestServer => null;
#endif
    private static string ApiUrl => TestServer ?? $"https://api.github.com/repos/{Repo}/releases/latest";
    private static bool IsTestServer => TestServer != null;

    private static HttpClient CreateClient()
    {
        var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PearUI-Updater", "1"));   // GitHub requires a user agent; no personal details
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    /// <summary>The version of the running app (always four parts; <see cref="ForkVersion.Text"/> to show it).</summary>
    public static Version Current
    {
        get
        {
            return ForkVersion.Full(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0));
        }
    }

    /// <summary>True when the newest release's installer may replace this copy: only for our own releases, the original's would undo our changes.</summary>
    public static bool CanSelfUpdate => !string.IsNullOrEmpty(ForkRepo);

    /// <summary>Where to report a problem with this copy: never to the original project.</summary>
    public static string IssuesUrl => ForkVersion.RepoUrl + "/issues/new/choose";

    /// <summary>The newest release if it is newer than this app, otherwise null. Throws when GitHub can't be reached.</summary>
    public static async Task<ReleaseInfo> CheckAsync(CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync(ApiUrl, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;   // no release published yet
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;

        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (ForkVersion.Parse(tag) is not { } version || version <= Current) return null;

        // The Windows installer among the release's files.
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            string name = asset.GetProperty("name").GetString() ?? "";
            if (!name.StartsWith("PearUI-Setup-", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            string digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
            string notes = root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
            // The changelog lists every version between yours and the newest, in plain words; the release's own text is the fallback.
            string fromChangelog = await WhatsNewAsync(version, ct);
            if (!string.IsNullOrWhiteSpace(fromChangelog)) notes = fromChangelog;
            return new ReleaseInfo(
                version, tag,
                notes,
                root.TryGetProperty("html_url", out var html) ? html.GetString() ?? "" : $"https://github.com/{Repo}/releases/latest",
                name, asset.GetProperty("browser_download_url").GetString() ?? "", asset.TryGetProperty("size", out var size) ? size.GetInt64() : 0,
                digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..] : "");
        }
        return null;   // a release without an installer is not an update
    }

    /// <summary>
    /// The changelog entries of every version newer than this one, up to <paramref name="latest"/>, read from the project's
    /// CHANGELOG.md on GitHub. Returns an empty string when it can't be read (offline, a test server, or no matching entries).
    /// </summary>
    private static async Task<string> WhatsNewAsync(Version latest, CancellationToken ct)
    {
        if (IsTestServer || CanSelfUpdate) return "";   // our releases say what is new themselves; the changelog is the original project's
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            string md = await Http.GetStringAsync($"https://raw.githubusercontent.com/{Repo}/main/CHANGELOG.md", cts.Token);

            var sb = new System.Text.StringBuilder();
            bool include = false;
            bool sawNewest = false;
            foreach (var raw in md.Replace("\r", "").Split('\n'))
            {
                var h = System.Text.RegularExpressions.Regex.Match(raw, @"^##\s*\[(\d+\.\d+(?:\.\d+)?)\]");
                if (raw.StartsWith("## "))
                {
                    include = h.Success && Version.TryParse(h.Groups[1].Value, out var v) &&
                              ForkVersion.Full(v) is var nv && nv > Current && nv <= latest;
                    if (include) { sawNewest = true; sb.AppendLine().AppendLine("Version " + h.Groups[1].Value); }
                    continue;
                }
                if (include) sb.AppendLine(raw);
            }
            string text = sb.ToString().Trim();
            if (sawNewest) return text;

            // The newest version has no entry yet (tagged before the heading was renamed): what is under [Unreleased] is that release.
            var unreleased = new System.Text.StringBuilder();
            bool inUnreleased = false;
            foreach (var raw in md.Replace("\r", "").Split('\n'))
            {
                if (raw.StartsWith("## ")) { inUnreleased = raw.Contains("[Unreleased]", StringComparison.OrdinalIgnoreCase); continue; }
                if (inUnreleased) unreleased.AppendLine(raw);
            }
            string extra = unreleased.ToString().Trim();
            if (extra.Length == 0) return text;
            return ("Version " + latest.ToString(3) + Environment.NewLine + extra + (text.Length > 0 ? Environment.NewLine + Environment.NewLine + text : "")).Trim();
        }
        catch { return ""; }
    }

    private const string FolderName = "PearUI-update";

    // The installers that passed their check, and the checksum they passed with: looked at again just before one is run.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Checked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Downloads the installer to a temporary folder and checks its size and checksum. Returns its path.</summary>
    public static async Task<string> DownloadAsync(ReleaseInfo release, IProgress<double> progress, CancellationToken ct = default)
    {
        if (!IsTestServer && !IsTrustedHost(new Uri(release.AssetUrl).Host)) throw new InvalidOperationException(Loc.T("The update is not hosted on GitHub."));

        // GitHub gives every release file a checksum. Without one there is nothing to check the installer against, so it is not run.
        if (string.IsNullOrEmpty(release.Sha256)) throw new InvalidDataException(Loc.T("This update has no checksum to check it with, so it was not installed."));

        // A new folder each time, with a name nobody can know beforehand: nothing can be waiting in it.
        string dir = Directory.CreateTempSubdirectory(FolderName + "-").FullName;
        try { return await DownloadToAsync(dir, release, progress, ct); }
        catch
        {
            try { Directory.Delete(dir, true); } catch (Exception quiet) { ErrorLog.Note(quiet); }
            throw;
        }
    }

    private static async Task<string> DownloadToAsync(string dir, ReleaseInfo release, IProgress<double> progress, CancellationToken ct)
    {
        string file = Path.Combine(dir, Path.GetFileName(release.AssetName));
        string part = file + ".part";

        using (var resp = await Http.GetAsync(release.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            string finalHost = resp.RequestMessage?.RequestUri?.Host ?? "";
            if (!IsTestServer && !IsTrustedHost(finalHost)) throw new InvalidOperationException(Loc.T("The update was redirected away from GitHub."));

            long total = resp.Content.Headers.ContentLength ?? release.AssetSize;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(part);
            var buffer = new byte[81920];
            long done = 0;
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            while (true)
            {
                // The client's own time limit ends with the headers: without this a connection that goes quiet would hang the update for ever.
                stall.CancelAfter(TimeSpan.FromSeconds(60));
                int read;
                try { read = await src.ReadAsync(buffer, stall.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException(Loc.T("The download stopped. Check the internet connection and try again.")); }
                if (read == 0) break;
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                if (total > 0) progress?.Report((double)done / total);
            }
        }

        // The file must be the size GitHub reported and match its checksum.
        var info = new FileInfo(part);
        if (release.AssetSize > 0 && info.Length != release.AssetSize) throw new InvalidDataException(Loc.T("The download is incomplete."));
        string actual;
        await using (var fs = File.OpenRead(part)) actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
        if (!actual.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(Loc.T("The download does not match its checksum."));

        File.Move(part, file, true);
        Checked[file] = actual;
        return file;
    }

    private static bool IsTrustedHost(string host) =>
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Starts the installer quietly and hands over to it. The caller must quit PearUI right after. The installer keeps your
    /// settings and your earlier choices (it does not set up the Terminal or Linux tools again), then starts PearUI.
    /// </summary>
    public static void RunInstaller(string installer)
    {
        using var held = OpenChecked(installer);   // nobody can change or replace it until it has started
        var psi = new ProcessStartInfo(installer) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(installer)! };
        psi.ArgumentList.Add("/VERYSILENT");
        psi.ArgumentList.Add("/SUPPRESSMSGBOXES");
        psi.ArgumentList.Add("/NORESTART");
        psi.ArgumentList.Add("/TASKS=");        // no optional extras again: only the program files are replaced
        psi.ArgumentList.Add("/restart=1");     // start PearUI again when finished
        Process.Start(psi);
    }

    /// <summary>Opens an installer from <see cref="DownloadAsync"/> so that it can't be written to, after checking that it is still the same file.</summary>
    internal static FileStream OpenChecked(string installer)
    {
        var file = new FileStream(installer, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (Checked.TryGetValue(installer, out var sha) && Convert.ToHexString(SHA256.HashData(file)) == sha) return file;
            throw new InvalidDataException(Loc.T("The download does not match its checksum."));
        }
        catch { file.Dispose(); throw; }
    }

    /// <summary>Removes installers left over from earlier updates.</summary>
    public static void CleanUp()
    {
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(Path.GetTempPath(), FolderName + "*"))
                if (Path.GetFileName(dir) == FolderName || Path.GetFileName(dir).StartsWith(FolderName + "-", StringComparison.Ordinal))
                    try { Directory.Delete(dir, true); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }
}
