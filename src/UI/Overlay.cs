using System.Windows.Interop;

namespace DynamicNotch;

internal sealed class Overlay : Window
{
    internal readonly Forms.Screen Screen;
    internal readonly IslandView Panel;
    readonly nint hwnd;
    readonly App owner;
    readonly Grid layout = new();
    Grid? layer;
    internal ToolPanel? Tool { get; private set; }
    internal ClipPanel? Board { get; private set; }
    PasteTarget target;
    internal bool DialogOpen;
    public Overlay(App app, Forms.Screen screen)
    {
        owner = app; Screen = screen;
        Title = "Dynamic Notch";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true; Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false; Focusable = false; ShowInTaskbar = false; Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        double scale = Native.Scale(screen);
        var b = screen.Bounds;
        Width = Math.Min(568, b.Width / scale); Height = Math.Min(608, b.Height / scale);
        Left = (b.X + b.Width * .5) / scale - Width * .5; Top = b.Top / scale;
        Content = layout;
        Panel = new IslandView(app);
        layout.Children.Add(Panel);
        Deactivated += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (!IsActive && !DialogOpen && Panel.BoardOpen && Board?.MenuOpen != true && Tool?.MenuOpen != true) CloseBoard(false);
        }, DispatcherPriority.Background);
        hwnd = new WindowInteropHelper(this).EnsureHandle();
        Native.Overlay(hwnd);
        HwndSource.FromHwnd(hwnd)?.AddHook(Messages);
        Place();
        Closed += (_, _) => { CloseBoard(false, true); Panel.Stop(); };
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(Place);
    }
    internal void OpenBoard(bool activate = true)
    {
        if (Panel.BoardOpen) return;
        target = activate ? PasteTarget.Remember() : default;
        double maxH = Screen.WorkingArea.Height / Native.Scale(Screen) - owner.P.Offset - 22;
        var size = new Size(Math.Min(504, Width - 26), Math.Clamp(maxH, 240, 454));
        Panel.BoardSize = size;
        var board = Board = new ClipPanel(owner, this) { Width = size.Width, Height = size.Height,
            VerticalAlignment = VerticalAlignment.Top, Margin = new(0, owner.P.Offset, 0, 0) };
        Mount(board,activate);
    }
    internal void OpenTool(ToolKind kind, string text = "", bool run = false, byte[]? image = null, bool activate = true)
    {
        if (Panel.BoardOpen) CloseBoard(false,true);
        target = activate ? PasteTarget.Remember() : default;
        var tool = Tool = new ToolPanel(owner,this,kind)
        {
            VerticalAlignment=VerticalAlignment.Top, Margin=new(0,owner.P.Offset,0,0)
        };
        ResizeTool(kind == ToolKind.Vpn ? 388 : 472,kind switch { ToolKind.Translator=>348,ToolKind.Vpn=>222,_=>268 });
        Mount(tool,activate);
        tool.Start(text,run,image);
    }
    internal void ResizeTool(double width, double height)
    {
        if (Tool == null) return;
        Tool.Width = Math.Min(width,Width-28);
        Tool.Height = Math.Min(height,Math.Max(216,Screen.WorkingArea.Height / Native.Scale(Screen) - owner.P.Offset - 22));
        Panel.BoardSize = new(Tool.Width, Tool.Height);
        if (Panel.BoardOpen) owner.Refresh();
    }
    void Mount(FrameworkElement board, bool activate)
    {
        layer = new Grid { Background = Brushes.Transparent };
        layer.Children.Add(board);
        layout.Children.Add(layer);
        Panel.BoardClip -= ClipLayer;
        Panel.BoardClip += ClipLayer;
        Panel.BoardOpen = true;
        owner.Refresh();
        if (activate)
        {
            Native.ActivatePanel(hwnd); Focusable = true; Activate();
            Dispatcher.InvokeAsync(() => { Board?.FocusSearch(); Tool?.FocusInput(); }, DispatcherPriority.Input);
        }
    }
    void ClipLayer(Geometry clip) { if (layer != null) layer.Clip = clip; }
    internal void CloseBoard(bool restore = true, bool instant = false)
    {
        if (!Panel.BoardOpen || layer == null) return;
        var exiting = layer;
        Board?.Detach(); Tool?.Detach();
        Board = null; Tool = null; Panel.BoardOpen = false;
        exiting.IsHitTestVisible = false;
        Focusable = false;
        if (IsLoaded) Native.Overlay(hwnd);
        if (restore && Native.Foreground == hwnd) target.Restore();
        void Remove()
        {
            layout.Children.Remove(exiting);
            if (exiting == layer) { Panel.BoardClip -= ClipLayer; layer = null; }
        }
        if (instant || !owner.P.Motion) Remove();
        else
        {
            var animation = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(205 / owner.P.Speed));
            animation.Completed += (_, _) => Remove();
            exiting.BeginAnimation(OpacityProperty, animation);
        }
        if (!instant) { Panel.ResumePointer(); owner.Refresh(); }
    }
    internal async Task Paste(uint sequence)
    {
        var before = target;
        bool active = Native.Foreground == hwnd;
        CloseBoard(false);
        if (!active || !await before.Paste(sequence))
        {
            if (owner.Banners.Active?.Toast == true) return;
            var unchanged = WinClipboard.GetClipboardSequenceNumber() == sequence;
            owner.Banners.Push(new("file", unchanged ? T("Скопировано. Вставьте вручную", "Copied. Paste manually")
                : T("Буфер изменился", "Clipboard changed")));
        }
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
            else { CloseBoard(false, true); Hide(); Panel.Stop(); }
        }
        else if (show && fullscreen)
        {
            // Restore Z order without toggling visibility or taking keyboard focus.
            Native.RaiseOverlay(hwnd);
        }
    }
    nint Messages(nint h, int msg, nint wp, nint lp, ref bool handled)
    {
        if (msg == 0x21 && !Panel.BoardOpen) { handled = true; return 3; }
        if (msg == 0x84)
        {
            var local = Panel.PointFromScreen(new Point((short)(long)lp, (short)((long)lp >> 16)));
            if (!Panel.Inside(local)) { handled = true; return -1; }
        }
        return 0;
    }
}

