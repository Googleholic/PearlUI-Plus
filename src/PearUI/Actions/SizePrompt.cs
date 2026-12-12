using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearUI.Core;
using PearUI.Shell;

namespace PearUI.Actions;

/// <summary>Asks for a picture size, for the menu entry "Resize…" (search takes the number where you type).</summary>
internal sealed class SizePrompt : OverlayWindow
{
    private static int _last = 1600;

    public static Task Ask(Func<int, Task> then)
    {
        var w = new SizePrompt(then);
        ActionUi.ShowCentered(w);
        w._size.Focus();
        w._size.SelectAll();
        return Task.CompletedTask;
    }

    private readonly TextBox _size;

    private SizePrompt(Func<int, Task> then) : base(SurfaceKind.Popup, noActivate: false, liquid: true)
    {
        Title = "PearUI Resize";
        Width = 320;
        SizeToContent = SizeToContent.Height;
        FallbackCornerRadius = 22;

        var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };
        panel.Children.Add(new TextBlock { Text = Loc.T("Longest side, in pixels"), FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(ActionUi.Field("1600", _last.ToString(), out _size));
        void Go()
        {
            if (!int.TryParse(_size.Text.Trim(), out int n) || n is < 16 or > 20000) { _size.Focus(); _size.SelectAll(); return; }
            _last = n;
            Close();
            _ = then(n);
        }
        panel.Children.Add(ActionUi.Buttons((Loc.T("Resize"), true, Go), (Loc.T("Cancel"), false, Close)));
        Content = panel;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.Enter) { e.Handled = true; Go(); }
        };
    }
}
