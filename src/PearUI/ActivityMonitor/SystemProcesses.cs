using System.Runtime.InteropServices;

namespace PearUI.ActivityMonitor;

/// <summary>What Windows says about one process at one moment.</summary>
internal sealed class ProcSample
{
    public int Pid;
    public string Name = "";
    public int Parent;                          // may have ended, and its number may be another process by now
    public long Started;                        // in 100 ns units; with the number it tells two processes apart
    public int Threads, Handles;
    public long WorkingSet, PrivateWs, Commit;
    public long Cpu100ns;                       // user + kernel time, in 100 ns units
    public long ReadBytes, WriteBytes, ReadOps, WriteOps;
}

internal readonly record struct MemoryInfo(long PhysicalTotal, long PhysicalAvailable, long Cached, long CommitTotal, long CommitLimit,
                                           int Processes, int Threads, int Handles);

internal readonly record struct NetTotals(long BytesIn, long BytesOut, long PacketsIn, long PacketsOut);

/// <summary>
/// Reads every process in one call (NtQuerySystemInformation), which is far cheaper than asking each process on its own, plus the
/// machine-wide numbers the bottom panel shows.
/// </summary>
internal static class SystemProcesses
{
    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int ret);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    private struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public nuint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }
    [DllImport("psapi.dll")] private static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION info, int size);

    [DllImport("iphlpapi.dll")] private static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int tableClass, int reserved);

    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    /// <summary>Every process; null when Windows did not answer. Offsets are those of SYSTEM_PROCESS_INFORMATION on 64-bit Windows 10 and 11.</summary>
    public static List<ProcSample> Read()
    {
        var list = new List<ProcSample>(400);
        int size = 1 << 20;
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            int status;
            while ((status = NtQuerySystemInformation(5 /*SystemProcessInformation*/, buf, size, out int need)) == StatusInfoLengthMismatch)
            {
                Marshal.FreeHGlobal(buf);
                size = Math.Max(size * 2, need + 65536);
                buf = Marshal.AllocHGlobal(size);
            }
            if (status < 0) return null;

            long off = 0;
            while (true)
            {
                IntPtr p = buf + (int)off;
                int next = Marshal.ReadInt32(p);
                int nameLen = (ushort)Marshal.ReadInt16(p, 56);
                IntPtr nameBuf = Marshal.ReadIntPtr(p, 64);
                int pid = (int)Marshal.ReadInt64(p, 80);
                list.Add(new ProcSample
                {
                    Pid = pid,
                    Name = nameLen > 0 && nameBuf != IntPtr.Zero ? Marshal.PtrToStringUni(nameBuf, nameLen / 2) : pid == 0 ? "System Idle Process" : "System",
                    Parent = (int)Marshal.ReadInt64(p, 88),
                    Started = Marshal.ReadInt64(p, 32),
                    Threads = Marshal.ReadInt32(p, 4),
                    PrivateWs = Marshal.ReadInt64(p, 8),
                    Cpu100ns = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48),
                    Handles = Marshal.ReadInt32(p, 96),
                    WorkingSet = Marshal.ReadInt64(p, 144),
                    Commit = Marshal.ReadInt64(p, 184),
                    ReadOps = Marshal.ReadInt64(p, 208),
                    WriteOps = Marshal.ReadInt64(p, 216),
                    ReadBytes = Marshal.ReadInt64(p, 232),
                    WriteBytes = Marshal.ReadInt64(p, 240),
                });
                if (next == 0) break;
                off += next;
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    /// <summary>Idle, kernel (which includes idle) and user time of the whole machine, in 100 ns units.</summary>
    public static (long Idle, long Kernel, long User) CpuTimes() =>
        GetSystemTimes(out long idle, out long kernel, out long user) ? (idle, kernel, user) : (0, 0, 0);

    public static MemoryInfo Memory()
    {
        var pi = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
        if (!GetPerformanceInfo(out pi, (int)pi.cb)) return default;
        long page = (long)pi.PageSize;
        return new MemoryInfo((long)pi.PhysicalTotal * page, (long)pi.PhysicalAvailable * page, (long)pi.SystemCache * page,
                              (long)pi.CommitTotal * page, (long)pi.CommitLimit * page, (int)pi.ProcessCount, (int)pi.ThreadCount, (int)pi.HandleCount);
    }

    [DllImport("iphlpapi.dll")] private static extern int GetIfTable2(out IntPtr table);
    [DllImport("iphlpapi.dll")] private static extern void FreeMibTable(IntPtr table);

    /// <summary>
    /// Bytes and packets that went through the real network adapters since they came up. Windows also lists every filter on top of an adapter
    /// with the same numbers, and a VPN's traffic goes through the real adapter as well: adding them all up gave several times the truth.
    /// </summary>
    public static NetTotals Network() => ReadNetwork() ?? default;

    /// <summary>The same; null when the reading failed.</summary>
    public static NetTotals? ReadNetwork()
    {
        long bi = 0, bo = 0, pi = 0, po = 0;
        try
        {
            if (GetIfTable2(out IntPtr table) != 0) return null;
            try
            {
                int rows = Marshal.ReadInt32(table);
                for (int i = 0; i < rows; i++)
                {
                    IntPtr row = table + 8 + i * 1352;                 // MIB_IF_ROW2
                    byte flags = Marshal.ReadByte(row, 1152);          // 1 = a real adapter, 2 = a filter on top of one
                    if ((flags & 3) != 1 || Marshal.ReadInt32(row, 1156) != 1 /*up*/) continue;
                    bi += Marshal.ReadInt64(row, 1208); bo += Marshal.ReadInt64(row, 1280);
                    pi += Marshal.ReadInt64(row, 1216) + Marshal.ReadInt64(row, 1224);
                    po += Marshal.ReadInt64(row, 1288) + Marshal.ReadInt64(row, 1296);
                }
            }
            finally { FreeMibTable(table); }
        }
        catch (Exception quiet) { PearUI.Core.ErrorLog.Note(quiet); return null; }
        return new NetTotals(bi, bo, pi, po);
    }

    private static System.Diagnostics.PerformanceCounterCategory _disk;

    /// <summary>Bytes read from and written to the drives since Windows started. What the processes read and write is not the same: it has
    /// files that are still in memory, and data passed between programs. Null when the reading failed.</summary>
    public static (long Read, long Written)? Disk()
    {
        try
        {
            var data = (_disk ??= new("PhysicalDisk")).ReadCategory();
            long? Raw(string counter) => data[counter]?["_Total"]?.RawValue;
            return Raw("Disk Read Bytes/sec") is { } read && Raw("Disk Write Bytes/sec") is { } written ? (read, written) : null;
        }
        catch (Exception quiet) { PearUI.Core.ErrorLog.Note(quiet); return null; }
    }

    /// <summary>For each process: how many TCP connections it has open and how many ports it listens on. Null when the reading failed.</summary>
    public static Dictionary<int, (int Established, int Listening)> TcpByProcess()
    {
        var result = new Dictionary<int, (int, int)>();
        bool all = CountTcp(result, 2 /*AF_INET*/, rowSize: 24, stateAt: 0, pidAt: 20);     // MIB_TCPROW_OWNER_PID: state, local addr, local port, remote addr, remote port, pid
        all &= CountTcp(result, 23 /*AF_INET6*/, rowSize: 56, stateAt: 48, pidAt: 52);      // MIB_TCP6ROW_OWNER_PID: the state comes after the addresses
        return all ? result : null;
    }

    private static bool CountTcp(Dictionary<int, (int, int)> result, int family, int rowSize, int stateAt, int pidAt)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 5 /*TCP_TABLE_OWNER_PID_ALL*/, 0);
        if (size <= 0) return true;
        size += 4096;   // room for the connections that are made in between
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, family, 5, 0) != 0) return false;
            int rows = Marshal.ReadInt32(buf);
            for (int i = 0; i < rows; i++)
            {
                IntPtr row = buf + 4 + i * rowSize;
                int state = Marshal.ReadInt32(row, stateAt), pid = Marshal.ReadInt32(row, pidAt);
                result.TryGetValue(pid, out var c);
                if (state == 5) c.Item1++;        // established
                else if (state == 2) c.Item2++;   // listening
                result[pid] = c;
            }
            return true;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}

/// <summary>What the graphics card is doing: per process and as a whole.</summary>
internal sealed class GpuInfo
{
    /// <summary>Per process: how busy its busiest engine (3D, video, compute…) is, in percent, and which engine that is.</summary>
    public Dictionary<int, (double Percent, string Engine)> Busy = new();
    /// <summary>Per process: dedicated and shared graphics memory in bytes.</summary>
    public Dictionary<int, (long Dedicated, long Shared)> Memory = new();
    /// <summary>The busiest engine of the whole card, in percent (what Task Manager shows as "GPU").</summary>
    public double Total;
    public long DedicatedUsed, SharedUsed;
}

/// <summary>
/// Reads Windows' "GPU Engine" and "GPU Process Memory" performance counters, which every graphics driver that supports WDDM 2 fills in.
/// The load counters are rates, so a value needs two readings; the first call returns zeros.
/// </summary>
internal sealed class GpuSampler
{
    private readonly System.Diagnostics.PerformanceCounterCategory _engine = new("GPU Engine");
    private readonly System.Diagnostics.PerformanceCounterCategory _processMemory = new("GPU Process Memory");
    private readonly System.Diagnostics.PerformanceCounterCategory _adapterMemory = new("GPU Adapter Memory");
    private Dictionary<string, System.Diagnostics.CounterSample> _previous = new();
    private readonly Retry _retry = new();

    /// <summary>Null when a reading failed: what was shown stays. Empty when it keeps failing, as on a PC without these counters (an old
    /// driver, a virtual machine); it is still tried once a minute, as the counters also stop for a while when the driver restarts.</summary>
    public GpuInfo Read()
    {
        var info = new GpuInfo();
        if (!_retry.Due(DateTime.UtcNow)) return _retry.Lasting ? info : null;
        try
        {
            var data = _engine.ReadCategory();
            if (!data.Contains("Utilization Percentage")) throw new InvalidOperationException("Windows has no GPU load counter.");
            var current = new Dictionary<string, System.Diagnostics.CounterSample>();
            var perEngine = new Dictionary<string, double>();   // adapter + engine → load of all processes together
            foreach (System.Collections.DictionaryEntry e in data["Utilization Percentage"])
            {
                string name = (string)e.Key;
                var sample = ((System.Diagnostics.InstanceData)e.Value).Sample;
                current[name] = sample;
                if (!_previous.TryGetValue(name, out var before)) continue;
                double pct = System.Diagnostics.CounterSample.Calculate(before, sample);
                if (double.IsNaN(pct) || pct <= 0) continue;

                // pid_1234_luid_0x…_0x…_phys_0_eng_3_engtype_3D
                int pidAt = name.IndexOf("pid_", StringComparison.Ordinal), luidAt = name.IndexOf("_luid_", StringComparison.Ordinal);
                int typeAt = name.IndexOf("_engtype_", StringComparison.Ordinal), engAt = name.IndexOf("_eng_", StringComparison.Ordinal);
                if (pidAt < 0 || luidAt < 0 || typeAt < 0 || !int.TryParse(name.AsSpan(pidAt + 4, luidAt - pidAt - 4), out int pid)) continue;
                string type = name[(typeAt + 9)..];
                string engineKey = name[(luidAt + 1)..typeAt] + "_" + type;   // the same engine of the same card, whichever process uses it
                perEngine[engineKey] = perEngine.GetValueOrDefault(engineKey) + pct;
                if (!info.Busy.TryGetValue(pid, out var busy) || pct > busy.Percent) info.Busy[pid] = (pct, type.Length == 0 ? "GPU" : type);
            }
            _previous = current;
            info.Total = Math.Min(100, perEngine.Values.DefaultIfEmpty(0).Max());

            // Windows' "Dedicated Usage" of a process can be far too high: the Desktop Window Manager showed 9 GB while the whole card used 3.
            // "Local Usage" is what the process really has on the card; on a graphics chip without memory of its own it also counts normal
            // memory, so the lower of the two is the right one on both.
            var memory = _processMemory.ReadCategory();
            var local = memory.Contains("Local Usage") ? memory["Local Usage"] : null;
            foreach (var counter in new[] { "Dedicated Usage", "Shared Usage" })
            {
                if (!memory.Contains(counter)) continue;
                foreach (System.Collections.DictionaryEntry e in memory[counter])
                {
                    string name = (string)e.Key;
                    int luidAt = name.IndexOf("_luid_", StringComparison.Ordinal);
                    if (!name.StartsWith("pid_") || luidAt < 0 || !int.TryParse(name.AsSpan(4, luidAt - 4), out int pid)) continue;
                    long value = ((System.Diagnostics.InstanceData)e.Value).RawValue;
                    if (counter == "Dedicated Usage" && local != null && local.Contains(name)) value = Math.Min(value, local[name].RawValue);
                    info.Memory.TryGetValue(pid, out var m);
                    info.Memory[pid] = counter == "Dedicated Usage" ? (m.Dedicated + value, m.Shared) : (m.Dedicated, m.Shared + value);
                }
            }

            var adapters = _adapterMemory.ReadCategory();
            if (adapters.Contains("Dedicated Usage")) foreach (System.Collections.DictionaryEntry e in adapters["Dedicated Usage"]) info.DedicatedUsed += ((System.Diagnostics.InstanceData)e.Value).RawValue;
            if (adapters.Contains("Shared Usage")) foreach (System.Collections.DictionaryEntry e in adapters["Shared Usage"]) info.SharedUsed += ((System.Diagnostics.InstanceData)e.Value).RawValue;
            _retry.Worked();
            return info;
        }
        catch (Exception quiet)
        {
            PearUI.Core.ErrorLog.Note(quiet);
            _retry.Failed(DateTime.UtcNow);
            return _retry.Lasting ? new GpuInfo() : null;
        }
    }
}
