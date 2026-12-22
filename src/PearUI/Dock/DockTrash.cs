using System.Runtime.InteropServices;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.Dock;

/// <summary>
/// Whether the Recycle Bin has something in it, for the icon in every Dock. Windows looks through the bin of every drive to answer that (50 to
/// 250 ms), so it is asked away from the UI thread, and only after Windows said that something changed in there.
/// </summary>
public partial class DockWindow
{
    private static bool? _trashFull;   // null: not known yet
    private static bool _countingTrash, _countAgain;
    private static RecycleBinNotice _trashNotice;
    private static DispatcherTimer _trashSoon, _trashLate;
    private static readonly TimeSpan TrashSettle = TimeSpan.FromSeconds(1.5), TrashRest = TimeSpan.FromSeconds(30);
    private static long _trashCounted = -100_000;

    private static void WatchTrash()
    {
        if (_trashSoon == null)
        {
            // A folder with thousands of files on its way to the bin sends a message for each: look once, a moment later.
            _trashSoon = new DispatcherTimer(DispatcherPriority.Background) { Interval = TrashSettle };
            _trashSoon.Tick += (_, _) => { _trashSoon.Stop(); CheckTrash(); };
            // Programs that clean up a disk can empty the bin without a word.
            _trashLate = new DispatcherTimer(DispatcherPriority.Background);
            _trashLate.Tick += (_, _) => CheckTrash();
        }
        _trashNotice ??= new RecycleBinNotice(() =>
        {
            if (_trashSoon.IsEnabled) return;
            // Programs that throw away files of their own all day long each time ask for the next count: not more than one every half minute.
            var rest = TrashRest - TimeSpan.FromMilliseconds(Environment.TickCount64 - _trashCounted);
            _trashSoon.Interval = rest > TrashSettle ? rest : TrashSettle;
            _trashSoon.Start();
        });
        _trashLate.Interval = _trashNotice.Working ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(1);
        _trashLate.Start();
    }

    private static void UnwatchTrash()
    {
        _trashSoon?.Stop();
        _trashLate?.Stop();
        _trashNotice?.Dispose();
        _trashNotice = null;
    }

    private static async void CheckTrash()
    {
        if (_countingTrash) { _countAgain = true; return; }
        _countingTrash = true;
        try
        {
            do
            {
                _countAgain = false;
                _trashCounted = Environment.TickCount64;
                if (await Task.Run(CountTrash) is not long count) return;
                if (_trashFull == count > 0) continue;
                ShellIcons.TrashFull = count > 0;
                _trashFull = count > 0;
                foreach (var dock in Docks)
                    if (dock._views.TryGetValue("trash", out var view)) LoadIconAsync(view.Image, TrashParsingName, useCache: false);
            }
            while (_countAgain);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        finally { _countingTrash = false; }
    }

    private static long? CountTrash()
    {
        var info = new Win32.SHQUERYRBINFO { cbSize = Marshal.SizeOf<Win32.SHQUERYRBINFO>() };
        return Win32.SHQueryRecycleBin(null, ref info) == 0 ? info.i64NumItems : null;
    }

    private static bool _emptying;

    /// <summary>Windows asks first and shows how far it is, as from File Explorer. On a thread of its own: a full bin takes minutes.</summary>
    private static void EmptyTrash()
    {
        if (_emptying) return;
        _emptying = true;
        var ui = Dispatcher.CurrentDispatcher;
        var work = new Thread(() =>
        {
            try { Win32.SHEmptyRecycleBin(IntPtr.Zero, null, 0); }
            catch (Exception quiet) { ErrorLog.Note(quiet); }
            ui.BeginInvoke(() => { _emptying = false; CheckTrash(); });
        }) { IsBackground = true, Name = "Empty Recycle Bin" };
        work.SetApartmentState(ApartmentState.STA);   // it shows windows
        work.Start();
    }
}
