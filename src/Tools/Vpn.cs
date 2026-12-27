using System.ComponentModel;

namespace DynamicNotch;

internal enum VpnState { Unavailable, Offline, Connecting, Connected, Disconnecting, Error }
internal record VpnSnapshot(string[] Profiles, string? Active, long? Start, bool Connecting);

// Windows RAS. All native structures in ras.h use four-byte packing, including x64.
internal static class WindowsVpn
{
    const string Lib = "rasapi32.dll";
    [StructLayout(LayoutKind.Sequential, Pack=4, CharSet=CharSet.Unicode)]
    struct Entry
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=257)] public string Name;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=261)] public string Phonebook;
    }
    [StructLayout(LayoutKind.Sequential, Pack=4, CharSet=CharSet.Unicode)]
    struct Connection
    {
        public int Size;
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=257)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=17)] public string Type;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=129)] public string Device;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] public string Phonebook;
        public int Sub;
        public Guid Id;
        public int Flags;
        public long Luid;
        public Guid Correlation;
    }
    [DllImport(Lib)] static extern int RasEnumConnectionsW(nint data, ref int bytes, out int count);
    [DllImport(Lib)] static extern int RasEnumEntriesW(nint reserved, nint phonebook, nint entries, ref int bytes, out int count);
    [DllImport(Lib,CharSet=CharSet.Unicode, ExactSpelling=true)] static extern int RasGetEntryPropertiesW(string? book,string name,nint entry,ref int length,nint config,nint size);
    [DllImport(Lib)] static extern int RasGetConnectStatusW(nint handle, [In,Out] uint[] status);
    [DllImport(Lib)] static extern int RasGetConnectionStatistics(nint handle, [In,Out] uint[] stats);
    [DllImport(Lib)] internal static extern int RasConnectionNotificationW(nint connection, Microsoft.Win32.SafeHandles.SafeWaitHandle handle, uint flags);

    static TItem[] Fetch<TItem>() where TItem:struct
    {
        int size = Marshal.SizeOf<TItem>(), bytes = size;
        for (int attempt=0;attempt<3;attempt++)
        {
            if (bytes < size || bytes > 16*1024*1024) throw new InvalidDataException();
            var ptr = Marshal.AllocHGlobal(bytes);
            try
            {
                Marshal.WriteInt32(ptr,size);
                int capacity = bytes / size;
                int status = typeof(TItem) == typeof(Entry) ? RasEnumEntriesW(0,0,ptr,ref bytes,out int count)
                    : RasEnumConnectionsW(ptr,ref bytes,out count);
                if (status == 603) continue;
                if (status != 0) throw new Win32Exception(status);
                if (count > capacity) throw new InvalidDataException();
                return Enumerable.Range(0,count).Select(i=>Marshal.PtrToStructure<TItem>(ptr + i*size)).ToArray();
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        throw new IOException();
    }
    // RASENTRYW may be followed by extra phone numbers. Use the fixed structure
    // size returned for the default entry, not the length of a variable record.
    static readonly Lazy<int> HeaderSize = new(() =>
    {
        int length = 0;
        var rc = RasGetEntryPropertiesW(null,"",0,ref length,0,0);
        return rc is 0 or 603 ? length : 0;
    });
    // Query only the device type in RASENTRYW. Never query RAS credentials.
    internal static string DeviceType(string? book, string name)
    {
        const int offset = 16 + 2 * (11 + 129) + 4 + 5 * 4 + 3 * 4 + 3 * 260 * 2;
        int required=0;
        var rc = RasGetEntryPropertiesW(book,name,0,ref required,0,0);
        if (rc is not (0 or 603) || required < offset + 34 || required > 1048576) return "";
        var buffer = Marshal.AllocHGlobal(required);
        try
        {
            var size=HeaderSize.Value;
            Marshal.WriteInt32(buffer,size>0 && size<=required ? size : required);
            if (RasGetEntryPropertiesW(book,name,buffer,ref required,0,0) != 0) return "";
            return Marshal.PtrToStringUni(buffer+offset,17).TrimEnd('\0');
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    internal static VpnSnapshot Read(string preferred)
    {
        var entries = Fetch<Entry>().Where(e => string.Equals(DeviceType(string.IsNullOrEmpty(e.Phonebook) ? null : e.Phonebook,e.Name),
            "vpn",StringComparison.OrdinalIgnoreCase)).Select(e=>e.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        bool busy = false;
        foreach (var c in Fetch<Connection>().Where(c=>c.Type.Equals("vpn",StringComparison.OrdinalIgnoreCase)).OrderByDescending(c=>c.Name==preferred))
        {
            uint[] state = new uint[152]; state[0] = 608;
            if (RasGetConnectStatusW(c.Handle,state) != 0 || state[2] != 0) continue;
            if (state[1] != 0x2000) { busy |= state[1] < 0x2000; continue; }
            uint[] stats = new uint[15]; stats[0]=60;
            long? start = RasGetConnectionStatistics(c.Handle,stats)==0 ? Environment.TickCount64 - stats[14] : null;
            return new(entries,c.Name,start,false);
        }
        return new(entries,null,null,busy);
    }
    internal static async Task<int> Switch(string profile, bool disconnect)
    {
        if (string.IsNullOrWhiteSpace(profile) || profile[0] is '/' or '-' || profile.Any(char.IsControl)) throw new InvalidDataException();
        var current = await Task.Run(()=>Read(profile));
        if (disconnect ? current.Active != profile : current.Active != null || !current.Profiles.Contains(profile))
            throw new InvalidOperationException();
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"rasdial.exe"))
        {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true
        };
        start.ArgumentList.Add(profile);
        if (disconnect) start.ArgumentList.Add("/disconnect");
        using var child = Process.Start(start) ?? throw new IOException();
        var output = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(75));
        await Task.WhenAll(output,errors);
        return child.ExitCode;
    }
}

internal sealed class VpnService(Preferences p, Func<bool, bool>? launchHapp = null, IncyClient? incy = null) : IDisposable
{
    readonly Func<bool, bool> startHapp = launchHapp ?? HappClient.Launch;
    internal IncyClient Incy { get; } = incy ?? new();
    internal string Client => p.VpnClient == "Auto" ? HappClient.Installed ? "Happ" : Incy.Available ? "INCY" : "Windows" : p.VpnClient;
    internal string[] Clients => HappClient.Installed || p.VpnClient=="Happ" ? ["Windows","Happ","INCY"] : ["Windows","INCY"];
    internal VpnState State { get; private set; } = VpnState.Unavailable;
    internal string[] Profiles { get; private set; } = [];
    internal string Active { get; private set; } = "";
    internal string Profile => Active != "" ? Active : Profiles.Contains(p.VpnProfile) ? p.VpnProfile : Profiles.FirstOrDefault() ?? "";
    internal long? Started { get; private set; }
    internal string Duration => Started is long start ? Time((Environment.TickCount64-start)/1000d) : "";
    internal string Status => State switch
    {
        VpnState.Connected => T("Подключено","Connected"), VpnState.Offline => T("VPN выключен","VPN off"),
        VpnState.Connecting => T("Подключение…","Connecting…"), VpnState.Disconnecting => T("Отключение…","Disconnecting…"),
        VpnState.Error => T("Ошибка VPN","VPN error") + (error == 0 ? "" : $" · {error}"),
        _ when Client=="INCY" => Incy.Available ? T("Статус подключения в INCY","Check status in INCY")
            : T("INCY не найден","INCY not detected"),
        _ when Client=="Windows" => T("Нет профиля Windows","No Windows profile"),
        _ when !HappClient.Installed => T("Приложение не найдено","App not found"),
        _ => T("Статус подключения в Happ","Check status in Happ")
    };
    internal bool Busy => switching || State is VpnState.Connecting or VpnState.Disconnecting;
    internal bool CanSwitch => p.Vpn && Client=="Windows" && !Busy && Profile!="";
    internal event Action? Changed;
    internal event Action<Notice>? Notify;
    AutoResetEvent? signal;
    RegisteredWaitHandle? watch;
    int generation, error;
    bool switching, loaded, disposed;
    string mode = "";
    internal void Configure(bool discover=false)
    {
        if (p.Vpn && (discover || mode=="")) Incy.Refresh();
        var next = p.Vpn ? Client : "";
        if (mode == next || disposed) return;
        Stop(); mode = next;
        if (mode != "Windows") { Changed?.Invoke(); return; }
        try
        {
            signal = new AutoResetEvent(false);
            if (WindowsVpn.RasConnectionNotificationW(-1,signal.SafeWaitHandle,3)==0)
                watch = ThreadPool.RegisterWaitForSingleObject(signal,(_,_)=>Post(()=>_ = Refresh()),null,-1,false);
        }
        catch { }
        if (watch==null) System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged+=AddressChanged;
        _ = Refresh();
    }
    void AddressChanged(object? sender,EventArgs args) => Post(()=>_ = Refresh());
    internal async Task Refresh(int failure = 0)
    {
        if (disposed || mode!="Windows" || switching) return;
        int request = ++generation;
        var previous = Active;
        var selected = p.VpnProfile;
        try
        {
            var status = await Task.Run(()=>WindowsVpn.Read(selected));
            if (request!=generation) return;
            Profiles=status.Profiles; Active=status.Active ?? ""; Started=status.Start;
            error=failure;
            State = failure != 0 ? VpnState.Error : Active!="" ? VpnState.Connected : status.Connecting ? VpnState.Connecting
                : Profiles.Length>0 ? VpnState.Offline : VpnState.Unavailable;
        }
        catch { if (request!=generation) return; State=VpnState.Error; error=0; Started=null; Active=""; }
        Changed?.Invoke();
        if (loaded && p.VpnAlerts && (previous!=Active || failure!=0))
            Notify?.Invoke(new("shield", Status, p.Private ? "" : Active != "" ? Active : previous));
        loaded=true;
    }
    internal async Task Toggle()
    {
        if (!CanSwitch) return;
        var profile = Profile;
        bool disconnect = Active!="";
        switching=true; var request=++generation;
        State=disconnect ? VpnState.Disconnecting : VpnState.Connecting; Changed?.Invoke();
        int rc;
        try { rc=await WindowsVpn.Switch(profile,disconnect); }
        catch (TimeoutException) { rc=1460; }
        catch { rc=1; }
        if (request != generation) return;
        switching=false; await Refresh(rc);
    }
    internal Task<bool> RequestHappConnection() => RequestClient("Happ",()=>startHapp(true));
    internal Task<bool> RequestIncy(bool connect) => RequestClient("INCY",
        ()=>Incy.Launch(connect ? IncyAction.Connect : IncyAction.Disconnect));
    async Task<bool> RequestClient(string client, Func<bool> dispatch)
    {
        if (disposed || !p.Vpn || mode!=client || Client!=client || switching) return false;
        // Launching a handler gives no confirmation that a tunnel is active.
        // Keep State unavailable and leave the RAS toggle and indicators alone.
        switching=true;
        int request=++generation;
        try { return await Task.Run(dispatch); }
        catch { return false; }
        finally { if (request==generation) switching=false; }
    }
    internal bool Open()
    {
        try
        {
            if (Client=="Happ") return startHapp(false);
            if (Client=="INCY") return Incy.Launch(IncyAction.Open);
            using var process = Process.Start(new ProcessStartInfo("ms-settings:network-vpn") { UseShellExecute=true });
            return true;
        }
        catch { return false; }
    }
    void Stop()
    {
        if (mode=="Windows" && watch==null) System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged-=AddressChanged;
        generation++; watch?.Unregister(null); watch=null;
        signal?.Dispose(); signal=null; loaded=switching=false;
        Profiles=[]; Active=""; Started=null; State=VpnState.Unavailable;
    }
    public void Dispose() { disposed=true; Stop(); }
}
