using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using PearUI.Actions;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>What this fork adds to Finder's right-click menu, and renaming several files at once with its undo.</summary>
internal sealed partial class FinderWindow
{
    private const string ShellXmlns = "xmlns:shell='clr-namespace:PearUI.Shell;assembly=PearUI'";

    /// <summary>A menu item that opens a submenu, on the same glass as the menu. (The app's own style for menu items has no room for one.)</summary>
    private static readonly Style SubmenuStyle = (Style)XamlReader.Parse(
        $"<Style {Xmlns} {ShellXmlns} TargetType='MenuItem'><Setter Property='Foreground' Value='{{DynamicResource Brush.Text}}'/><Setter Property='FontSize' Value='13'/>" +
        "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='MenuItem'>" +
        "<Border x:Name='Bd' Background='Transparent' CornerRadius='10' Margin='6,0' Padding='8,5,12,6'><Grid>" +
        "<Grid.ColumnDefinitions><ColumnDefinition Width='18'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
        "<ContentPresenter Grid.Column='1' ContentSource='Header' VerticalAlignment='Center'/>" +
        "<TextBlock x:Name='Arrow' Grid.Column='2' Text='&#xE76C;' FontFamily='{DynamicResource Font.Icons}' FontSize='9' Margin='28,1,0,0' Opacity='0.5' VerticalAlignment='Center'/>" +
        "<Popup x:Name='PART_Popup' AllowsTransparency='True' Focusable='False' Placement='Right' HorizontalOffset='-4' VerticalOffset='-12' IsOpen='{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}'>" +
        "<Border Margin='10,4,10,14' Background='{DynamicResource Brush.LiquidFill}' BorderBrush='{DynamicResource Brush.LiquidRim}' BorderThickness='1' shell:LiquidGlass.Radius='16' CornerRadius='16' Padding='0,6' MinWidth='180'>" +
        "<ItemsPresenter KeyboardNavigation.DirectionalNavigation='Cycle'/></Border></Popup>" +
        "</Grid></Border>" +
        "<ControlTemplate.Triggers><Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Brush.Accent}'/>" +
        "<Setter TargetName='Bd' Property='TextElement.Foreground' Value='{DynamicResource Brush.AccentText}'/><Setter TargetName='Arrow' Property='Opacity' Value='0.85'/></Trigger></ControlTemplate.Triggers>" +
        "</ControlTemplate></Setter.Value></Setter></Style>");

    /// <summary>Holds controls of its own and does not light up.</summary>
    private static readonly Style PlainMenuItem = (Style)XamlReader.Parse(
        $"<Style {Xmlns} TargetType='MenuItem'><Setter Property='Foreground' Value='{{DynamicResource Brush.Text}}'/><Setter Property='Focusable' Value='False'/>" +
        "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='MenuItem'><ContentPresenter ContentSource='Header' Margin='32,4,18,4'/></ControlTemplate></Setter.Value></Setter></Style>");

    private static MenuItem Choice(object header, Action act, string gesture = null, bool on = false)
    {
        var item = new MenuItem { Header = header, InputGestureText = gesture, IsChecked = on };
        item.Click += (_, _) => act();
        return item;
    }

    /// <summary>Finishes the right-click menu of the files: new tab, quick actions, tags, renaming several, undo.</summary>
    private ContextMenu MoreMenu(ContextMenu menu, List<FinderItem> sel)
    {
        int At(string header) => menu.Items.Cast<object>().ToList().FindIndex(i => (i as MenuItem)?.Header as string == header);
        bool files = sel.Count > 0 && !sel.Any(i => i.IsDrive);

        if (sel.Count == 1 && sel[0].IsDir) menu.Items.Insert(1, Choice("Open in New Tab", () => OpenTab(sel[0].Path, true)));
        if (files && sel.Count > 1) menu.Items.Insert(At("Move to Trash"), Choice(Loc.F("Rename {0} Items…", sel.Count), BatchRename, "F2"));
        if (files)
        {
            int at = At("Show in File Explorer");
            if (QuickActions(sel) is { } quick) menu.Items.Insert(at++, quick);
            menu.Items.Insert(at++, TagMenuItem(menu, sel));
            menu.Items.Insert(at, new Separator());
        }
        if (sel.Count == 0 && _undo.Count > 0) menu.Items.Insert(0, Choice("Undo Rename", Undo, "Ctrl+Z"));
        // A folder, a drive's card, or the folder on show.
        if (sel.Count == 0 && !IsVirtual || sel.Count == 1 && sel[0].IsDir)
        {
            string of = sel.Count == 1 ? sel[0].Path : _path;
            menu.Items.Insert(At("Show in File Explorer"), Choice("Show What Takes Up Space", () => DriveUse.Show(of)));
            if (Same(of, DownloadsFolder.Path)) menu.Items.Insert(At("Show What Takes Up Space") + 1, Choice("Tidy Downloads…", TidyWindow.Open));
        }

        if (sel.Count == 0 && GitChoices().ToList() is { Count: > 0 } git)
        {
            int at = At("Show in File Explorer") + 1;
            foreach (var item in git) menu.Items.Insert(at++, item);
        }

        // Where a session starts must be a real folder: the one selected, or the one on show.
        if (AskClaude.Offered && !IsVirtual)
        {
            string here = sel.Count == 0 ? _path : sel.Count == 1 && sel[0].IsDir ? sel[0].Path : null;
            int terminal = At("Open in Terminal");
            if (here != null) menu.Items.Insert(terminal >= 0 ? terminal + 1 : menu.Items.Count, Choice(Loc.T("Start Claude Here"), () => AskClaude.Here(here)));
            else if (files) menu.Items.Insert(At("Show in File Explorer"), Choice(Loc.T("Ask Claude About This"), () => { var (folder, text) = ClaudeLinks.ForFiles(sel.Select(i => i.Path).ToList()); AskClaude.Here(folder, text); }));
        }

        foreach (var sub in menu.Items.OfType<MenuItem>().Where(i => i.HasItems)) sub.Style = SubmenuStyle;
        return menu;
    }

    /// <summary>Convert, resize, make a PDF: whatever fits all the selected files; null when nothing does.</summary>
    private MenuItem QuickActions(List<FinderItem> sel)
    {
        if (sel.Any(i => i.IsDir)) return null;
        var paths = sel.Select(i => i.Path).ToList();
        // Finder has these two itself.
        var actions = FileActions.For(paths).Where(a => a.Id is not ("zip" or "copypath")).ToList();
        if (actions.Count == 0) return null;
        var quick = new MenuItem { Header = "Quick Actions" };
        foreach (var group in actions.GroupBy(a => a.Group))
        {
            if (quick.Items.Count > 0) quick.Items.Add(new Separator());
            foreach (var action in group) quick.Items.Add(Choice(ActionHeader(action), () => RunAction(action, paths)));
        }
        return quick;
    }

    private static object ActionHeader(FileAction action)
    {
        if (string.IsNullOrEmpty(action.Glyph)) return action.Name;
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-14, 0, 0, 0) };
        var glyph = new TextBlock { Text = action.Glyph, FontSize = 14, Width = 24, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85 };
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
        line.Children.Add(glyph);
        line.Children.Add(new TextBlock { Text = Loc.T(action.Name), VerticalAlignment = VerticalAlignment.Center });
        return line;
    }

    private async void RunAction(FileAction action, IReadOnlyList<string> paths)
    {
        try { await action.Run(paths); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Finder"); }
    }

    // ---------------------------------------------------------------- renaming, and taking it back
    // What each rename did. Emptied by what can't be stepped over safely: moving files and throwing them away.
    private readonly RenameHistory _undo = new();
    private HashSet<string> _selectMany;   // files that just got their old names back: selected once the list has been read again

    private async void Undo()
    {
        try
        {
            if (await _undo.UndoAsync(Renames.RunAsync) is not { } back) return;
            TagsChanged();
            _selectMany = back.Select(n => n.To).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) { MessageBox.Show(this, Renames.Explain(ex), "Finder"); }
        Reload();
    }

    /// <summary>The selected files in the order they are shown: that is the order they are numbered in.</summary>
    private void BatchRename()
    {
        var chosen = Selected.ToHashSet();
        var view = _columns ? CurrentColumn?.View : _view;
        if (view == null || InTrash) return;
        var files = view.Cast<FinderItem>().Where(i => chosen.Contains(i) && !i.IsDrive).Select(i => (i.Path, i.IsDir)).ToList();
        if (files.Count == 0) return;
        BatchRenameWindow.Open(this, files, names => { _undo.Add(names); TagsChanged(); Reload(); });
    }
}
