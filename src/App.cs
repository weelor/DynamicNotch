using System.Windows.Controls.Primitives;
using Windows.ApplicationModel;
using Microsoft.Win32;

namespace DynamicNotch;

internal sealed partial class App : Application
{
    internal Preferences P = Preferences.Load();
    internal Chrono Timekeeper = new();
    internal Player Music = new();
    internal FavoriteSongs Favorites = new();
    internal Sound Audio = null!;
    internal ClipboardHub Clips = null!;
    internal Desktop Desk = null!;
    internal Performance Metrics = new();
    internal Notices Feed = null!;
    internal BannerQueue Banners = null!;
    internal List<string> Shelf = [];
    internal List<Overlay> Screens = [];
    internal string KeyError = "";
    internal Settings? Options;
    internal bool Sleeping;
    readonly Timer clock, save, rebuild, stats;
    readonly SemaphoreSlim sampling = new(1, 1);
    Forms.NotifyIcon? tray;
    System.Drawing.Icon? icon;
    bool closed, locked;
    (bool preview, bool text, bool hide) shownCopyMode;
    DateTime last;
    ContextMenu? menu;
    internal App()
    {
        English = P.EnglishUI;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        clock = Pulse(1000, Tick);
        save = Pulse(320, Save, true);
        rebuild = Pulse(400, CreateOverlays, true);
        stats = Pulse(1000, Sample);
        DispatcherUnhandledException += (_, a) =>
        {
            Issue(a.Exception);
            if (a.Exception is not (OutOfMemoryException or StackOverflowException)) a.Handled = true;
        };
    }
    [STAThread]
    public static void Main(string[] args)
    {
        using var guard = new Mutex(true, @"Local\DynamicNotch.Instance.01", out bool owner);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DynamicNotch.Options.01");
        if (!owner) { if (!args.Contains("--startup")) show.Set(); return; }
        try
        {
            var app = new App();
            var registered = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => Post(app.Settings), null, -1, false);
            app.Run();
            registered.Unregister(null);
        }
        catch (Exception e) { Issue(e); MessageBox.Show(e.Message, "Dynamic Notch", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/DynamicNotch;component/UI/Theme.xaml", UriKind.Relative) });
        Timekeeper.Minutes = P.Minutes;
        Audio = new(); Feed = new(P); Banners = new(P);
        Desk = new(P) { Focus = FocusChanged, Displays = rebuild.Restart, Resume = Audio.Reconnect, Notify = SystemNotice, Hotkey = Key };
        Clips = new(P, Desk.Source);
        Vpn = new(P);
        Vpn.Changed += Refresh;
        Vpn.Notify += n =>
        {
            if (!locked && Screens.Any(w=>w.IsVisible) && Banners.Active?.Toast != true) Banners.Push(n);
        };
        Vpn.Configure();
        Clips.Copied += n =>
        {
            if (locked || !Screens.Any(w => w.IsVisible && !w.Panel.BoardOpen)) return;
            shownCopyMode = (P.ClipPreview, P.ClipTextPreview, P.Private);
            Banners.Push(n);
        };
        Clips.Configure();
        SystemEvents.SessionSwitch += Session;
        Feed.Received += n => { if (!locked && Screens.Any(w => w.IsVisible)) Banners.Push(n); };
        Feed.Removed += Banners.Remove;
        Feed.IconReady += Banners.SetIcon;
        Banners.Changed += Refresh;
        Audio.Changed += AudioChanged;
        Music.Changed += () => { Favorites.Select(Music.Track); Refresh(); Options?.RefreshCoverStatus(); };
        Favorites.Changed += Refresh;
        Audio.Signal += () => { foreach (var w in Screens) w.Panel.OnSignal(); };
        icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        tray = new() { Icon = icon, Visible = true, Text = "Dynamic Notch" };
        tray.MouseUp += (_, a) => { if (a.Button == Forms.MouseButtons.Right) Menu(); else if (a.Button == Forms.MouseButtons.Left) Settings(); };
        KeyError = Desk.Keys();
        CreateOverlays();
        _ = Favorites.Load();
        Music.Enable(P.Media);
        if (P.Toasts) RestoreListener();
        if (e.Args.Contains("--settings")) Settings();
    }
    async void RestoreListener()
    {
        if (!await Feed.Start(false) && P.Toasts) { P.Toasts = false; save.Restart(); }
    }
    void Session(object sender, SessionSwitchEventArgs args) => Post(() =>
    {
        if (args.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
        {
            locked = args.Reason == SessionSwitchReason.SessionLock;
            if (locked) StopRequest();
            Clips.Configure(locked);
            Banners.Clear(); FocusChanged();
        }
    });
    void CreateOverlays()
    {
        if (closed) return;
        foreach (var w in Screens) w.Close();
        Screens.Clear();
        var monitors = Forms.Screen.AllScreens;
        var chosen = monitors.Where(s => P.Monitor == "*" || s.DeviceName == P.Monitor).ToArray();
        if (chosen.Length == 0) chosen = [Forms.Screen.PrimaryScreen ?? monitors[0]];
        foreach (var s in chosen) Screens.Add(new(this, s));
        FocusChanged();
    }
    internal void FocusChanged() => ApplyVisibility(Native.ForegroundBounds());
    internal void ApplyVisibility(System.Drawing.Rectangle foreground)
    {
        if (closed) return;
        bool enabled = !locked && !Sleeping;
        foreach (var w in Screens)
            w.UpdateVisibility(enabled, foreground.Contains(w.Screen.Bounds), P.HideFull);
        Refresh();
    }
    internal void Key(int id)
    {
        if (id >= 5) { ToolKey(id); return; }
        if (id == 4) { ToggleClipboard(); return; }
        if (id == 1) { foreach (var o in Screens) o.Panel.Toggle(); Refresh(); }
        if (id == 2) Pin();
        if (id == 3) Settings();
    }
    internal void ToggleClipboard(IslandView? origin = null)
    {
        if (closed || Sleeping || locked) return;
        var open = Screens.FirstOrDefault(w => w.Panel.BoardOpen);
        if (open != null)
        {
            if (open.Board != null) { open.CloseBoard(); return; }
            open.CloseBoard(false,true);
        }
        var visible = Screens.Where(w => w.IsVisible).ToArray();
        var monitor = Forms.Screen.FromHandle(Native.Foreground);
        var host = visible.FirstOrDefault(w => w.Panel == origin)
            ?? visible.FirstOrDefault(w => w.Screen.DeviceName == monitor.DeviceName) ?? visible.FirstOrDefault();
        Banners.DiscardCopy();
        host?.OpenBoard();
    }
    internal void Pin()
    {
        P.Pinned = !P.Pinned;
        foreach (var w in Screens) w.Panel.Manual = false;
        Changed();
    }
    internal void Settings()
    {
        if (closed) return;
        if (Options == null) { Options = new(this); Options.Closed += (_, _) => Options = null; }
        Options.Show(); Options.WindowState = WindowState.Normal; Options.Activate();
    }
    internal void Menu()
    {
        if (menu != null) menu.IsOpen = false;
        menu = new ContextMenu { Placement = PlacementMode.MousePoint, Style = (Style)FindResource("Menu") };
        void Add(string name, Action action, bool on = false)
        {
            var i = new MenuItem { Header = name, IsChecked = on };
            i.Click += (_, _) => action(); menu.Items.Add(i);
        }
        Add(T("Настройки…", "Settings…"), Settings);
        Add(T("Буфер обмена", "Clipboard"), () => ToggleClipboard());
        Add(T("Любимые треки", "Favorite songs"), () =>
        {
            var screen = Screens.FirstOrDefault(w=>w.IsVisible && w.Screen.Bounds.Contains(Forms.Cursor.Position))
                ?? Screens.FirstOrDefault(w=>w.IsVisible);
            if (screen == null) return;
            if (screen.Panel.BoardOpen) screen.CloseBoard(false);
            screen.Panel.Invoke("favorites");
        });
        if (P.Translator) Add(T("Переводчик","Translator"), () => OpenUtility(ToolKind.Translator));
        if (P.ScreenOcr) Add(T("Текст с экрана","Screen OCR"), () => Region(false));
        if (P.Vpn) Add("VPN", () => OpenUtility(ToolKind.Vpn));
        Add(T("Закрепить", "Pin open"), Pin, P.Pinned);
        Add(T("Плавающий островок", "Floating island"), () => { P.Island = !P.Island; Changed(); }, P.Island);
        Add(Sleeping ? T("Показать", "Show") : T("Скрыть", "Hide"), () => { Sleeping = !Sleeping; FocusChanged(); });
        Add(T("Завершить работу", "Quit"), () => Shutdown());
        menu.IsOpen = true;
    }
    void AudioChanged(string what)
    {
        switch (what)
        {
            case "volume":
                if (!Screens.Any(o => o.Panel.Adjusting))
                    SystemNotice(Audio.Muted ? new("mute", T("Без звука", "Muted")) : new("volume", T("Громкость", "Volume"), "", Audio.Volume));
                break;
            case "mic": SystemNotice(new(Audio.MicMuted ? "micoff" : "mic", Audio.MicMuted ? T("Микрофон выключен", "Mic muted") : T("Микрофон включён", "Mic unmuted"))); break;
            case "recording": if (P.Mic) SystemNotice(new("mic", Audio.MicActive ? T("Микрофон используется", "Mic in use") : T("Микрофон свободен", "Mic idle"))); break;
            case "stopped": return;
            case "": break;
            default: SystemNotice(new("headphones", T("Аудиовыход", "Audio output"), what)); break;
        }
        Refresh();
    }
    void SystemNotice(Notice notice)
    {
        if (P.SystemEvents && !locked && Screens.Any(w => w.IsVisible)) Banners.Push(notice);
    }
    internal void Changed(bool monitors = false, bool keys = false, bool privacy = false)
    {
        P.Normalize(); English = P.EnglishUI;
        if (keys) KeyError = Desk.Keys();
        Vpn.Configure();
        foreach (var w in Screens) if (w.Tool != null && !Available(w.Tool.Kind)) w.CloseBoard(false);
        Clips.Configure(locked);
        if (privacy) Banners.Clear();
        else if (!P.ClipAlerts || !(P.ClipHistory || P.ClipLive) || P.ClipPrivate || Clips.Paused ||
            shownCopyMode != (P.ClipPreview, P.ClipTextPreview, P.Private)) Banners.DiscardCopy();
        if (!P.Toasts) Feed.Dispose();
        if (!P.Files) Shelf.Clear();
        if (!P.Clocks) { Timekeeper.Clock.Reset(); Timekeeper.Watch.Reset(); }
        Desk.MonitorEvents(); Music.Enable(P.Media);
        if (monitors) CreateOverlays(); else FocusChanged();
        save.Restart();
    }
    void Save() { if (!P.Save() && tray != null) tray.Text = T("Dynamic Notch · Настройки не сохранены", "Dynamic Notch · Could not save settings"); }
    internal void Refresh()
    {
        if (closed) return;
        bool visible = Screens.Any(w => w.IsVisible);
        Banners.Defer(visible && !Screens.Any(w => w.IsVisible && !w.Panel.BoardOpen));
        Audio.Listen(visible && P.Media && P.Spectrum && Music.Playing && Music.Present);
        foreach (var w in Screens) if (w.IsVisible) w.Panel.Refresh();
        bool measure = visible && Screens.Any(w => w.IsVisible && w.Panel.NeedsStats);
        if (measure) stats.Interval = TimeSpan.FromSeconds(P.Eco ? 2 : 1);
        if (measure && !stats.IsEnabled) { stats.Start(); Sample(); }
        if (!measure && stats.IsEnabled) { stats.Stop(); _ = ReleaseMetrics(); }
        bool ticking = Timekeeper.Live || Screens.Any(w => w.IsVisible && w.Panel.NeedsTime);
        if (!ticking) { clock.Stop(); return; }
        int ms = Timekeeper.Live ? 200 : Screens.Any(w => w.IsVisible && w.Panel.NeedsSeconds) ? 1000 : 60000;
        if (!clock.IsEnabled || clock.Interval.TotalMilliseconds != ms)
        {
            last = DateTime.Now;
            clock.Interval = TimeSpan.FromMilliseconds(ms == 60000 ? 60000 - last.Second * 1000 - last.Millisecond : ms);
            clock.Start();
        }
    }
    async void Sample()
    {
        if (!sampling.Wait(0)) return;
        try { await Task.Run(Metrics.Update); foreach (var o in Screens) if (o.Panel.NeedsStats) o.Panel.InvalidateVisual(); }
        catch (Exception e) { Issue(e); }
        finally { sampling.Release(); }
    }
    async Task ReleaseMetrics()
    {
        await sampling.WaitAsync();
        try { if (!stats.IsEnabled) Metrics.Dispose(); } finally { sampling.Release(); }
    }
    void Tick()
    {
        if (Timekeeper.Finish())
        {
            System.Media.SystemSounds.Exclamation.Play();
            Banners.Push(new("alarm", T("Время вышло", "Time’s up"), T("Таймер", "Timer")));
            Refresh();
        }
        var now = DateTime.Now;
        if (!Timekeeper.Live && !Screens.Any(w => w.IsVisible && w.Panel.NeedsSeconds))
            clock.Interval = TimeSpan.FromMilliseconds(Math.Max(100, 60000 - now.Second * 1000 - now.Millisecond));
        if (Timekeeper.Live || last.Second != now.Second || last.Minute != now.Minute)
            foreach (var o in Screens) if (o.IsVisible && o.Panel.NeedsTime) o.Panel.InvalidateVisual();
        last = now;
    }
    protected override void OnExit(ExitEventArgs e)
    {
        closed = true;
        Favorites.Cancel();
        StopRequest(); Vpn.Dispose();
        SystemEvents.SessionSwitch -= Session;
        save.Stop(); clock.Stop(); rebuild.Stop(); stats.Stop();
        Save();
        tray?.Dispose(); icon?.Dispose();
        Safely(Clips.Dispose); Safely(Desk.Dispose); Safely(Audio.Dispose); Safely(Music.Dispose); Safely(Feed.Dispose);
        if (sampling.Wait(0)) Metrics.Dispose();
        base.OnExit(e);
    }
}
