using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using PearUI.Core;

namespace PearUI.MenuBar;

/// <summary>The live activities item: a ring with the progress, what it is and how far. It is only there while something is going on.</summary>
public partial class MenuBarWindow
{
    private const double ActivityRingSize = 14, ActivityTextMax = 110;

    private readonly ActivityRing _activityRing = new(ActivityRingSize);
    private readonly TextBlock _activityTitle = new() { FontSize = 12, MaxWidth = ActivityTextMax, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _activityPercent = new() { FontSize = 12, MinWidth = 28, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _activityMore = new() { FontSize = 12, Opacity = 0.65, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _activityLabel = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
    private Activity _activityShown;
    private bool _activityLeaving;
    private double _activityWidth;   // what the item is given; only grows while it is there, so a changing label doesn't push the others about

    private void InitActivities()
    {
        foreach (var t in new[] { _activityTitle, _activityPercent, _activityMore }) _activityLabel.Children.Add(t);
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(_activityRing);
        content.Children.Add(_activityLabel);
        ActivityButton.Content = content;
        ActivityButton.ClipToBounds = true;

        Activities.Changed += UpdateActivities;
        IsVisibleChanged += (_, _) => UpdateActivities();
        Closed += (_, _) => Activities.Changed -= UpdateActivities;
        UpdateActivities();
    }

    private void Activity_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(ActivityButton, () => new ActivitiesPopup());

    private void UpdateActivities()
    {
        if (!IsVisible && IsLoaded) return;   // behind a game, or tucked away: it catches up when it comes back
        var all = S.LiveActivities ? Activities.Current : new();
        var infos = all.ConvertAll(a => a.Info);
        int i = ActivityPick.Choose(infos, all.IndexOf(_activityShown));
        if (i < 0) { HideActivities(); return; }

        _activityShown = all[i];
        _activityRing.Show(infos[i].State, infos[i].Fraction);
        _activityTitle.Text = all[i].Title;
        string percent = infos[i].State == ActivityState.Running ? ActivityPick.Percent(infos[i].Fraction) : null;
        _activityPercent.Text = percent ?? "";
        _activityPercent.Margin = new Thickness(percent == null ? 0 : 5, 0, 0, 0);
        _activityPercent.Visibility = percent == null ? Visibility.Collapsed : Visibility.Visible;
        int more = ActivityPick.Others(infos, i);
        _activityMore.Text = "+" + more;
        _activityMore.Visibility = more > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActivityButton.ToolTip = all[i].Title + (string.IsNullOrEmpty(all[i].Detail) ? "" : Environment.NewLine + all[i].Detail);

        if (ActivityButton.Visibility != Visibility.Visible || _activityLeaving)
        {
            _activityLeaving = false;
            if (ActivityButton.Visibility != Visibility.Visible)   // not while it was still fading out
            {
                ActivityButton.BeginAnimation(WidthProperty, null);
                ActivityButton.Width = 0;
                ActivityButton.Opacity = 0;
                ActivityButton.Visibility = Visibility.Visible;
            }
            ActivityButton.BeginAnimation(OpacityProperty, Glide(ActivityButton.Opacity, 1));
            UpdateOverflowButton();   // it may be among the hidden items
        }
        FitMedia();
    }

    private void HideActivities()
    {
        _activityShown = null;
        if (ActivityButton.Visibility != Visibility.Visible || _activityLeaving) return;
        _activityLeaving = true;
        _activityWidth = 0;
        var fade = Glide(ActivityButton.Opacity, 0);
        fade.Completed += (_, _) =>
        {
            if (!_activityLeaving) return;   // something new began meanwhile
            _activityLeaving = false;
            ActivityButton.Visibility = Visibility.Collapsed;
            UpdateOverflowButton();
            FitMedia();
        };
        ActivityButton.BeginAnimation(OpacityProperty, fade);
        ActivityButton.BeginAnimation(WidthProperty, Glide(ActivityButton.ActualWidth, 0));
    }

    /// <summary>Called by FitMedia. On a crowded bar only the ring is left. The song's name goes first, so it is not counted here.</summary>
    private void FitActivities()
    {
        if (_activityShown == null || ActualWidth <= 0) return;
        var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
        double full = WidthOf(true), others = RightWidthWithoutActivities();
        bool crowded;
        if (S.ClockCentered) crowded = !ClockPlacement.FitsCentered(ActualWidth, others + full, CenteredClockWidth);
        else
        {
            LeftPanel.Measure(inf);
            crowded = LeftPanel.DesiredSize.Width + others + full + 40 > ActualWidth;
        }
        bool folded = _activityLabel.Visibility != Visibility.Visible;
        double want = WidthOf(!crowded);
        if (crowded == folded) want = Math.Max(want, _activityWidth);
        if (Math.Abs(want - _activityWidth) < 0.5) return;
        _activityWidth = want;
        var widen = Glide(ActivityButton.ActualWidth, want);
        widen.Completed += (_, _) => FitMedia();   // now that there is less, or more, room for the song's name
        ActivityButton.BeginAnimation(WidthProperty, widen);

        double WidthOf(bool label)
        {
            _activityLabel.Visibility = label ? Visibility.Visible : Visibility.Collapsed;
            var content = (FrameworkElement)ActivityButton.Content;
            content.Measure(inf);
            return Math.Ceiling(content.DesiredSize.Width) + ActivityButton.Padding.Left + ActivityButton.Padding.Right;
        }

        double RightWidthWithoutActivities()
        {
            double w = RightPanel.Margin.Left + RightPanel.Margin.Right;
            foreach (UIElement c in RightPanel.Children)
            {
                if (c == ActivityButton || c == ClockButton && S.ClockCentered) continue;
                w += c.DesiredSize.Width;
            }
            return w - (MediaText.Visibility == Visibility.Visible ? MediaText.DesiredSize.Width : 0);
        }
    }

    private static DoubleAnimation Glide(double from, double to) =>
        new(from, to, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
}
