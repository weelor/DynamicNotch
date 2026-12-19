using System.Windows.Interop;

namespace DynamicNotch;

internal sealed class Overlay : Window
{
    internal readonly Forms.Screen Screen;
    internal readonly IslandView Panel;
    readonly nint hwnd;
    public Overlay(App app, Forms.Screen screen)
    {
        Screen = screen;
        Title = "Dynamic Notch";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true; Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false; Focusable = false; ShowInTaskbar = false; Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        double scale = Native.Scale(screen);
        var b = screen.Bounds;
        Width = Math.Min(536, b.Width / scale); Height = 428;
        Left = (b.X + b.Width * .5) / scale - Width * .5; Top = b.Top / scale;
        Content = Panel = new IslandView(app);
        hwnd = new WindowInteropHelper(this).EnsureHandle();
        Native.Overlay(hwnd);
        HwndSource.FromHwnd(hwnd)?.AddHook(Messages);
        Place();
        Closed += (_, _) => Panel.Stop();
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(Place);
    }
    void Place()
    {
        double scale = Native.Scale(Screen);
        var b = Screen.Bounds; int w = (int)Math.Round(Width * scale);
        Native.SetWindowPos(hwnd, -1, b.Left + (b.Width - w) / 2, b.Top, w, (int)Math.Round(Height * scale), 0x10);
    }
    internal void UpdateVisibility(bool enabled, bool fullscreen, bool hideFullscreen)
    {
        bool show = enabled && !(fullscreen && hideFullscreen);
        if (IsVisible != show)
        {
            if (show) { Show(); Place(); Panel.Refresh(); }
            else { Hide(); Panel.Stop(); }
        }
        else if (show && fullscreen)
        {
            // Restore Z order without toggling visibility or taking keyboard focus.
            Native.RaiseOverlay(hwnd);
        }
    }
    nint Messages(nint h, int msg, nint wp, nint lp, ref bool handled)
    {
        if (msg == 0x21) { handled = true; return 3; }
        if (msg == 0x84)
        {
            var local = Panel.PointFromScreen(new Point((short)(long)lp, (short)((long)lp >> 16)));
            if (!Panel.Inside(local)) { handled = true; return -1; }
        }
        return 0;
    }
}

