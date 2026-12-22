using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

/// <summary>An update is a program from the internet: only a newer one, from GitHub, that matches its checksum may be run. Uses a server of its own on this PC.</summary>
public sealed class UpdaterTests : IDisposable
{
    private const string Setting = "PEARUI_UPDATE_API";
    private readonly HttpListener _server = new();
    private readonly string _url;
    private readonly string _name = $"PearUI-Setup-{Guid.NewGuid():N}.exe";
    private readonly byte[] _installer = Encoding.ASCII.GetBytes("not really an installer");
    private string _release;   // null: no release (404)

    public UpdaterTests()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        _url = $"http://localhost:{port}/";
        _server.Prefixes.Add(_url);
        _server.Start();
        _ = Task.Run(Serve);
        Environment.SetEnvironmentVariable(Setting, _url + "latest");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Setting, null);
        _server.Close();
        foreach (string file in Kept()) TestFolder.Delete(Path.GetDirectoryName(file));
    }

    /// <summary>What this test's downloads left behind, half ones too.</summary>
    private string[] Kept() => Directory.GetDirectories(Path.GetTempPath(), "PearUI-update-*").SelectMany(d => Directory.GetFiles(d, _name + "*")).ToArray();
    private string Sha => Convert.ToHexString(SHA256.HashData(_installer));

    private async Task Serve()
    {
        try
        {
            while (true)
            {
                var c = await _server.GetContextAsync();
                byte[] body = c.Request.Url.AbsolutePath == "/latest" ? (_release == null ? null : Encoding.UTF8.GetBytes(_release)) : _installer;
                if (body == null) c.Response.StatusCode = 404;
                else { c.Response.ContentLength64 = body.Length; await c.Response.OutputStream.WriteAsync(body); }
                c.Response.Close();
            }
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { }   // the test is over
    }

    private string Release(string tag, params object[] assets) => JsonSerializer.Serialize(new { tag_name = tag, body = "What is new", html_url = "https://github.com/page", assets });
    private object Asset(string name, string digest) => new { name, digest, size = _installer.Length, browser_download_url = _url + "file" };
    private ReleaseInfo Info(string sha, long size) => new(new Version(9, 9, 9, 9), "v9.9.9", "", "", _name, _url + "file", size, sha);

    [Fact]
    public async Task Finds_the_installer_of_a_newer_release()
    {
        _release = Release("fork-v999.1.2.3", Asset("SHA256SUMS.txt", null), Asset(_name, "sha256:" + Sha));
        var r = await Updater.CheckAsync();
        Assert.Equal((new Version(999, 1, 2, 3), "fork-v999.1.2.3", _name, Sha, "What is new"), (r.Version, r.Tag, r.AssetName, r.Sha256, r.Notes));
    }

    [Theory]
    [InlineData("v0.0.1")]
    [InlineData("latest")]
    public async Task An_older_or_unreadable_release_is_no_update(string tag)
    {
        _release = Release(tag, Asset(_name, "sha256:" + Sha));
        Assert.Null(await Updater.CheckAsync());
    }

    [Fact]
    public async Task The_running_version_is_no_update()
    {
        _release = Release("v" + Updater.Current, Asset(_name, "sha256:" + Sha));
        Assert.Null(await Updater.CheckAsync());
    }

    [Fact]
    public async Task No_release_or_one_without_an_installer_is_no_update()
    {
        Assert.Null(await Updater.CheckAsync());
        _release = Release("v999.0.0", Asset("source.zip", "sha256:" + Sha), Asset("PearUI-Setup-notes.txt", null));
        Assert.Null(await Updater.CheckAsync());
    }

    [Fact]
    public async Task A_download_that_matches_its_checksum_is_kept()
    {
        string file = await Updater.DownloadAsync(Info(Sha.ToLowerInvariant(), _installer.Length), null);
        Assert.Equal(new[] { file }, Kept());
        Assert.Equal(_installer, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task Each_download_has_a_folder_of_its_own()
    {
        var info = Info(Sha, _installer.Length);
        Assert.NotEqual(await Updater.DownloadAsync(info, null), await Updater.DownloadAsync(info, null));
    }

    [Fact]
    public async Task An_installer_changed_after_its_check_is_not_run()
    {
        string file = await Updater.DownloadAsync(Info(Sha, _installer.Length), null);
        using (Updater.OpenChecked(file)) Assert.ThrowsAny<IOException>(() => File.WriteAllText(file, "something else"));   // held until it has started
        File.WriteAllText(file, "something else");
        Assert.Throws<InvalidDataException>(() => Updater.OpenChecked(file));
        Assert.Throws<InvalidDataException>(() => Updater.OpenChecked(typeof(Updater).Assembly.Location));   // never downloaded
    }

    [Fact]
    public async Task A_download_with_another_checksum_or_size_is_thrown_away()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Updater.DownloadAsync(Info(new string('0', 64), _installer.Length), null));
        await Assert.ThrowsAsync<InvalidDataException>(() => Updater.DownloadAsync(Info(Sha, _installer.Length + 1), null));
        Assert.Empty(Kept());
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public async Task Without_a_checksum_nothing_is_downloaded(string sha)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Updater.DownloadAsync(Info(sha, _installer.Length), null));
        Assert.Empty(Kept());
    }

    [Fact]
    public async Task An_installer_that_is_not_on_GitHub_is_refused()
    {
        Environment.SetEnvironmentVariable(Setting, null);   // as in normal use
        await Assert.ThrowsAsync<InvalidOperationException>(() => Updater.DownloadAsync(Info(Sha, _installer.Length), null));
        Assert.Empty(Kept());
    }

    [Theory]
    [InlineData("github.com", true)]
    [InlineData("API.GitHub.com", true)]
    [InlineData("release-assets.githubusercontent.com", true)]
    [InlineData("evilgithub.com", false)]
    [InlineData("github.com.example.com", false)]
    [InlineData("githubusercontent.com.example.com", false)]
    [InlineData("", false)]
    public void Only_GitHubs_own_addresses_are_trusted(string host, bool trusted) =>
        Assert.Equal(trusted, (bool)typeof(Updater).GetMethod("IsTrustedHost", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { host }));
}
