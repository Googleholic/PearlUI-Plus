using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearUI.Actions;
using PearUI.Core;
using PearUI.Shell;

namespace PearUI.Layouts;

/// <summary>Asks for a name.</summary>
internal sealed class LayoutPrompt : OverlayWindow
{
    public static void Ask(string question, string name, Action<string> then)
    {
        var w = new LayoutPrompt(question, name, then);
        ActionUi.ShowCentered(w);
        w._name.Focus();
        w._name.SelectAll();
    }

    private readonly TextBox _name;

    private LayoutPrompt(string question, string name, Action<string> then) : base(SurfaceKind.Popup, noActivate: false, liquid: true)
    {
        Title = "PearUI Window Layout";
        Width = 340;
        SizeToContent = SizeToContent.Height;
        FallbackCornerRadius = 22;
        var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };
        panel.Children.Add(new TextBlock { Text = question, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(ActionUi.Field(name, name, out _name));
        _name.MaxLength = 60;
        void Go()
        {
            string typed = _name.Text.Trim();
            if (typed.Length == 0) { _name.Focus(); return; }
            Close();
            then(typed);
        }
        panel.Children.Add(ActionUi.Buttons((Loc.T("Save"), true, Go), (Loc.T("Cancel"), false, Close)));
        Content = panel;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.Enter) { e.Handled = true; Go(); }
        };
    }
}
