using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DynamicNotch;

// Some unpackaged processes can read Notification Center, but cannot register
// NotificationChanged. Use a change in sender activity only as a wake-up hint.
// No registry values are read. Only UserNotificationListener supplies notices.
internal sealed class NotificationSignal : IDisposable
{
    const string Settings = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    const uint Changes = 0x10000000 | 1 | 4; // THREAD_AGNOSTIC | NAME | LAST_SET
    readonly RegistryKey key;
    readonly AutoResetEvent signal = new(false);
    readonly Action wake;
    RegisteredWaitHandle? wait;
    bool disposed;
    internal bool Armed { get; private set; }

    [DllImport("advapi32.dll")]
    static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool subtree,
        uint filter, SafeWaitHandle signal, bool asynchronous);

    NotificationSignal(RegistryKey key, Action wake) { this.key = key; this.wake = wake; }

    internal static NotificationSignal? Start(Action wake, string path = Settings)
    {
        NotificationSignal? instance = null;
        try
        {
            var key = Registry.CurrentUser.OpenSubKey(path, false);
            if (key == null) return null;
            instance = new(key, wake);
            if (instance.Arm())
            {
                instance.wait = ThreadPool.RegisterWaitForSingleObject(instance.signal,
                    (_, _) => Post(instance.Changed), null, Timeout.Infinite, false);
                return instance;
            }
        }
        catch (Exception e) { Issue(e); }
        instance?.Dispose();
        return null;
    }

    bool Arm() => Armed = RegNotifyChangeKeyValue(key.Handle, true, Changes, signal.SafeWaitHandle, true) == 0;
    void Changed()
    {
        if (disposed) return;
        if (!Arm()) Dispose();
        wake();
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Armed = false;
        wait?.Unregister(null);
        key.Dispose();
        signal.Dispose();
    }
}
