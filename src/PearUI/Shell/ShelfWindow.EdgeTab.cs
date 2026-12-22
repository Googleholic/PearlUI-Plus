using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using PearUI.Core;
using PearUI.Native;
using Forms = System.Windows.Forms;

namespace PearUI.Shell;

/// <summary>The thin tab at the edge of the screen that opens the Shelf.</summary>
public static partial class ShelfWindow
{
    /// <summary>A thin strip at the right edge of the main display. Drag files over it and the Shelf slides out; click it to open the Shelf.</summary>
    private sealed class EdgeTab : OverlayWindow
    {
        private readonly Border _bar = new() { Cursor = Cursors.Hand };
        private readonly DispatcherTimer _hover = new() { Interval = TimeSpan.FromMilliseconds(180) };
        private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(250) };

        public EdgeTab() : base(SurfaceKind.Popup, noActivate: true)
        {
            Title = "PearUI Shelf Tab";
            FallbackCornerRadius = 2;
            AllowDrop = true;
            _bar.SetResourceReference(Border.BackgroundProperty, "Brush.Pressed");
            _bar.ToolTip = Loc.T("Shelf: drag files here to hold them");
            AutomationProperties.SetName(this, Loc.T("Shelf"));
            Content = _bar;

            // Wait a moment before opening, so a drag that only crosses the edge on its way to another display does not pop the Shelf up.
            _hover.Tick += (_, _) => { _hover.Stop(); ShelfWindow.Show(fromDrag: true); };
            DragEnter += (_, e) => OnDrag(e, entering: true);
            DragOver += (_, e) => OnDrag(e, entering: false);
            DragLeave += (_, _) => { _hover.Stop(); Highlight(false); };
            Drop += (_, e) =>
            {
                e.Handled = true;
                _hover.Stop();
                Highlight(false);
                var files = DroppedFiles(e);
                if (files is not { Length: > 0 }) return;
                ShelfWindow.Show(fromDrag: true);
                _panel?.MarkDropped();
                AddFiles(files);
            };
            MouseLeftButtonUp += (_, _) => Toggle();
            // Resting the pointer on the tab opens the Shelf (not while a mouse button is down: that is a drag, handled above).
            _rest.Tick += (_, _) => { _rest.Stop(); if (!IsOpen && !AnyMouseButtonDown()) ShelfWindow.Show(hover: true); };
            MouseEnter += (_, _) => { if (!IsOpen && !AnyMouseButtonDown()) _rest.Start(); };
            MouseLeave += (_, _) => _rest.Stop();
            Closed += (_, _) => { _hover.Stop(); _rest.Stop(); };
        }

        private void OnDrag(DragEventArgs e, bool entering)
        {
            e.Handled = true;
            e.Effects = DropEffect(e);
            if (e.Effects == DragDropEffects.None) return;
            Highlight(true);
            if (entering && !IsOpen) _hover.Start();
        }

        private void Highlight(bool on) => _bar.SetResourceReference(Border.BackgroundProperty, on ? "Brush.Accent" : "Brush.Pressed");

        /// <summary>Right edge of the primary display's work area, centred top to bottom.</summary>
        public void Place()
        {
            var screen = Forms.Screen.PrimaryScreen;
            if (screen == null) return;
            var area = screen.WorkingArea;
            double s = Win32.GetScaleForScreen(screen);
            int w = (int)Math.Ceiling(TabWidth * s), h = (int)Math.Ceiling(TabHeight * s);
            int x = area.Right - w, y = area.Top + (area.Height - h) / 2;
            var handle = new WindowInteropHelper(this).EnsureHandle();
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = TabWidth;
            Height = TabHeight;
            Left = x / s;
            Top = y / s;
            Win32.SetWindowPos(handle, Win32.HWND_TOPMOST, x, y, w, h, Win32.SWP_NOACTIVATE);
        }
    }
}
