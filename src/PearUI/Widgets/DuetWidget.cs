using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.Widgets;

/// <summary>
/// A card that waits on the desktop; a click opens the Claude Duet chat beside it (<see cref="DuetWindow"/>), another click puts it away.
/// The card itself costs nothing: no web page is loaded until it is clicked.
/// </summary>
internal sealed class DuetWidget : WidgetContent
{
    private readonly TextBlock _hint = Label(12, FontWeights.Normal, "Brush.SecondaryText");

    public override string Kind => "Duet";

    public DuetWidget(string size) : base(size)
    {
        // Two speech bubbles: a conversation, not anybody's logo.
        var picture = new Canvas { Width = 40, Height = 34, HorizontalAlignment = HorizontalAlignment.Left };
        picture.Children.Add(Bubble("M4,0 H22 A4,4 0 0 1 26,4 V14 A4,4 0 0 1 22,18 H10 L4,23 V18 A4,4 0 0 1 0,14 V4 A4,4 0 0 1 4,0 Z", Color.FromRgb(0xD9, 0x77, 0x57)));
        var second = Bubble("M4,0 H18 A4,4 0 0 1 22,4 V12 A4,4 0 0 1 18,16 V21 L12,16 H4 A4,4 0 0 1 0,12 V4 A4,4 0 0 1 4,0 Z", Color.FromRgb(0xF0, 0xC2, 0xAE));
        Canvas.SetLeft(second, 17);
        Canvas.SetTop(second, 12);
        picture.Children.Add(second);

        var title = Label(IsMedium ? 17 : 15, FontWeights.SemiBold);
        title.Text = "Claude Duet";
        _hint.TextWrapping = TextWrapping.Wrap;
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        words.Children.Add(title);
        words.Children.Add(_hint);
        picture.VerticalAlignment = VerticalAlignment.Top;

        var root = new Grid { Margin = new Thickness(Pad), Background = Brushes.Transparent };
        root.Children.Add(picture);
        root.Children.Add(words);
        Root = root;
        DuetWindow.OpenChanged += Refresh;
        Refresh();
    }

    private static Path Bubble(string shape, Color color) => new() { Data = Geometry.Parse(shape), Fill = new SolidColorBrush(color) };

    private void Refresh()
    {
        _hint.Text = DuetWindow.IsOpen ? Loc.T("Click to put the chat away") : Loc.T("Click to talk to Claude");
        AccessibleName = "Claude Duet, " + _hint.Text;
    }

    public override void Update(DateTime now) => Refresh();

    public override void OnClick()
    {
        Win32.RECT card = default;
        if (Window.GetWindow(Root) is { } w) Win32.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(w).Handle, out card);
        DuetWindow.Toggle(card);
    }

    public override void Dispose() => DuetWindow.OpenChanged -= Refresh;
}
