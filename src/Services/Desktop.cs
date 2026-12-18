using System.Management;
using System.Windows.Interop;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Microsoft.Win32;

namespace DynamicNotch;

internal static class Native
{
    [DllImport("user32")] static extern int GetWindowLong(nint h, int index);
    [DllImport("user32")] static extern int SetWindowLong(nint h, int index, int value);
    [DllImport("user32")] public static extern bool SetWindowPos(nint h, nint order, int x, int y, int w, int height, uint flags);
    [DllImport("user32")] public static extern bool GetCursorPos(out POINT point);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32")] static extern bool GetWindowRect(nint h, out RECT rect);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(nint h, System.Text.StringBuilder buf, int count);
    [DllImport("user32")] static extern bool IsIconic(nint h);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint h, int attr, out RECT rect, int size);
    [DllImport("shcore")] static extern int GetDpiForMonitor(nint h, int kind, out uint dx, out uint dy);
    [DllImport("user32")] static extern nint MonitorFromPoint(POINT pt, uint fallback);
    [StructLayout(LayoutKind.Sequential)] internal struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    public static double Scale(Forms.Screen screen)
    {
        var b = screen.Bounds;
        return GetDpiForMonitor(MonitorFromPoint(new() { X = b.X + 1, Y = b.Y + 1 }, 2), 0, out uint dpi, out _) == 0 ? dpi / 96d : 1;
    }
    public static void Overlay(nint h) => SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x80);
    public static nint Foreground => GetForegroundWindow();
    public static bool Covers(Forms.Screen screen)
    {
        nint h = GetForegroundWindow();
        if (h == 0 || IsIconic(h)) return false;
        GetWindowThreadProcessId(h, out uint pid);
        if (pid == Environment.ProcessId) return false;
        var name = new System.Text.StringBuilder(100);
        GetClassName(h, name, 100);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        if (DwmGetWindowAttribute(h, 9, out var r, 16) != 0 && !GetWindowRect(h, out r)) return false;
        var b = screen.Bounds;
        return r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
    }
}

internal sealed class Desktop : IDisposable
{
    [DllImport("user32")] static extern bool RegisterHotKey(nint h, int id, uint mod, uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(nint h, int id);
    [DllImport("user32")] static extern nint RegisterPowerSettingNotification(nint h, ref Guid setting, uint flags);
    [DllImport("user32")] static extern bool UnregisterPowerSettingNotification(nint handle);
    [DllImport("user32")] static extern nint RegisterDeviceNotification(nint h, ref DeviceFilter filter, uint flags);
    [DllImport("user32")] static extern bool UnregisterDeviceNotification(nint handle);
    [StructLayout(LayoutKind.Sequential)] struct DeviceFilter { public int size, kind, reserved; public Guid device; public short name; }
    [DllImport("user32")] static extern short GetKeyState(int key);
    [StructLayout(LayoutKind.Sequential)] struct Raw { public ushort page, usage; public uint flags; public nint handle; }
    [DllImport("user32")] static extern bool RegisterRawInputDevices(Raw[] devices, int count, int size);
    [DllImport("user32")] static extern uint GetRawInputData(nint raw, uint type, nint data, ref uint size, uint header);
    delegate void WinEvent(nint hook, uint ev, nint hwnd, int obj, int child, uint tid, uint time);
    [DllImport("user32")] static extern nint SetWinEventHook(uint low, uint high, nint dll, WinEvent callback, uint pid, uint tid, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(nint hook);
    readonly WinEvent callback;
    readonly HwndSource source;
    readonly nint foreground, location;
    nint usb, battery, ac;
    readonly Timer delay;
    ManagementEventWatcher? watcher;
    DeviceWatcher? bluetooth, le;
    readonly HashSet<DeviceWatcher> ready = [];
    readonly Preferences p;
    public Action<Notice>? Notify;
    public Action? Focus, Displays, Resume;
    public Action<int>? Hotkey;
    bool caps, disposed, monitoring;
    int lastBattery = -1, lastAc = -1;
    long lastUsb;
    readonly nint buffer = Marshal.AllocHGlobal(64);
    static readonly Guid BatterySetting = new("A7AD8041-B45A-4CAE-87A3-EECBB468A9E1");
    static readonly Guid AcSetting = new("5D3E9A59-E9D5-4B00-A6BD-FF34FF516548");
    public Desktop(Preferences prefs)
    {
        p = prefs;
        source = new HwndSource(new HwndSourceParameters("Dynamic Notch • events") { WindowStyle = 0, Width = 0, Height = 0, ParentWindow = new nint(-3) });
        source.AddHook(Hook);
        delay = Pulse(110, () => Focus?.Invoke(), true);
        callback = (_, ev, h, obj, child, tid, time) =>
        {
            if (disposed || !p.HideFull || ev == 0x800B && (obj != 0 || child != 0 || h != Native.Foreground)) return;
            if (!delay.IsEnabled) delay.Start();
        };
        foreground = SetWinEventHook(3, 3, 0, callback, 0, 0, 0);
        location = SetWinEventHook(0x800B, 0x800B, 0, callback, 0, 0, 2);
        SystemEvents.DisplaySettingsChanged += Display;
        SystemEvents.PowerModeChanged += Power;
        MonitorEvents();
    }
    void Display(object? sender, EventArgs args) => Post(() => Displays?.Invoke());
    void Power(object sender, PowerModeChangedEventArgs args) { if (args.Mode == PowerModes.Resume) Post(() => { Displays?.Invoke(); Resume?.Invoke(); }); }
    public void MonitorEvents()
    {
        if (p.SystemEvents == monitoring) return;
        if (monitoring) { StopEvents(); return; }
        monitoring = true;
        var filter = new DeviceFilter { size = Marshal.SizeOf<DeviceFilter>(), kind = 5, device = new("A5DCBF10-6530-11D2-901F-00C04FB951ED") };
        usb = RegisterDeviceNotification(source.Handle, ref filter, 0);
        Guid bat = BatterySetting, plug = AcSetting;
        battery = RegisterPowerSettingNotification(source.Handle, ref bat, 0);
        ac = RegisterPowerSettingNotification(source.Handle, ref plug, 0);
        caps = (GetKeyState(20) & 1) != 0;
        RegisterRawInputDevices([new() { page = 1, usage = 6, flags = 0x100, handle = source.Handle }], 1, Marshal.SizeOf<Raw>());
        Safely(() => bluetooth = Watch(BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected)));
        Safely(() => le = Watch(BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected)));
        _ = Task.Run(() =>
        {
            var w = new ManagementEventWatcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessEvent");
            try
            {
                w.EventArrived += Brightness;
                w.Start();
                Post(() => { if (disposed || !monitoring || watcher != null) { w.Stop(); w.Dispose(); } else watcher = w; });
            }
            catch (ManagementException) { w.Dispose(); }
            catch (Exception e) { w.Dispose(); Issue(e); }
        });
    }
    void Brightness(object sender, EventArrivedEventArgs args)
    {
        var percent = Convert.ToInt32(args.NewEvent["Brightness"]);
        Post(() => Notify?.Invoke(new("sun", T("Яркость", "Brightness"), "", percent / 100d)));
    }
    DeviceWatcher Watch(string selector)
    {
        var d = DeviceInformation.CreateWatcher(selector);
        d.Added += Added;
        d.EnumerationCompleted += Complete;
        d.Start();
        return d;
    }
    void Complete(DeviceWatcher sender, object args) => Post(() => { if (sender == bluetooth || sender == le) ready.Add(sender); });
    void Added(DeviceWatcher sender, DeviceInformation info) => Post(() =>
    {
        if (ready.Contains(sender)) Notify?.Invoke(new("bluetooth", "Bluetooth", info.Name));
    });
    nint Hook(nint h, int msg, nint wp, nint lp, ref bool handled)
    {
        if (disposed) return 0;
        switch (msg)
        {
            case 0x312: Hotkey?.Invoke((int)wp); break;
            case 0x219 when wp == 0x8000 && lp != 0 && Marshal.ReadInt32(lp, 4) == 5:
                if (Environment.TickCount64 - lastUsb > 800) Notify?.Invoke(new("usb", T("USB подключено", "USB connected")));
                lastUsb = Environment.TickCount64; break;
            case 0x218 when wp == 0x8013 && lp != 0 && Marshal.ReadInt32(lp, 16) >= 4:
                Guid key = Marshal.PtrToStructure<Guid>(lp);
                int n = Marshal.ReadInt32(lp, 20);
                if (key == BatterySetting && n is >= 0 and <= 100)
                {
                    if (lastBattery >= 0 && lastBattery != n) Notify?.Invoke(new("battery", T("Заряд", "Battery"), "", n * .01));
                    lastBattery = n;
                }
                if (key == AcSetting)
                {
                    if (lastAc >= 0 && lastAc != n) Notify?.Invoke(new(n == 0 ? "bolt" : "battery", n == 0 ? T("Питание от сети", "Power connected") : T("Питание от батареи", "On battery")));
                    lastAc = n;
                }
                break;
            case 0xff:
                // Read only the Caps Lock break event. No keyboard data is retained.
                uint size = 64;
                if (GetRawInputData(lp, 0x10000003, buffer, ref size, 24) == 40 && Marshal.ReadInt16(buffer, 30) == 20 &&
                   (Marshal.ReadInt16(buffer, 26) & 1) != 0)
                {
                    bool next = (GetKeyState(20) & 1) != 0;
                    if (next != caps) Notify?.Invoke(new("caps", "Caps Lock", next ? T("Включён", "On") : T("Выключен", "Off")));
                    caps = next;
                }
                Marshal.WriteInt64(buffer, 24, 0);
                Marshal.WriteInt64(buffer, 32, 0);
                break;
        }
        return 0;
    }
    public string Keys()
    {
        for (int i = 1; i <= 3; i++) UnregisterHotKey(source.Handle, i);
        List<string> errors = [];
        int id = 0;
        foreach (var combo in new[] { p.ExpandKey, p.PinKey, p.SettingsKey })
        {
            id++;
            if (string.IsNullOrWhiteSpace(combo)) continue;
            try
            {
                var g = (KeyGesture)new KeyGestureConverter().ConvertFromInvariantString(combo)!;
                if (g.Modifiers == ModifierKeys.None || !RegisterHotKey(source.Handle, id, (uint)g.Modifiers | 0x4000, (uint)KeyInterop.VirtualKeyFromKey(g.Key))) errors.Add(combo);
            }
            catch { errors.Add(combo); }
        }
        return errors.Count == 0 ? "" : T("Занято или неверно — ", "Unavailable or invalid — ") + string.Join(", ", errors);
    }
    void StopEvents()
    {
        monitoring = false;
        if (usb != 0) UnregisterDeviceNotification(usb);
        if (battery != 0) UnregisterPowerSettingNotification(battery);
        if (ac != 0) UnregisterPowerSettingNotification(ac);
        RegisterRawInputDevices([new() { page = 1, usage = 6, flags = 1 }], 1, Marshal.SizeOf<Raw>());
        ready.Clear();
        foreach (var d in new[] { bluetooth, le }) if (d != null) Safely(() => { d.Added -= Added; d.EnumerationCompleted -= Complete; d.Stop(); });
        bluetooth = le = null;
        if (watcher != null) { var w = watcher; watcher = null; w.EventArrived -= Brightness; _ = Task.Run(() => Safely(() => { w.Stop(); w.Dispose(); })); }
        lastBattery = lastAc = -1;
    }
    public void Dispose()
    {
        disposed = true;
        if (monitoring) StopEvents();
        delay.Stop();
        SystemEvents.DisplaySettingsChanged -= Display;
        SystemEvents.PowerModeChanged -= Power;
        UnhookWinEvent(foreground); UnhookWinEvent(location);
        for (int i = 1; i <= 3; i++) UnregisterHotKey(source.Handle, i);
        source.RemoveHook(Hook); source.Dispose();
        Marshal.FreeHGlobal(buffer);
    }
}
