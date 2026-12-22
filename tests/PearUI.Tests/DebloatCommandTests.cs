using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

/// <summary>Looks at every command line in debloat.json, without running any of them.</summary>
public class DebloatCommandTests
{
    private static JsonElement Catalogue()
    {
        using var s = typeof(DebloatCommandTests).Assembly.GetManifestResourceStream("debloat.json");
        return JsonDocument.Parse(s).RootElement;
    }

    public static IEnumerable<object[]> Commands() =>
        from t in Catalogue().EnumerateArray()
        from key in new[] { "applyCommand", "undoCommand" }
        where t.TryGetProperty(key, out var c) && c.ValueKind == JsonValueKind.String
        select new object[] { t.GetProperty("id").GetString(), t.GetProperty(key).GetString() };

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CommandLineToArgvW(string line, out int count);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);

    private static string[] Words(string arguments)
    {
        IntPtr p = CommandLineToArgvW("x " + arguments, out int n);
        try { return Enumerable.Range(1, n - 1).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(p, i * IntPtr.Size))).ToArray(); }
        finally { LocalFree(p); }
    }

    [Theory, MemberData(nameof(Commands))]
    public void Every_command_is_a_program_of_Windows_with_whole_arguments(string id, string command)
    {
        var (program, arguments) = DebloatCommand.Split(command);
        Assert.True(File.Exists(program), id + ": " + program);
        Assert.True(arguments.Count(c => c == '"') % 2 == 0, id);
        if (!program.EndsWith("powershell.exe")) { Assert.DoesNotContain('"', arguments); return; }

        // The script is one argument, the last, and Windows PowerShell can read it.
        var words = Words(arguments);
        Assert.Equal(new[] { "-NoProfile", "-Command" }, words[..^1]);
        var psi = new ProcessStartInfo(program) { CreateNoWindow = true, UseShellExecute = false };
        psi.Environment["PEAR_SCRIPT"] = words[^1];
        foreach (string a in new[] { "-NoProfile", "-Command", "try { [void][scriptblock]::Create($env:PEAR_SCRIPT); exit 0 } catch { exit 9 }" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact]
    public void Quotes_reach_the_program_as_they_are_written() =>
        Assert.Equal(7, DebloatCommand.Run("powershell -NoProfile -Command \"if ('a b','' -contains 'a b') { exit 7 }\"", TimeSpan.FromMinutes(1)));

    [Theory]
    [InlineData(@"C:\Temp\x.exe /a")]
    [InlineData("\"my tool\" /a")]
    public void Only_programs_of_Windows(string command) => Assert.Throws<ArgumentException>(() => DebloatCommand.Split(command));

    [Fact]
    public void What_can_be_done_can_be_undone_and_Defender_is_only_in_the_item_that_names_it()
    {
        foreach (var t in Catalogue().EnumerateArray())
        {
            bool Has(string key) => t.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String;
            Assert.Equal(Has("applyCommand"), Has("undoCommand"));
            if (!t.GetRawText().Contains("MpPreference")) continue;
            Assert.Contains("Defender", t.GetProperty("title").GetString());
            Assert.True(t.GetProperty("state").GetArrayLength() > 0);   // or its box could never be unticked
        }
    }
}
