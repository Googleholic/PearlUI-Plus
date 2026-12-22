using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PearUI.Native;

/// <summary>
/// Says which names changed in a folder, in batches. FileSystemWatcher wakes a thread for every single change, and on a drive where a program is
/// at work that is hundreds of times a second, day and night. Windows keeps the changes itself until they are fetched, so this fetches them
/// once per <c>pause</c> and sleeps in between. A change after a quiet time is still told right away.
/// Everything is called on this object's own thread. Plain C# so the tests can link it.
/// </summary>
internal sealed class QuietWatcher : IDisposable
{
    private const int LocalBuffer = 512 * 1024, NetworkBuffer = 64 * 1024;   // Windows refuses more over a network

    private readonly SafeFileHandle _folder;
    private readonly string _path;
    private readonly bool _below;
    private readonly uint _what;
    private readonly TimeSpan _pause;
    private readonly int _size;
    private readonly ManualResetEvent _stop = new(false);
    private readonly Action<IReadOnlyCollection<string>> _changed;
    private readonly Action _missed, _ended;

    /// <param name="what">The same as for a FileSystemWatcher.</param>
    /// <param name="changed">Full paths, each once, however often it changed: made, gone, renamed (both names) or written.</param>
    /// <param name="missed">More changed than Windows could keep: look at everything again. It goes on watching.</param>
    /// <param name="ended">The folder or its drive went away: nothing more will come. Not called after Dispose.</param>
    /// <exception cref="Win32Exception">The folder can't be watched.</exception>
    public QuietWatcher(string folder, bool subfolders, NotifyFilters what, TimeSpan pause, Action<IReadOnlyCollection<string>> changed, Action missed = null, Action ended = null)
    {
        _path = folder.EndsWith('\\') ? folder : folder + "\\";
        (_below, _what, _pause, _changed, _missed, _ended) = (subfolders, (uint)what, pause, changed, missed, ended);
        _folder = CreateFile(folder, 1 /* FILE_LIST_DIRECTORY */, 7 /* others may read, write and delete */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x42000000 /* BACKUP_SEMANTICS | OVERLAPPED */, IntPtr.Zero);
        if (_folder.IsInvalid) throw new Win32Exception();
        _size = folder.StartsWith(@"\\", StringComparison.Ordinal) || GetDriveType(Path.GetPathRoot(Path.GetFullPath(folder))) == 4 ? NetworkBuffer : LocalBuffer;
        // The first question is asked here, so that nothing that changes after this returns is missed.
        var first = new Question(this);
        try { first.Ask(); } catch { first.Dispose(); _folder.Dispose(); throw; }
        new Thread(() => Run(first), 256 * 1024) { IsBackground = true, Name = "PearUI.Watch " + folder }.Start();
    }

    private void Run(Question q)
    {
        bool gone = false;
        try
        {
            var both = new WaitHandle[] { _stop, q.Answered };
            while (WaitHandle.WaitAny(both) == 1)
            {
                int bytes = q.Bytes();
                if (bytes == Question.Dropped)
                {
                    // Nothing is lost: Windows keeps the changes with the folder, not with the question.
                    try { q.Ask(); continue; } catch (Win32Exception) { gone = true; break; }
                }
                if (bytes < 0) { gone = true; break; }
                if (bytes == 0) { Tell(_missed); }
                else
                {
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    Read(q.Text(bytes), _path, names);
                    Tell(() => _changed(names));
                }
                // Nearly full: a lot is going on, so fetch the rest before Windows runs out of room.
                if (bytes < _size / 4 && _stop.WaitOne(_pause)) break;
                try { q.Ask(); } catch (Win32Exception) { gone = true; break; }
            }
        }
        finally
        {
            q.Dispose();
            _folder.Dispose();
        }
        if (gone && !_stop.WaitOne(0)) Tell(_ended);
    }

    /// <summary>An error in what listens must not end PearUI, nor the watching.</summary>
    private static void Tell(Action listener)
    {
        try { listener?.Invoke(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    /// <summary>The names in one answer of ReadDirectoryChangesW: for each, where the next one starts, what happened, the length and the name.</summary>
    internal static void Read(ReadOnlySpan<byte> answer, string folder, ISet<string> into)
    {
        while (answer.Length >= 12)
        {
            int next = MemoryMarshal.Read<int>(answer), length = MemoryMarshal.Read<int>(answer[8..]);
            if (length < 0 || length > answer.Length - 12) return;
            if (length > 0) into.Add(folder + Encoding.Unicode.GetString(answer.Slice(12, length)));
            if (next <= 0 || next > answer.Length) return;
            answer = answer[next..];
        }
    }

    public void Dispose() => _stop.Set();   // the thread closes the rest

    /// <summary>One request to Windows, asked again and again with the same memory.</summary>
    private sealed unsafe class Question : IDisposable
    {
        private readonly QuietWatcher _of;
        private readonly byte* _buffer;
        private readonly NativeOverlapped* _state;
        private bool _open;
        public readonly ManualResetEvent Answered = new(false);
        /// <summary>The thread that made this ended, and Windows took back what it had asked.</summary>
        public const int Dropped = -2;

        public Question(QuietWatcher of)
        {
            _of = of;
            _buffer = (byte*)NativeMemory.Alloc((nuint)of._size);   // only what an answer fills takes memory
            _state = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
            _state->EventHandle = Answered.SafeWaitHandle.DangerousGetHandle();
        }

        public void Ask()
        {
            _open = ReadDirectoryChangesW(_of._folder, _buffer, _of._size, _of._below, _of._what, null, _state, null);
            if (!_open) throw new Win32Exception();
        }

        /// <summary>How long the answer is; 0 when there was too much to keep, -1 when there will be none.</summary>
        public int Bytes()
        {
            _open = false;
            if (GetOverlappedResult(_of._folder, _state, out int bytes, false)) return bytes;
            return Marshal.GetLastWin32Error() switch { 1022 /* ERROR_NOTIFY_ENUM_DIR */ => 0, 995 /* ERROR_OPERATION_ABORTED */ => Dropped, _ => -1 };
        }

        public ReadOnlySpan<byte> Text(int bytes) => new(_buffer, bytes);

        public void Dispose()
        {
            // Windows may still write to the memory until it says it has let go of it.
            if (_open) { CancelIoEx(_of._folder, _state); GetOverlappedResult(_of._folder, _state, out _, true); }
            NativeMemory.Free(_buffer);
            NativeMemory.Free(_state);
            Answered.Dispose();
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint how, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool ReadDirectoryChangesW(SafeFileHandle folder, void* buffer, int size, bool below, uint what, int* bytes, NativeOverlapped* state, void* done);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool GetOverlappedResult(SafeFileHandle file, NativeOverlapped* state, out int bytes, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern unsafe bool CancelIoEx(SafeFileHandle file, NativeOverlapped* state);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern uint GetDriveType(string root);
}
