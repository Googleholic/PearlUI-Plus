using PearUI.Shell;
using Xunit;

namespace PearUI.Tests;

/// <summary>Which files a right-click is about: Move to Trash acts on the answer, so anything uncertain must give none.</summary>
public class ShellSelectionTests
{
    private static readonly ShellItem Doc = new(@"C:\d\Report.docx", "Report"), Pdf = new(@"C:\d\Report.pdf", "Report"), Bin = new("::{645FF040-5081-101B-9F08-00AA002F954E}", "Recycle Bin");

    private static List<string> Ask(string shown, bool wasSelected, params ShellItem[] selected) => ShellSelection.ClickedOn(shown, wasSelected, selected.ToList(), _ => true);

    [Fact]
    public void The_path_comes_from_the_selection_not_from_the_name() => Assert.Equal(new[] { Pdf.Path }, Ask("Report", false, Pdf));

    [Fact]
    public void The_name_may_be_shown_with_its_extension() => Assert.Equal(new[] { Pdf.Path }, Ask("report.PDF", false, Pdf));

    [Fact]
    public void A_click_on_a_selected_item_is_about_all_of_them() => Assert.Equal(new[] { Doc.Path, Pdf.Path }, Ask("Report", true, Doc, Pdf));

    [Fact]
    public void Nothing_is_guessed()
    {
        Assert.Null(Ask("Report", false));
        Assert.Null(Ask("Report", false, Doc, Pdf));        // the click should have left one
        Assert.Null(Ask("Other", false, Doc));              // still the selection from before
        Assert.Null(Ask("Other", true, Doc, Pdf));
        Assert.Null(Ask("", true, Doc));
        Assert.Null(Ask("Recycle Bin", false, Bin));
        Assert.Null(Ask("Report", true, Doc, Bin));
        Assert.Null(ShellSelection.ClickedOn("Report", false, null, _ => true));
        Assert.Null(ShellSelection.ClickedOn("Report", false, [Doc], _ => false));   // inside a zip
    }
}
