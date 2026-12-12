using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.MenuBar;

/// <summary>Everything that is going on, one row each. It closes by itself when the last one is gone.</summary>
internal sealed class ActivitiesPopup : BarPopup
{
    private readonly StackPanel _rows = new() { Margin = new Thickness(8) };
    private readonly Dictionary<Activity, Row> _shown = new();

    public ActivitiesPopup() : base(340)
    {
        Title = "PearUI Activities";
        Content = new ScrollViewer { Content = _rows, MaxHeight = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        Activities.Changed += Update;
        Closed += (_, _) =>
        {
            Activities.Changed -= Update;
            Activities.Seen(_shown.Keys);
        };
        Update();
    }

    private void Update()
    {
        var all = Activities.Current;
        if (all.Count == 0) { if (IsVisible) CloseMenu(); return; }
        foreach (var gone in _shown.Keys.Except(all).ToList())
        {
            _rows.Children.Remove(_shown[gone]);
            _shown.Remove(gone);
        }
        foreach (var a in all)
        {
            if (!_shown.TryGetValue(a, out var row))
            {
                _shown[a] = row = new(a, () => { CloseMenu(); a.Open(); });
                _rows.Children.Add(row);
            }
            row.Update();
        }
        if (!IsVisible) return;
        var root = (UIElement)Content;
        root.Measure(new Size(Width, double.PositiveInfinity));
        Height = Math.Ceiling(root.DesiredSize.Height);
    }

    private sealed class Row : Border
    {
        private readonly Activity _a;
        private readonly TextBlock _title = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _left = new() { FontSize = 11.5, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _detail = new() { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) };
        private readonly Grid _bar = new() { Height = 4, Margin = new Thickness(0, 7, 0, 3) };
        private readonly Border _fill = new() { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TranslateTransform _slide = new();
        private readonly ActivityRing _end = new(20) { Margin = new Thickness(10, 0, 0, 0), Visibility = Visibility.Collapsed };
        private readonly Button _stop;
        private bool _sliding;

        public Row(Activity a, Action open)
        {
            _a = a;
            CornerRadius = new CornerRadius(12);
            Padding = new Thickness(10, 9, 10, 9);
            Background = Brushes.Transparent;
            _left.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SecondaryText");
            _detail.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SecondaryText");

            var track = new Border { CornerRadius = new CornerRadius(2) };
            track.SetResourceReference(BackgroundProperty, "Brush.SliderTrack");
            _fill.SetResourceReference(BackgroundProperty, "Brush.Accent");
            _fill.RenderTransform = _slide;
            _bar.ClipToBounds = true;
            _bar.Children.Add(track);
            _bar.Children.Add(_fill);
            _bar.SizeChanged += (_, _) => Fill();
            IsVisibleChanged += (_, _) => Fill();

            var head = new DockPanel();
            DockPanel.SetDock(_left, System.Windows.Controls.Dock.Right);
            head.Children.Add(_left);
            head.Children.Add(_title);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(head);
            texts.Children.Add(_bar);
            texts.Children.Add(_detail);

            var cross = new TextBlock { Text = "\uE711", FontSize = 9 };
            cross.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
            _stop = new Button { Content = cross, Width = 22, Height = 22, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = Loc.T("Stop"), Visibility = Visibility.Collapsed };
            _stop.SetResourceReference(StyleProperty, "RoundButton");
            _stop.Click += (_, e) => { e.Handled = true; a.RequestCancel(); };

            var grid = new Grid();
            foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) grid.ColumnDefinitions.Add(new() { Width = w });
            var icon = Icon();
            Grid.SetColumn(texts, 1);
            Grid.SetColumn(_stop, 2);
            Grid.SetColumn(_end, 2);
            foreach (UIElement e in new UIElement[] { icon, texts, _stop, _end }) grid.Children.Add(e);
            Child = grid;

            if (a.Open == null) return;
            Cursor = Cursors.Hand;
            MouseEnter += (_, _) => SetResourceReference(BackgroundProperty, "Brush.Hover");
            MouseLeave += (_, _) => Background = Brushes.Transparent;
            MouseLeftButtonUp += (_, _) => open();
        }

        private FrameworkElement Icon()
        {
            var box = new Grid { Width = 32, Height = 32, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            if (_a.IconSource != null)
            {
                var image = new Image();
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                ShellIcons.LoadInto(image, _a.IconSource, 64);
                box.Children.Add(image);
                return box;
            }
            var plate = new Border { CornerRadius = new CornerRadius(8) };
            plate.SetResourceReference(BackgroundProperty, "Brush.Accent");
            var glyph = new TextBlock { Text = _a.Glyph, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            glyph.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "Brush.AccentText");
            box.Children.Add(plate);
            box.Children.Add(glyph);
            return box;
        }

        public void Update()
        {
            var state = _a.State;
            bool running = state == ActivityState.Running;
            string detail = _a.Detail;
            _title.Text = _a.Title;
            string percent = running ? ActivityPick.Percent(_a.Fraction) : null;
            string left = _a.MinutesLeft switch { null => null, 0 => Loc.T("Less than a minute left"), < 60 and var m => Loc.F("{0} min left", m), var m => Loc.F("{0} h {1} min left", m / 60, m % 60) };
            _left.Text = percent ?? "";
            _detail.Text = detail != null && left != null ? detail + " · " + left : detail ?? left ?? "";
            _detail.Visibility = _detail.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _detail.Margin = new Thickness(0, running ? 4 : 2, 0, 0);
            _detail.TextWrapping = state == ActivityState.Failed ? TextWrapping.Wrap : TextWrapping.NoWrap;   // what went wrong, in full
            _bar.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            _stop.Visibility = running && _a.CanCancel && !_a.Stopping ? Visibility.Visible : Visibility.Collapsed;
            _end.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
            _end.Show(state, 1);
            Fill();
        }

        /// <summary>As far as it is, or a piece that glides across while that is not known.</summary>
        private void Fill()
        {
            double w = _bar.ActualWidth;
            var f = _a.Fraction;
            bool slide = f == null && _a.State == ActivityState.Running && IsVisible && w > 0;
            _fill.Width = Math.Max(0, w * (f ?? 0.3));
            if (slide == _sliding) return;
            _sliding = slide;
            _slide.BeginAnimation(TranslateTransform.XProperty, slide
                ? new DoubleAnimation(-w * 0.3, w, TimeSpan.FromSeconds(1.8)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } }
                : null);
        }
    }
}
