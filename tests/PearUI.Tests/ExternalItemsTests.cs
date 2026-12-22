using PearUI.MenuBar;
using Xunit;

namespace PearUI.Tests;

public class ExternalItemsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("pearui-items").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void Put(string name, string json, int seconds)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, json);
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds));
    }

    [Fact]
    public void A_half_written_file_keeps_the_item_it_had()
    {
        var files = new ExternalItemFiles(_folder);
        Put("cpu.json", """{ "id": "cpu", "text": "CPU 4%" }""", 0);
        Assert.Equal("CPU 4%", files.Read()["cpu"].Text);
        Put("cpu.json", """{ "id": "cpu", "te""", 1);
        Assert.Equal("CPU 4%", files.Read()["cpu"].Text);
        Put("cpu.json", """{ "id": "cpu", "text": "CPU 9%" }""", 2);
        Assert.Equal("CPU 9%", files.Read()["cpu"].Text);
    }

    [Fact]
    public void An_empty_text_or_a_deleted_file_takes_the_item_away()
    {
        var files = new ExternalItemFiles(_folder);
        Put("a.json", """{ "text": "A" }""", 0);
        Put("b.json", """{ "text": "B" }""", 0);
        Assert.Equal(2, files.Read().Count);
        Put("a.json", """{ "text": "" }""", 1);
        File.Delete(Path.Combine(_folder, "b.json"));
        Assert.Empty(files.Read());
    }

    [Fact]
    public void There_is_a_limit_to_items_and_to_text()
    {
        for (int i = 0; i < 30; i++) Put($"i{i:00}.json", $$"""{ "text": "{{new string('x', 90)}}" }""", 0);
        var found = new ExternalItemFiles(_folder).Read();
        Assert.Equal(ExternalItemFiles.MaxItems, found.Count);
        Assert.All(found.Values, d => Assert.Equal(ExternalItemFiles.MaxTextLength + 1, d.Text.Length));
    }

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("HTTP://example.com", true)]
    [InlineData("metor://toggle", true)]
    [InlineData("ms-settings://network", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("search-ms://query=x", false)]
    [InlineData("calc.exe", false)]
    [InlineData("", false)]
    public void Only_web_pages_and_known_apps_open(string link, bool opens) => Assert.Equal(opens, ExternalLinks.Allowed(link) != null);

    [Fact]
    public void A_link_type_can_be_added_but_never_a_dangerous_one()
    {
        Assert.NotNull(ExternalLinks.Allowed("myapp://go", new[] { "myapp" }));
        Assert.Null(ExternalLinks.Allowed("file:///C:/x.exe", new[] { "file" }));
    }
}
