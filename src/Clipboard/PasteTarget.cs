namespace DynamicNotch;

internal readonly record struct PasteTarget(nint Window, uint Pid, nint Control)
{
    [StructLayout(LayoutKind.Sequential)]
    struct GuiInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, Menu, Move, Caret;
        public int L, T, R, B;
    }
    // INPUT is 40 bytes on the project's x64 target.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct KeyInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(12)] public uint Flags;
    }
    [DllImport("user32")] static extern bool GetGUIThreadInfo(uint thread, ref GuiInfo info);
    [DllImport("user32")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] static extern uint SendInput(uint count, KeyInput[] keys, int size);
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(nint hwnd, System.Text.StringBuilder name, int size);
    static string Class(nint h)
    {
        var name = new System.Text.StringBuilder(128); GetClassName(h, name, 128); return name.ToString();
    }
    internal static PasteTarget Remember()
    {
        var h = Native.Foreground;
        uint thread = WinClipboard.GetWindowThreadProcessId(h, out uint pid);
        if (thread == 0 || pid == Environment.ProcessId || Class(h) is "Progman" or "WorkerW" or "Shell_TrayWnd"
            or "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS") return default;
        var gui = new GuiInfo { Size = Marshal.SizeOf<GuiInfo>() };
        return GetGUIThreadInfo(thread, ref gui) && gui.Active == h && gui.Focus != 0 ? new(h, pid, gui.Focus) : default;
    }
    public bool Restore()
    {
        if (Window == 0 || WinClipboard.GetWindowThreadProcessId(Window, out uint pid) == 0 || Pid != pid) return false;
        return Native.Foreground == Window || SetForegroundWindow(Window);
    }
    internal bool CopySelection()
    {
        if (Window == 0 || Remember() != this || new[] {16,17,18,91,92,84}.Any(k => GetAsyncKeyState(k) < 0)) return false;
        KeyInput Key(ushort key, bool up = false) => new() { Type = 1, Key = key, Flags = up ? 2u : 0 };
        return SendInput(4,[Key(17),Key(67),Key(67,true),Key(17,true)],Marshal.SizeOf<KeyInput>()) == 4;
    }
    internal async Task<bool> Paste(uint sequence)
    {
        if (!Restore()) return false;
        for (int i = 0; i < 16; i++)
        {
            await Task.Delay(20);
            if (Native.Foreground != Window || WinClipboard.GetClipboardSequenceNumber() != sequence) return false;
            if (Remember() != this || new[] {16,17,18,91,92,13}.Any(k => GetAsyncKeyState(k) < 0)) continue;
            const ushort ctrl = 17, v = 86;
            KeyInput Key(ushort key, bool up = false) => new() { Type = 1, Key = key, Flags = up ? 2u : 0 };
            KeyInput[] keys = [Key(ctrl), Key(v), Key(v, true), Key(ctrl,true)];
            return SendInput(4, keys, Marshal.SizeOf<KeyInput>()) == 4;
        }
        return false;
    }
}
