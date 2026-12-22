using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PearUI.Actions;
using PearUI.Core;
using PearUI.MenuBar;
using PearUI.Native;
using PearUI.Widgets;
using Forms = System.Windows.Forms;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>The Server widget may run the commands below, each after a click that confirms it. Off until switched on, and there are none until the user writes them.</summary>
        public bool ServerCommandsOn { get; set; }
        public List<ServerCommand> ServerCommands { get; set; } = new();
    }
}

namespace PearUI.Widgets
{
    /// <summary>Runs one of the user's own commands on the server of the Server widget, over the same ssh name.</summary>
    internal static class ServerRunner
    {
        public static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);

        public sealed record Result(bool Ok, string Outcome, string Output);

        /// <summary>The ones that can be run now.</summary>
        public static List<ServerCommand> Ready => SettingsStore.Current.ServerCommandsOn && ServerWatch.Host.Length > 0
            ? (SettingsStore.Current.ServerCommands ?? new()).Where(ServerCommand.Usable).ToList() : new();

        public static async Task<Result> RunAsync(string host, string line)
        {
            var (name, port) = ServerReport.Address(host);
            if (!ActionTemplate.IsHost(name)) return new(false, Loc.T("Not a server name"), "");
            var start = ServerWatch.Ssh(name, port, line);
            if (!File.Exists(start.FileName)) return new(false, Loc.T("Windows' OpenSSH is missing"), "");
            using var p = new Process { StartInfo = start };
            using var limit = new CancellationTokenSource(Limit);
            try
            {
                p.Start();
                p.StandardInput.Close();   // nothing to type: a command that asks for something ends instead of waiting
                var output = p.StandardOutput.ReadToEndAsync(limit.Token);
                var errors = p.StandardError.ReadToEndAsync(limit.Token);
                string said = await output, error = await errors;
                await p.WaitForExitAsync(limit.Token);
                string text = await Task.Run(() => ServerCommand.Clean(string.IsNullOrWhiteSpace(error) ? said : said + "\n" + error));
                if (p.ExitCode == 0) return new(true, Loc.T("Done"), text);
                return new(false, p.ExitCode == 255 && said.Length == 0 ? Loc.T(ServerWatch.Why(error)) : Loc.F("Ended with error {0}", p.ExitCode), text);   // 255 is ssh's own
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch { }   // it ended by itself just now
                return new(false, Loc.F("No answer after {0} minutes. It may still be running on the server.", (int)Limit.TotalMinutes), "");
            }
            catch (Exception quiet) { ErrorLog.Note(quiet); return new(false, Loc.T("No connection"), ""); }
        }
    }

    /// <summary>Shows exactly what will run and where, runs it after a click on Run, and shows what it said.</summary>
    internal sealed class ServerCommandCard : BarPopup
    {
        private readonly TextBlock _outcome = new() { FontSize = 12, Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        private readonly TextBox _output = Mono("");
        private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        private readonly ServerCommand _command;
        private readonly string _host;
        private bool _closed;

        private ServerCommandCard(ServerCommand command, string host) : base(460)
        {
            (_command, _host) = (new ServerCommand { Name = command.Name.Trim(), Line = command.Line.Trim() }, host);   // what is shown is what runs
            var root = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
            root.Children.Add(PopupParts.Title(_command.Name));
            root.Children.Add(PopupParts.Small(Loc.F("Runs this on {0}:", host)));
            var line = Mono(_command.Line);
            line.Margin = new Thickness(0, 8, 0, 0);
            line.MaxHeight = 120;
            root.Children.Add(line);
            root.Children.Add(_outcome);
            _output.Margin = new Thickness(0, 8, 0, 0);
            _output.MaxHeight = 320;
            _output.Visibility = Visibility.Collapsed;
            root.Children.Add(_output);
            _buttons.Children.Add(Button("Cancel", "FlatButton", CloseMenu));
            _buttons.Children.Add(Button("Run", "AccentButton", Run));
            root.Children.Add(_buttons);
            Content = root;
            Closed += (_, _) => _closed = true;
        }

        public static void Ask(ServerCommand command)
        {
            Win32.GetCursorPos(out var p);
            new ServerCommandCard(command, ServerWatch.Host).ShowAt(p.X, p.Y);
        }

        private async void Run()
        {
            _buttons.Visibility = Visibility.Collapsed;
            _outcome.Visibility = Visibility.Visible;
            _outcome.Text = Loc.T("Running…");
            Fit();
            var result = await ServerRunner.RunAsync(_host, _command.Line);
            if (_closed)
            {
                // It went on without the card.
                NotificationBanners.ShowOwn(_command.Name, result.Outcome, () => { var card = new ServerCommandCard(_command, _host); card.Show(result); Forms.Screen s = Forms.Screen.PrimaryScreen; card.ShowAt(s.WorkingArea.Right - 1, s.WorkingArea.Top + 8); });
                return;
            }
            Show(result);
            Fit();
        }

        private void Show(ServerRunner.Result result)
        {
            _buttons.Visibility = Visibility.Collapsed;
            _outcome.Visibility = Visibility.Visible;
            _outcome.Text = result.Outcome;
            _outcome.FontWeight = result.Ok ? FontWeights.Normal : FontWeights.SemiBold;
            _output.Text = result.Output;
            _output.Visibility = result.Output.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _output.ScrollToEnd();
        }

        private static Button Button(string text, string style, Action click)
        {
            var b = new Button { Content = text, Margin = new Thickness(8, 0, 0, 0), MinWidth = 80 };
            b.SetResourceReference(StyleProperty, style);
            b.Click += (_, _) => click();
            return b;
        }

        /// <summary>Text as the server means it, that can be selected and copied.</summary>
        private static TextBox Mono(string text)
        {
            var box = new TextBox
            {
                Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 6, 8, 6), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            box.SetResourceReference(Control.BackgroundProperty, "Brush.Field");
            box.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
            return box;
        }
    }

    /// <summary>Where the user writes the commands: Settings → Desktop, with the widgets.</summary>
    internal static class ServerCommandsPanel
    {
        public static FrameworkElement Create()
        {
            var s = SettingsStore.Current;
            s.ServerCommands ??= new();
            var rows = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            void Fill()
            {
                rows.Children.Clear();
                foreach (var command in s.ServerCommands)
                {
                    var c = command;
                    var line = new Grid { Margin = new Thickness(0, 6, 0, 0) };
                    foreach (var width in new[] { new GridLength(150), new GridLength(1, GridUnitType.Star), GridLength.Auto }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
                    var name = PanelParts.Box(c.Name, v => c.Name = v);
                    var run = PanelParts.Box(c.Line, v => c.Line = v);
                    name.ToolTip = Loc.T("Name");
                    run.ToolTip = Loc.T("Command");
                    run.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                    run.Margin = new Thickness(8, 0, 8, 0);
                    var remove = PanelParts.Button("Remove", () => { s.ServerCommands.Remove(c); SettingsStore.Save(); Fill(); });
                    remove.Margin = new Thickness(0);
                    Grid.SetColumn(run, 1);
                    Grid.SetColumn(remove, 2);
                    line.Children.Add(name);
                    line.Children.Add(run);
                    line.Children.Add(remove);
                    rows.Children.Add(line);
                }
            }
            Fill();
            return PanelParts.Section("SERVER COMMANDS",
                PanelParts.Check("Let the Server widget run my commands", s.ServerCommandsOn, on => s.ServerCommandsOn = on, first: true),
                PanelParts.Hint("Right-click the Server widget to choose one. It shows what will run and runs it only after you click Run, over ssh as you, with your rights on the server."),
                rows,
                PanelParts.Button("Add Command", () => { s.ServerCommands.Add(new ServerCommand()); Fill(); }));
        }
    }
}
