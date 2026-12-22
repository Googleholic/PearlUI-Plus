using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearUI.Actions;
using PearUI.Core;
using PearUI.Shell;

namespace PearUI.Layouts;

/// <summary>Asks for a name.</summary>
internal sealed class LayoutPrompt : GlassDialog
{
    /// <param name="from">The window that asks; null for the desktop's menu and shortcuts.</param>
    public static void Ask(Window from, string question, string name, Action<string> then)
    {
        var w = new LayoutPrompt(question, name, then);
        w.ShowOver(from);
        w._name.Focus();
        w._name.SelectAll();
    }

    private readonly TextBox _name;

    private LayoutPrompt(string question, string name, Action<string> then) : base("PearUI Window Layout", question, 340)
    {
        Panel.Children.Add(ActionUi.Field(name, name, out _name));
        _name.MaxLength = 60;
        void Go()
        {
            string typed = _name.Text.Trim();
            if (typed.Length == 0) { _name.Focus(); return; }
            Close();
            then(typed);
        }
        Panel.Children.Add(ActionUi.Buttons((Loc.T("Save"), true, Go), (Loc.T("Cancel"), false, Close)));
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.Enter && e.OriginalSource is TextBox) { e.Handled = true; Go(); }
        };
    }
}
