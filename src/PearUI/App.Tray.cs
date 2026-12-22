using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using PearUI.ControlCenter;
using PearUI.Core;
using PearUI.Dock;
using PearUI.Launcher;
using PearUI.MenuBar;
using PearUI.Native;
using PearUI.Settings;
using PearUI.Themes;
using PearUI.WindowControls;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace PearUI;

/// <summary>The icon in the notification area.</summary>
public partial class App
{
    // ===================== tray =====================
    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(Loc.T("Search…"), null, (_, _) => ToggleLauncher());
        menu.Items.Add(Loc.T("PearUI Settings…"), null, (_, _) => ShowSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Loc.T("Quit PearUI"), null, (_, _) => Dispatcher.BeginInvoke(Quit));

        _tray = new Forms.NotifyIcon
        {
            Text = "PearUI",
            Icon = CreateTrayIcon(),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowSettings(); };
    }

    /// <summary>
    /// Writes a multi-size .ico with PNG-compressed, fully transparent images.
    /// (System.Drawing.Icon.Save drops the alpha channel and gives a black box.)
    /// </summary>
    private static void WritePngIco(string path, int[] sizes)
    {
        var images = sizes.Select(s =>
        {
            using var bmp = Shell.PearLogo.CreateColorBitmap(s);
            using var ms = new MemoryStream();
            bmp.Save(ms, Drawing.Imaging.ImageFormat.Png);
            return (Size: s, Data: ms.ToArray());
        }).ToList();

        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((short)0); w.Write((short)1); w.Write((short)images.Count); // ICONDIR
        int offset = 6 + 16 * images.Count;
        foreach (var (size, data) in images)                                   // ICONDIRENTRY
        {
            w.Write((byte)(size >= 256 ? 0 : size)); w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);
            w.Write(data.Length); w.Write(offset);
            offset += data.Length;
        }
        foreach (var (_, data) in images) w.Write(data);
    }

    private static Drawing.Icon CreateTrayIcon() => Shell.PearLogo.CreateIcon(32);
}
