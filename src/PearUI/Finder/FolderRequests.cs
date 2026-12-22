using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>
/// The running PearUI's end of "Open folders in Finder": Windows starts a short-lived second copy for each folder (FolderCommand), and that
/// one passes the folder on through this pipe. Only this user's programs can connect, and all they can ask for is to show a folder.
/// </summary>
internal static class FolderRequests
{
    private const string PipeName = "PearUI.Folders.v1";
    private const int MaxLength = 256 * 1024;
    private static CancellationTokenSource _stop;

    // ---------------------------------------------------------------- in the running PearUI
    public static void Start()
    {
        if (_stop != null) return;
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        _ = Task.Run(() => Listen(token));
    }

    public static void Stop()
    {
        _stop?.Cancel();
        _stop = null;
    }

    private static async Task Listen(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                _ = Answer(pipe);   // a folder on a slow network drive must not hold up the next one
                pipe = null;
            }
            catch (OperationCanceledException) { }
            catch (Exception quiet) { ErrorLog.Note(quiet); try { await Task.Delay(1000, stop); } catch (OperationCanceledException) { } }
            finally { pipe?.Dispose(); }
        }
    }

    private static async Task Answer(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            try
            {
                using var limit = new CancellationTokenSource(5000);
                var paths = await Read(pipe, limit.Token);
                long window = 0;
                if (paths.Length > 0 && Path.IsPathFullyQualified(paths[0]) && await Task.Run(() => Directory.Exists(paths[0]))
                    && !limit.IsCancellationRequested)   // too late: the copy that asked opens File Explorer, and one window is enough
                    window = await Application.Current.Dispatcher.InvokeAsync(() => FinderWindow.ShowFolder(paths[0], paths.Skip(1).ToList()).ToInt64());
                await pipe.WriteAsync(BitConverter.GetBytes(window), limit.Token);
                await pipe.FlushAsync(limit.Token);
            }
            catch (Exception quiet) { ErrorLog.Note(quiet); }
        }
    }

    private static async Task<string[]> Read(Stream s, CancellationToken stop)
    {
        var head = new byte[4];
        await s.ReadExactlyAsync(head, stop);
        int length = BitConverter.ToInt32(head);
        if (length is <= 0 or > MaxLength) return Array.Empty<string>();
        var body = new byte[length];
        await s.ReadExactlyAsync(body, stop);
        return Encoding.UTF8.GetString(body).Split('\0');
    }

    // ---------------------------------------------------------------- in the copy Windows starts
    /// <summary>Asks the running PearUI to show a folder, with these files selected. Gives Finder's window, or zero when nobody showed it.</summary>
    public static IntPtr Send(string folder, IEnumerable<string> select)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(500);
            byte[] body = Encoding.UTF8.GetBytes(string.Join('\0', select.Prepend(folder)));
            if (body.Length > MaxLength) body = Encoding.UTF8.GetBytes(folder);   // thousands of files: the folder alone
            pipe.Write(BitConverter.GetBytes(body.Length));
            pipe.Write(body);
            pipe.Flush();
            var answer = new byte[8];
            pipe.ReadExactly(answer);
            return (IntPtr)BitConverter.ToInt64(answer);
        }
        catch { return IntPtr.Zero; }   // PearUI isn't running, or is just quitting
    }
}
