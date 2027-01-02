using System.Globalization;

namespace DynamicNotch;

internal sealed partial class IslandView : FrameworkElement
{
    readonly App app;
    Preferences P => app.P;
    Player Music => app.Music;
    Sound Sound => app.Audio;
    Chrono C => app.Timekeeper;
    readonly Timer hover, leave;
    readonly Spring width = new(), height = new(), top = new(), round = new(), press = new();
    double tw, th, ty, tr, fade = 1, hoverAlpha, glide = 1;
    double seek = -1;
    string page = "music", state = "", hot = "", down = "", lastState = "";
    string? lastTrack;
    bool hadArt;
    double coverFade = 1;
    bool subscribed, initialized, over, holding;
    long lastFrame, volumeUntil;
    Point pressed;
    Geometry? outline;
    DrawingGroup? previous, content;
    readonly double[] bars = new double[7];
    readonly List<(Rect area, string action)> actions = [];
    internal bool Manual, BoardOpen;
    internal bool InlineCopy { get; private set; }
    Notice? displayedCopy;
    internal Size BoardSize { get; set; } = new(504, 454);
    internal event Action<Geometry>? BoardClip;
    void SyncClip()
    {
        if (BoardClip == null) return;
        var w = Math.Max(30, width.Value);
        BoardClip(Shape((ActualWidth - w) / 2, Math.Max(0, top.Value), w, Math.Max(2, height.Value), round.Value, !P.Island && top.Value < .5));
    }
    internal bool Adjusting => down == "volume" || Environment.TickCount64 < volumeUntil;
    internal bool NeedsStats => state == "stats";
    bool ShowsPlayer => state is "music" or "preview";
    internal bool NeedsSeconds => ShowsPlayer && Music.Playing;
    internal bool NeedsTime => NeedsSeconds || ShowsPlayer && !Music.Present || state == "compact" && (!Music.Present && P.Idle == 0 || C.Live) || state == "timer";
    bool Expanded => P.Pinned || Manual || holding;
    int fileIndex;
    public IslandView(App owner)
    {
        app = owner;
        AllowDrop = true; Focusable = false;
        hover = Pulse(135, () =>
        {
            if (!P.Hover || Expanded || state != "compact") return;
            page = "music";
            over = true;
            app.Refresh();
        }, true);
        leave = Pulse(290, Collapse, true);
        MouseEnter += (_, _) => { leave.Stop(); if (state == "compact" && P.Hover) hover.Restart(); };
        MouseLeave += (_, _) => { hover.Stop(); hot = ""; ToolTip = null; if (!IsMouseCaptured) leave.Restart(); InvalidateVisual(); };
        MouseMove += Move;
        MouseLeftButtonDown += Down; MouseLeftButtonUp += Up;
        MouseRightButtonUp += (_, _) => app.Menu();
        MouseWheel += (_, e) =>
        {
            if (state == "favorites") { ChangeSongs(-Math.Sign(e.Delta)); e.Handled = true; }
            else if (P.Wheel) Sound.Set(Sound.Volume + e.Delta / 120 * .025);
        };
        DragOver += DragHere; Drop += Dropped;
        DragLeave += (_, _) => { holding = false; leave.Restart(); };
        LostMouseCapture += (_, _) => { down = ""; seek = -1; Animate(); };
    }
    internal void ResumePointer()
    {
        if (!IsMouseOver && (Manual || over)) leave.Restart();
    }
    void Collapse()
    {
        if (BoardOpen || IsMouseOver || IsMouseCaptured) return;
        over = Manual = holding = false; hot = "";
        app.Refresh();
    }
    internal void Toggle()
    {
        if (P.Pinned) app.Pin();
        else { Manual = !Expanded; over = false; hover.Stop(); }
    }
    public bool Inside(Point point) => outline?.FillContains(point) == true;
    protected override HitTestResult? HitTestCore(PointHitTestParameters p) => Inside(p.HitPoint) ? new PointHitTestResult(this, p.HitPoint) : null;
    string At(Point point)
    {
        for (int i = actions.Count - 1; i >= 0; i--) if (actions[i].area.Contains(point)) return actions[i].action;
        return "";
    }
    void Down(object sender, MouseButtonEventArgs e)
    {
        pressed = e.GetPosition(this);
        down = At(pressed);
        pressedTrack = Music.Track;
        pressedSong = SongAt(down);
        if (down == "") down = "surface";
        CaptureMouse(); Adjust(pressed); Animate();
    }
    void Move(object sender, MouseEventArgs e)
    {
        var pt = e.GetPosition(this);
        if (down == "drag" && (pt - pressed).Length > 5 && app.Shelf.Count > 0)
        {
            string path = app.Shelf[Math.Min(fileIndex, app.Shelf.Count - 1)];
            ReleaseMouseCapture();
            if (File.Exists(path) || Directory.Exists(path))
            {
                holding = true;
                try
                {
                    var data = new DataObject(DataFormats.FileDrop, new[] { path });
                    var result = DragDrop.DoDragDrop(this, data, DragDropEffects.Copy | DragDropEffects.Move);
                    if (result != DragDropEffects.None) app.Shelf.Remove(path);
                }
                catch (Exception ex) { Issue(ex); }
                finally { holding = false; leave.Restart(); }
            }
            else app.Shelf.Remove(path);
            app.Refresh(); return;
        }
        Adjust(pt);
        var target = At(pt);
        if (hot != target)
        {
            ToolTip = target switch
            {
                "languages" => T("Переводчик","Translator") + "   " + P.TranslateKey,
                "scan" => T("Текст с экрана","Screen OCR") + "   " + P.OcrKey,
                "shield" => "VPN   " + P.VpnKey,
                "clipboard" => T("Буфер обмена","Clipboard") + "   " + P.ClipKey,
                "favorite" => T("Добавить в любимые","Add to favorites"),
                "favorites" => T("Любимые треки","Favorite songs"),
                _ when target.StartsWith("copySong") => T("Скопировать исполнителя и название","Copy artist and title"),
                _ when target.StartsWith("forgetSong") => T("Убрать только из чёлки","Remove locally only"),
                "settings" => T("Настройки","Settings") + "   " + P.SettingsKey, _ => null
            };
            hot = target; hoverAlpha = 0; Cursor = target != "" ? Cursors.Hand : Cursors.Arrow; Animate(); }
    }
    void Adjust(Point pt)
    {
        if (down is not ("seek" or "volume")) return;
        var hit = actions.FirstOrDefault(b => b.action == down).area;
        if (hit.Width < 1) return;
        double amount = Math.Clamp((pt.X - hit.X) / hit.Width, 0, 1);
        if (down == "seek") seek = amount;
        else { volumeUntil = Environment.TickCount64 + 400; Sound.Set(amount); }
        InvalidateVisual();
    }
    void Up(object sender, MouseButtonEventArgs e)
    {
        var pt = e.GetPosition(this);
        string action = down;
        double value = seek;
        ReleaseMouseCapture(); down = ""; seek = -1;
        if (!Inside(pt)) leave.Restart();
        if ((action == "favorite" && Music.Track != pressedTrack) || pressedSong != SongAt(action)) return;
        if (action == "seek" && value >= 0) Music.Command("seek", value);
        else if (action == At(pt) || action == "surface" && Inside(pt)) Invoke(action);
        Animate();
    }
    internal void Invoke(string action)
    {
        var n = app.Banners.Active;
        switch (action)
        {
            case "languages": app.OpenUtility(ToolKind.Translator,this); break;
            case "scan": app.Region(false); break;
            case "shield": app.OpenUtility(ToolKind.Vpn,this); break;
            case "clipboard": app.ToggleClipboard(this); break;
            case "surface":
                if (n?.Icon == "clipboard" && !InlineCopy) { app.ToggleClipboard(this); break; }
                if (InlineCopy) { Manual=true; break; }
                if (n != null)
                {
                    if (n.Toast && n.AppId.Length > 0) Launch.Open(@"shell:AppsFolder\" + n.AppId);
                    app.Banners.Next();
                    if (n.Toast) break;
                }
                Manual = true; break;
            case "close":
                if (n?.Id is uint id) app.Feed.Dismiss(id);
                app.Banners.Next(); break;
            case "pin": app.Pin(); break;
            case "settings": app.Settings(); break;
            case "play": case "prev": case "next": Music.Command(action); break;
            case "mute": volumeUntil = Environment.TickCount64 + 500; Sound.Mute(); break;
            case "favorite":
                if (Music.Track is { } key) _ = app.Favorites.Add(key,P.SaveInPlayer);
                break;
            case "favorites": page = action; Manual = true; songPage = 0; break;
            case "earlierSongs": ChangeSongs(-1); break;
            case "laterSongs": ChangeSongs(1); break;
            case "mic": Sound.ToggleMic(); break;
            case "music": case "timer": case "stats": case "folder": page = action; Manual = true; break;
            case "timeStart": Chrono.Toggle(C.Clock); break;
            case "watchStart": Chrono.Toggle(C.Watch); break;
            case "timeReset": C.Clock.Reset(); break;
            case "watchReset": C.Watch.Reset(); break;
            case "plus":
            case "minus":
                if (!C.Clock.IsRunning)
                {
                    C.Clock.Reset();
                    P.Minutes = C.Minutes = Math.Clamp(C.Minutes + (action == "plus" ? 1 : -1), 1, 599);
                    app.Changed();
                }
                break;
            case "forget": if (app.Shelf.Count > 0) app.Shelf.RemoveAt(Math.Min(fileIndex, app.Shelf.Count - 1)); break;
            case "left": fileIndex--; break;
            case "right": fileIndex++; break;
            default:
                if (SongAt(action) is { } item)
                {
                    if (action.StartsWith("copySong")) _ = CopySong(item);
                    else _ = app.Favorites.Remove(item);
                }
                break;
        }
        app.Refresh();
    }
    void DragHere(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!P.Files || !e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.None; return; }
        e.Effects = DragDropEffects.Copy;
        if (!holding) { holding = true; page = "folder"; app.Refresh(); }
    }
    void Dropped(object sender, DragEventArgs e)
    {
        holding = false;
        if (P.Files && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            foreach (var path in paths.Take(32))
            {
                app.Shelf.Remove(path); app.Shelf.Insert(0, path);
                if (app.Shelf.Count > 32) app.Shelf.RemoveAt(32);
            }
            e.Effects = DragDropEffects.Copy; e.Handled = true;
            fileIndex = 0; Manual = true; page = "folder"; app.Refresh(); leave.Restart();
        }
    }

    internal void Refresh()
    {
        if (!P.Clocks && page == "timer" || !P.Stats && page == "stats" || !P.Files && page == "folder") page = "music";
        var n = app.Banners.Active;
        // Hover never opens the full widget deck. Explicit actions and drops still do.
        if (!P.Hover) over = false;
        bool wasInline = InlineCopy;
        InlineCopy = !BoardOpen && n?.Icon=="clipboard" && (Expanded || over);
        var copy = !BoardOpen && n?.Icon=="clipboard" ? n : null;
        if (!ReferenceEquals(displayedCopy,copy))
        {
            if (displayedCopy != null) texts.Clear();
            displayedCopy=copy;
        }
        string next = BoardOpen ? "board" : n != null && !InlineCopy ? "notice" : Expanded ? page : over ? "preview" : "compact";
        bool idle = !Music.Present && !C.Live && !(P.Mic && Sound.MicActive);
        (tw, th) = next switch
        {
            "board" => (BoardSize.Width, BoardSize.Height),
            "notice" when n!.Icon == "clipboard" => (Math.Max(P.Width, n.Detail.Length == 0 ? 298d : 346d), 58d),
            "compact" when idle && P.Idle == 2 => (96d, 5d),
            "compact" => (P.Width, P.Height),
            "preview" when Music.Present => (408d, 96d),
            "preview" => (Math.Max(366, P.Width), 80d),
            "notice" when n!.Toast => (Math.Max(400, P.Width), P.Private ? 82d : 116d),
            "notice" => (Math.Max(n!.Value >= 0 ? 318 : n.Detail.Length > 0 ? 310 : 238, P.Width), n.Detail.Length > 0 ? 76d : 60d),
            "music" when Music.Present => (Math.Max(408, P.Width + 24), 246d),
            "music" => (Math.Max(366, P.Width), 196d),
            "timer" => (Math.Max(396, P.Width), 210d),
            "favorites" => (414d, 320d),
            "stats" => (Math.Max(368, P.Width), 194d),
            _ => (Math.Max(376, P.Width), 182d)
        };
        if (next is "music" or "timer" or "stats" or "folder" && (P.Translator || P.ScreenOcr || P.Vpn)) tw = Math.Max(tw,414);
        if (InlineCopy)
        {
            th += 58;
            if (!wasInline) glide = 0;
        }
        ty = th == 5 ? 0 : P.Offset;
        tr = Math.Min(th / 2, P.Radius * (next == "compact" ? 1 : 1.55));
        if (next is "preview" or "music" && next != lastState) Music.CheckTrack();
        string signature = next == "notice" ? next + n!.Icon + n.Id : next;
        var track = Music.Present ? Music.Title + Music.Artist : "";
        if (!initialized || !P.Motion || Music.Art == null || track != lastTrack) coverFade = 1;
        else if (!hadArt) coverFade = 0;
        hadArt = Music.Art != null;
        if (signature != lastState || track != lastTrack && next is ("music" or "preview" or "compact"))
        {
            if (state == "notice") texts.Clear();
            previous = wasInline || state == "notice" && (P.Private || lastState == "noticeclipboard") ? null : content; fade = initialized && P.Motion ? 0 : 1; hot = "";
            if (signature != lastState) ToolTip = null;
            lastTrack = track; lastState = signature;
            glide = 0;
        }
        state = next;
        if (!initialized || !P.Motion)
        {
            width.Reset(tw); height.Reset(th); top.Reset(ty); round.Reset(tr);
            initialized = true; fade = glide = 1; previous = null;
        }
        SyncClip(); InvalidateVisual(); Animate();
    }
    internal void Stop()
    {
        if (subscribed) CompositionTarget.Rendering -= Frame;
        subscribed = false; leave.Stop(); hover.Stop(); Manual = over = holding = false;
        hot = down = ""; previous = content = null; initialized = false;
    }
    internal void OnSignal() { if (ShowsPlayer || state == "compact") Animate(); }
    void Animate()
    {
        if (subscribed || !IsVisible) return;
        lastFrame = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += Frame;
        subscribed = true;
    }
    void Frame(object? sender, EventArgs args)
    {
        var now = Stopwatch.GetTimestamp();
        double real = (now - lastFrame) / (double)Stopwatch.Frequency;
        bool spectrum = Music.Present && Music.Playing && P.Spectrum && Sound.Capturing && (ShowsPlayer || state == "compact");
        if (P.Eco && fade >= 1 && coverFade >= 1 && real < .029 && spectrum && down == "") return;
        lastFrame = now;
        double dt = Math.Min(.05, real) * P.Speed;
        bool live = width.Advance(tw, dt, P.Bounce) | height.Advance(th, dt, P.Bounce) | top.Advance(ty, dt, P.Bounce) | round.Advance(tr, dt, P.Bounce);
        SyncClip();
        live |= press.Advance(down != "" ? 1 : 0, dt, .4);
        fade = Math.Min(1, fade + dt * 4.9);
        coverFade = Math.Min(1, coverFade + dt * 4.9);
        live |= coverFade < 1;
        glide = Math.Min(1, glide + dt * 2.7);
        hoverAlpha = Math.Min(1, hoverAlpha + dt * 8);
        if (fade == 1) previous = null;
        for (int i = 0; i < bars.Length; i++)
        {
            double aim = spectrum && Sound.Analysis.Fresh ? Sound.Analysis.Bars[i] : 0;
            bars[i] += (aim - bars[i]) * (1 - Math.Exp(-real * (aim > bars[i] ? 27 : 8)));
            if (Math.Abs(aim - bars[i]) > .003) live = true;
        }

        if (P.Motion && P.Vpn && app.Vpn.Busy && state is "music" or "timer" or "stats" or "folder") live=true;
        if (!live && (!spectrum || !Sound.Analysis.Audible) && glide >= 1 && hoverAlpha >= 1)
        {
            CompositionTarget.Rendering -= Frame; subscribed = false;
        }
        InvalidateVisual();
    }
}
