using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.MenuBar;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>One value from the user's own web address in the bar. Off, and nothing is asked, until there is an address.</summary>
        public bool WebValue { get; set; }
        public string WebValueUrl { get; set; } = "";
        public string WebValuePath { get; set; } = "";
        public string WebValueLabel { get; set; } = "";
    }
}

namespace PearUI.MenuBar
{
    /// <summary>
    /// Reads the value: when it is switched on, once an hour, and on a click. A plain GET without cookies or anything about this PC, of an address only the
    /// user can set. Use it on the UI thread.
    /// </summary>
    internal sealed class WebValueService
    {
        private const int Largest = 1 << 20;
        public static WebValueService Instance { get; } = new();

        private static readonly Lazy<HttpClient> Web = new(() =>
        {
            var http = new HttpClient(new SocketsHttpHandler { UseCookies = false, MaxAutomaticRedirections = 5, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
                { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = Largest };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PearlUI");
            return http;
        });

        private readonly DispatcherTimer _hourly = new(DispatcherPriority.Background) { Interval = TimeSpan.FromHours(1) };
        private (string Url, string Path) _of;
        private int _run;
        private bool _started;

        public bool On => SettingsStore.Current.WebValue && JsonValue.Address(SettingsStore.Current.WebValueUrl) != null;
        public string Text { get; private set; }
        public string Problem { get; private set; }
        public bool Reading { get; private set; }
        public DateTime? At { get; private set; }
        public event Action Changed;

        public void Start()
        {
            if (_started) return;
            _started = true;
            _hourly.Tick += (_, _) => Read();
            SettingsStore.Changed += () => _hourly.Dispatcher.BeginInvoke(Follow);
            Follow();
        }

        private void Follow()
        {
            if (!On)
            {
                bool was = _hourly.IsEnabled;
                _hourly.Stop();
                _run++;
                (_of, Text, Problem, At, Reading) = (default, null, null, null, false);
                if (was) Changed?.Invoke();
                return;
            }
            var of = (SettingsStore.Current.WebValueUrl, SettingsStore.Current.WebValuePath);
            if (of == _of) { Changed?.Invoke(); return; }   // perhaps the label
            (_of, Text, Problem, At) = (of, null, null, null);
            Read();
        }

        public async void Read()
        {
            if (!On) return;
            _hourly.Stop();
            _hourly.Start();
            int run = ++_run;
            Reading = true;
            Changed?.Invoke();
            string text = null, problem = null;
            try
            {
                using var answer = await Web.Value.GetAsync(JsonValue.Address(_of.Url));
                if (!answer.IsSuccessStatusCode) problem = Loc.F("The address answered with error {0}", (int)answer.StatusCode);
                else
                {
                    string body = await answer.Content.ReadAsStringAsync(), path = _of.Path;
                    text = await Task.Run(() => JsonValue.Read(body, path));
                    if (text == null) problem = Loc.T("There is no value at that place in the answer");
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException) { problem = Loc.T("The address couldn't be reached"); }
            if (run != _run) return;   // another address meanwhile
            Reading = false;
            Problem = problem;
            if (text != null) (Text, At) = (text, DateTime.Now);
            Changed?.Invoke();
        }
    }

    /// <summary>The value as an item of the bar. A click reads it again.</summary>
    public partial class MenuBarWindow
    {
        private Button _webValueButton;

        private Button MakeWebValueButton()
        {
            var text = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            _webValueButton = new Button { Style = (Style)FindResource("BarButton"), Content = text };
            _webValueButton.Click += (_, _) => WebValueService.Instance.Read();
            var value = WebValueService.Instance;
            void Show()
            {
                string label = (S.WebValueLabel ?? "").Trim();
                if (label.Length > JsonValue.Longest) label = label[..JsonValue.Longest];
                _webValueButton.Visibility = value.On ? Visibility.Visible : Visibility.Collapsed;
                text.Text = (label.Length > 0 ? label + " " : "") + (value.Text ?? "–");
                text.Opacity = value.Problem != null || value.Reading ? 0.6 : 1;
                string tip = value.Reading ? Loc.T("Checking…") : value.Problem;
                if (value.At is { } at) tip = (tip == null ? "" : tip + "\n") + Loc.F("Checked at {0}", at.ToString("t"));
                _webValueButton.ToolTip = tip;
                AutomationProperties.SetName(_webValueButton, text.Text);
                UpdateOverflowButton();
            }
            value.Start();
            Show();
            value.Changed += Show;
            Closed += (_, _) => value.Changed -= Show;
            return _webValueButton;
        }
    }

    /// <summary>The value's part of Settings → Menu Bar.</summary>
    internal static class WebValuePanel
    {
        public static FrameworkElement Create()
        {
            var s = SettingsStore.Current;
            var state = PanelParts.Hint("");
            void Show()
            {
                var value = WebValueService.Instance;
                bool bad = !string.IsNullOrWhiteSpace(s.WebValueUrl) && JsonValue.Address(s.WebValueUrl) == null;
                state.Text = bad ? Loc.T("That is not a web address (http or https)") : !value.On ? "" : value.Reading ? Loc.T("Checking…") : value.Problem ?? value.Text ?? "";
                state.Visibility = state.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            var all = PanelParts.Section("A NUMBER FROM THE WEB",
                PanelParts.Check("Show a value from my own web address", s.WebValue, on => { s.WebValue = on; }, first: true),
                PanelParts.Hint("Asks this address once an hour, and when you click the item. No cookies or other details are sent with it."),
                PanelParts.Field("Address", s.WebValueUrl, v => s.WebValueUrl = v),
                PanelParts.Field("Place in the JSON", s.WebValuePath, v => s.WebValuePath = v),
                PanelParts.Hint("For example data.items[0].price. Leave it empty when the answer is only the value."),
                PanelParts.Field("Label", s.WebValueLabel, v => s.WebValueLabel = v),
                state);
            all.Loaded += (_, _) => { WebValueService.Instance.Changed += Show; SettingsStore.Changed += Show; Show(); };
            all.Unloaded += (_, _) => { WebValueService.Instance.Changed -= Show; SettingsStore.Changed -= Show; };
            return all;
        }
    }
}
