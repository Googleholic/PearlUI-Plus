using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;

namespace PearUI.MenuBar;

/// <summary>The clock: its text, the room it keeps and its place in the bar.</summary>
public partial class MenuBarWindow
{
    // ===================== clock & status =====================
    private string _clockTemplate;
    private string _widestDigit;

    private void UpdateClock()
    {
        var s = SettingsStore.Current;
        var now = DateTime.Now;
        ClockText.Text = FormatClock(s, now, reserveWidth: false);
        ReserveClockWidth(s, now);
        PlaceClock(s);
        _clockMinute = now.Minute;
        _clockTimer.Interval = ClockPace.Wait(now, ClockPace.HasSeconds(s.ClockFormat, s.ClockShowSeconds));
        _clockTimer.Start();
    }

    private int _clockMinute = -1;
    private bool _placingClock;

    /// <summary>With every look at the status: the PC slept, or its clock was set, while the timer waited for the minute to turn.</summary>
    private void CheckClock() { if (_clockMinute != DateTime.Now.Minute) UpdateClock(); }

    private void OnClockSettings() => Dispatcher.BeginInvoke(() => { if (IsVisible) UpdateClock(); });

    /// <summary>The items next to the clock, or its own text, take another width: once that is laid out, it may belong somewhere else.</summary>
    private void PlaceClockSoon()
    {
        if (_placingClock) return;
        _placingClock = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { _placingClock = false; PlaceClock(SettingsStore.Current); });
    }

    private static string FormatClock(AppSettings settings, DateTime now, bool reserveWidth)
    {
        var culture = CultureInfo.CurrentCulture;
        string custom = settings.ClockFormat?.Trim();
        if (!string.IsNullOrEmpty(custom))
        {
            try { return now.ToString(custom.Length == 1 ? "%" + custom : custom, culture); }
            catch (FormatException) { }   // an invalid format falls back to the options below
        }
        string hourFormat = settings.Clock24Hour ? "HH" : reserveWidth ? "hh" : "h";
        string minuteFormat = settings.ClockShowSeconds ? ":mm:ss" : ":mm";
        string designatorFormat = settings.Clock24Hour ? "" : " tt";
        string time = now.ToString(hourFormat + minuteFormat + designatorFormat, culture);

        // Give the time a left-to-right context so a Hebrew date cannot separate the digits from AM/PM.
        if (culture.TextInfo.IsRightToLeft) time = "\u200E" + time;
        if (!settings.ClockShowDate) return time;

        string date = now.ToString(reserveWidth ? "ddd dd MMM" : "ddd d MMM", culture);
        return date + "   " + time;
    }

    /// <summary>The clock's width in the middle of the bar (its text plus 6 DIPs of padding each side), used in both
    /// places so the fit check gives the same answer before and after the clock moves.</summary>
    private double CenteredClockWidth => ClockText.ActualWidth + 12;

    /// <summary>
    /// With ClockCentered on, the clock sits in the middle of the bar (as in elementary OS) while the status items leave
    /// it room, and the app menus are clipped a gap before it. Otherwise, or while the items don't leave room, it stays
    /// at the right end. Runs when the clock or the room around it changes, and moves the clock only when its place changes.
    /// </summary>
    private void PlaceClock(AppSettings s)
    {
        bool inCenter = CenterHost.Child == ClockButton;
        double clock = CenteredClockWidth;
        double right = RightPanel.ActualWidth + RightPanel.Margin.Left + RightPanel.Margin.Right;
        if (!inCenter) right -= ClockButton.ActualWidth + ClockButton.Margin.Left + ClockButton.Margin.Right;
        bool center = s.ClockCentered && ClockText.ActualWidth > 0 && ClockPlacement.FitsCentered(ActualWidth, right, clock);

        if (center != inCenter)
        {
            if (center) { RightPanel.Children.Remove(ClockButton); CenterHost.Child = ClockButton; }
            else { CenterHost.Child = null; RightPanel.Children.Add(ClockButton); }
            ClockButton.Padding = center ? new Thickness(6, 0, 6, 0) : new Thickness(0, 0, 6, 0);
            ClockButton.Margin = center ? new Thickness(0, 3, 0, 3) : new Thickness(0, 3, 1, 3);
            ClockText.TextAlignment = center ? TextAlignment.Center : TextAlignment.Right;
        }

        double limit = center ? ClockPlacement.LeftLimit(ActualWidth, clock, LeftPanel.Margin.Left) : double.PositiveInfinity;
        if (LeftPanel.MaxWidth != limit)
        {
            LeftPanel.MaxWidth = limit;
            // a capped panel left on Stretch would sit centred in its column
            LeftPanel.HorizontalAlignment = center ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        }
    }

    /// <summary>
    /// Digits differ in width, so a ticking clock would nudge every item to its left on each change. Reserve the
    /// width of the widest possible reading (two-digit day and hour, widest digit everywhere) and right-align the text.
    /// </summary>
    private void ReserveClockWidth(AppSettings s, DateTime now)
    {
        string text = FormatClock(s, now, reserveWidth: true);

        _widestDigit ??= WidestDigit();
        string template = System.Text.RegularExpressions.Regex.Replace(text, "[0-9]", _widestDigit);
        if (template == _clockTemplate) return;
        _clockTemplate = template;

        var ft = new FormattedText(template, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(ClockText.FontFamily, ClockText.FontStyle, ClockText.FontWeight, ClockText.FontStretch),
            ClockText.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        ClockText.MinWidth = Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + 1;
    }

    private string WidestDigit()
    {
        string best = "0";
        double bestWidth = 0;
        for (char c = '0'; c <= '9'; c++)
        {
            var ft = new FormattedText(new string(c, 8), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(ClockText.FontFamily, ClockText.FontStyle, ClockText.FontWeight, ClockText.FontStretch),
                ClockText.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            if (ft.WidthIncludingTrailingWhitespace > bestWidth) { bestWidth = ft.WidthIncludingTrailingWhitespace; best = c.ToString(); }
        }
        return best;
    }
}
