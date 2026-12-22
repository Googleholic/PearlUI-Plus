using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearUI.Actions;
using PearUI.Core;
using Side = System.Windows.Controls.Dock;

namespace PearUI.Launcher;

/// <summary>What search needs to do things and not only find them: the files that were selected, and asking first.</summary>
public partial class LauncherWindow
{
    private FrontSelection _front = FrontSelection.None;
    private SearchResult _asked;

    private void LookInFront()
    {
        SearchActions.Warm();
        SearchBookmarks.Wake();
        FrontSelection mine = null;
        mine = _front = FrontSelection.Look(() => Dispatcher.BeginInvoke(() =>
        {
            // Explorer answered after the typing began: the rows can say now what they are for. Not once someone is choosing among them.
            if (_front == mine && IsVisible && _asked == null && Query.Text.Length > 0 && Results.SelectedIndex <= 0) RunSearch();
        }));
    }

    /// <summary>True when the chosen result is not ready to run: it asks first, or there is more to type.</summary>
    private bool MoreToDo(SearchResult r)
    {
        if (r.Fill != null)
        {
            Query.Text = r.Fill;
            Query.CaretIndex = r.Fill.Length;
            Query.Focus();
            return true;
        }
        if (r.Confirm == null) return false;
        Ask(r);
        return true;
    }

    private void Ask(SearchResult r)
    {
        _fileDebounce.Stop();
        _fileCts?.Cancel();
        _asked = r;
        Asking.Children.Clear();
        if (r.Icon != null) Asking.Children.Add(new Image { Source = r.Icon, Width = 44, Height = 44, Margin = new Thickness(0, 0, 0, 10) });
        else if (r.Glyph != null)
        {
            var icon = ActionUi.Icon(r.Glyph, 32);
            icon.Margin = new Thickness(0, 0, 0, 10);
            Asking.Children.Add(icon);
        }
        Asking.Children.Add(Line(r.Confirm.Text, 17, FontWeights.SemiBold, 1));
        if (!string.IsNullOrEmpty(r.Confirm.Detail)) Asking.Children.Add(Line(r.Confirm.Detail, 13, FontWeights.Normal, 0.65));
        var buttons = new DockPanel { LastChildFill = false, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) };
        ActionUi.Add(buttons, Loc.T("Cancel"), "FlatButton", Side.Left, StopAsking);
        ActionUi.Add(buttons, r.Confirm.Button, "AccentButton", Side.Left, () => Run(r)).Margin = new Thickness(0);
        Asking.Children.Add(buttons);
        Results.Visibility = Footer.Visibility = Visibility.Collapsed;
        Asking.Visibility = Visibility.Visible;
        Query.Focus();   // a click on the result took it, and Enter and Esc are handled there

        static TextBlock Line(string text, double size, FontWeight weight, double opacity) => new()
        {
            Text = text, FontSize = size, FontWeight = weight, Opacity = opacity, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 80, Margin = new Thickness(0, 0, 0, 4),
        };
    }

    private void Run(SearchResult r)
    {
        HideLauncher();
        r.Execute?.Invoke();
        Query.Clear();
    }

    private void StopAsking()
    {
        if (_asked == null) return;
        _asked = null;
        Asking.Visibility = Visibility.Collapsed;
        Asking.Children.Clear();
        Results.Visibility = Footer.Visibility = _results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Query.Focus();
    }

    /// <summary>While it asks, Enter is yes and Esc is no. An Enter still held down from choosing the result does not count.</summary>
    private bool AskingKey(KeyEventArgs e)
    {
        if (_asked == null || e.Key is not (Key.Enter or Key.Escape or Key.Up or Key.Down or Key.Tab)) return false;
        e.Handled = true;
        if (e.Key == Key.Escape) StopAsking();
        else if (e.Key == Key.Enter && !e.IsRepeat) Run(_asked);
        return true;
    }
}
