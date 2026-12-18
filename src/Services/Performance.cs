namespace DynamicNotch;

// PDH's English paths work on localized installations too. Aggregate process instances
// per physical GPU engine, then report the busiest engine (as in Task Manager).
internal sealed class Performance : IDisposable
{
    [DllImport("kernel32")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [StructLayout(LayoutKind.Sequential)] struct Mem { public uint Length, Load; public ulong Total, Avail, Page, FreePage, Virtual, FreeVirtual, Extended; }
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref Mem data);
    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern uint PdhOpenQuery(string? src, nint context, out nint query);
    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounter(nint query, string path, nint context, out nint counter);
    [DllImport("pdh")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint bytes, out uint count, nint data);
    [DllImport("pdh")] static extern uint PdhCloseQuery(nint query);
    [StructLayout(LayoutKind.Sequential)] struct Entry { public nint Name; public uint Status; public double Value; }
    nint query, counter;
    long lastTotal, lastIdle;
    public double Cpu = -1, Gpu = -1, Ram = -1;
    public void Update()
    {
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long total = kernel + user;
            if (lastTotal > 0 && total > lastTotal) Cpu = Math.Clamp(1d - (idle - lastIdle) / (double)(total - lastTotal), 0, 1);
            lastTotal = total; lastIdle = idle;
        }
        var mem = new Mem { Length = (uint)Marshal.SizeOf<Mem>() };
        if (GlobalMemoryStatusEx(ref mem)) Ram = mem.Load * .01;
        if (query == 0 && PdhOpenQuery(null, 0, out query) == 0) PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", 0, out counter);
        Gpu = -1;
        if (counter == 0 || PdhCollectQueryData(query) != 0) return;
        uint size = 0;
        PdhGetFormattedCounterArray(counter, 0x200, ref size, out _, 0);
        if (size is 0 or > 16777216) return;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, 0x200, ref size, out uint count, buffer) != 0) return;
            Dictionary<string, double> engines = [];
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<Entry>(buffer + i * Marshal.SizeOf<Entry>());
                if (item.Status > 1 || !double.IsFinite(item.Value)) continue;
                string name = Marshal.PtrToStringUni(item.Name) ?? "";
                var key = name[Math.Max(0, name.IndexOf("luid_", StringComparison.Ordinal))..];
                engines[key] = engines.GetValueOrDefault(key) + item.Value;
            }
            if (engines.Count > 0) Gpu = Math.Clamp(engines.Values.Max() / 100, 0, 1);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    public void Dispose() { if (query != 0) PdhCloseQuery(query); query = counter = 0; lastTotal = 0; Cpu = Gpu = -1; }
}
