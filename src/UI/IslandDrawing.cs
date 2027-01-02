using System.Globalization;
namespace DynamicNotch;

internal sealed partial class IslandView
{
    static readonly SolidColorBrush white = Ink(0xFFFFFF), muted = Ink(0xA7A7AE), faint = Ink(0x74747E),
        blue = Ink(0x78BAFF), orange = Ink(0xFFAD53), green = Ink(0x60E59F), purple = Ink(0xBB9AFF), pink = Ink(0xFF818D),
        glass = Ink(0xFFFFFF, 23), trackBrush = Ink(0xffffff, 46);
    static readonly Typeface normal = new("Segoe UI Variable Text"), bold = new(new FontFamily("Segoe UI Variable Display"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly LinearGradientBrush noteTile = NoteTile();
    static LinearGradientBrush NoteTile()
    {
        var fill = new LinearGradientBrush(Color.FromRgb(66, 84, 121), Color.FromRgb(36, 31, 57), 55);
        fill.Freeze();
        return fill;
    }
    static SolidColorBrush Ink(uint rgb, byte a = 255)
    {
        var b = new SolidColorBrush(Color.FromArgb(a, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)); b.Freeze(); return b;
    }
    readonly Dictionary<(string, double, bool, double, Brush, int), FormattedText> texts = [];
    DrawingContext dc = null!;
    Brush accent = blue;
    double density = 1;
    Color oldAccent;
    string tint = "";
    Brush baseBrush = Brushes.Black;
    void Label(string s, double x, double y, double size, Brush ink, double max = 280, bool strong = false, int align = 0, int lines = 1)
    {
        if (string.IsNullOrEmpty(s) || max <= 0) return;
        if (s.Length > 500) s = s[..500];
        var key = (s, size, strong, max, ink, lines);
        if (!texts.TryGetValue(key, out var ft))
        {
            if (texts.Count >= 110) texts.Clear();
            ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, strong ? bold : normal, size, ink, density)
            {
                MaxTextWidth = max,
                MaxLineCount = lines,
                Trimming = TextTrimming.CharacterEllipsis
            };
            texts[key] = ft;
        }
        dc.DrawText(ft, new Point(x - ft.Width * align / 2, y - ft.Height / 2));
    }
    void Box(Brush brush, double x, double y, double w, double h, double r) => dc.DrawRoundedRectangle(brush, null, new(x, y, w, h), r, r);
    void Dot(Brush brush, double x, double y, double r) => dc.DrawEllipse(brush, null, new(x, y), r, r);
    void Hit(string action, double x, double y, double w, double h) => actions.Add((new(ActualWidth * .5 - tw * .5 + x, top.Value + y, w, h), action));
    void Button(string action, string symbol, double x, double y, Brush ink, double size = 20, double area = 34, bool selected = false, bool enabled = true)
    {
        bool hover = action == hot && enabled, pressed = action == down && enabled;
        double scale = hover && P.Motion ? 1 + .075 * hoverAlpha : 1;
        if (pressed) scale -= .15 * press.Value;
        if (enabled) Hit(action, x - area / 2, y - area / 2, area, area);
        if (selected || hover) Dot(selected ? glass : Ink(0xffffff, (byte)(20 * hoverAlpha)), x, y, area * .48 * scale);
        if (!enabled) dc.PushOpacity(.27);
        Symbols.Draw(dc, symbol, x, y, size * scale, ink);
        if (!enabled) dc.Pop();
    }
    void Bar(string id, double x, double y, double w, double ratio, Brush brush, bool enabled = true)
    {
        bool hover = enabled && (hot == id || down == id);
        double h = hover ? 7 : 4;
        if (enabled) Hit(id, x, y - 10, w, 20);
        Box(trackBrush, x, y - h / 2, w, h, h / 2);
        double fill = w * Math.Clamp(ratio, 0, 1);
        if (fill > 0) Box(brush, x, y - h / 2, fill, h, h / 2);
        if (hover) Dot(brush, x + fill, y, 5.5);
    }
    void Image(ImageSource img, double x, double y, double size, double radius)
    {
        var box = new Rect(x, y, size, size);
        dc.PushClip(new RectangleGeometry(box, radius, radius));
        dc.DrawRectangle(new ImageBrush(img) { Stretch = Stretch.UniformToFill }, null, box); dc.Pop();
    }
    void Cover(double x, double y, double size)
    {
        if (Music.Art == null || coverFade < 1)
        {
            Box(noteTile, x, y, size, size, size * .2);
            Symbols.Draw(dc, "music", x + size * .5, y + size * .5, size * .55, white);
        }
        if (Music.Art == null) return;
        if (coverFade < 1) dc.PushOpacity(1 - Math.Pow(1 - coverFade, 3));
        Image(Music.Art, x, y, size, size * .2);
        if (coverFade < 1) dc.Pop();
    }
    void Wave(double x, double y, double max, double scale = 1)
    {
        if (!P.Spectrum) { Symbols.Draw(dc, "music", x, y, 18, accent); return; }
        for (int i = 0; i < 7; i++)
        {
            double h = 3 + bars[i] * (max - 3);
            double u = x + (i - 3) * 4.55 * scale;
            if (P.Style == 1) Dot(accent, u, y - h * .42 + max * .14, 1.7 * scale);
            else
            {
                double offset = P.Style == 2 ? (max - h) * .5 : 0;
                Box(accent, u - 1.42 * scale, y - h / 2 + offset, 2.84 * scale, h, 1.4 * scale);
            }
        }
    }
    static Geometry Shape(double x, double y, double w, double h, double radius, bool notch, double pad = 0)
    {
        x -= pad; w += pad * 2; h += pad;
        double r = Math.Clamp(radius + pad, 0, h * .5);
        if (!notch) return new RectangleGeometry(new(x, y, w, h), r, r);
        double lip = Math.Min(10, r * .65);
        var g = new StreamGeometry();
        using (var path = g.Open())
        {
            path.BeginFigure(new(x - lip, y), true, true);
            path.QuadraticBezierTo(new(x, y), new(x, y + lip), true, true);
            path.LineTo(new(x, y + h - r), true, true);
            path.QuadraticBezierTo(new(x, y + h), new(x + r, y + h), true, true);
            path.LineTo(new(x + w - r, y + h), true, true);
            path.QuadraticBezierTo(new(x + w, y + h), new(x + w, y + h - r), true, true);
            path.LineTo(new(x + w, y + lip), true, true);
            path.QuadraticBezierTo(new(x + w, y), new(x + w + lip, y), true, true);
        }
        g.Freeze(); return g;
    }
    protected override void OnRender(DrawingContext context)
    {
        if (!initialized) return;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (density != dpi) { density = dpi; texts.Clear(); }
        if (Music.Accent != oldAccent) { oldAccent = Music.Accent; accent = new SolidColorBrush(oldAccent); accent.Freeze(); }
        if (tint != P.Tint) { tint = P.Tint; baseBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(tint)); baseBrush.Freeze(); }
        double w = Math.Max(30, width.Value), h = Math.Max(2, height.Value), y = Math.Max(0, top.Value), cx = ActualWidth / 2, x = cx - w * .5;
        bool notch = !P.Island && y < .5;
        outline = Shape(x, y, w, h, round.Value, notch);
        context.PushOpacity(P.Alpha);
        if (h > 8)
        {
            for (int i = 4; i >= 1; i--) context.DrawGeometry(Ink(0, (byte)(i == 1 ? 23 : 9)), null, Shape(x, y + i * .55, w, h, round.Value, notch, i * 1.6));
        }
        context.DrawGeometry(state == "board" ? Brushes.Black : baseBrush, null, outline);
        context.PushClip(outline);
        if (P.CoverGlow && ShowsPlayer && Music.Blur != null)
        {
            context.PushOpacity(.39 * fade * coverFade);
            context.DrawImage(Music.Blur, new(x, y, w, h)); context.Pop();
            context.DrawRectangle(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(185, 0, 0, 0), 90), null, new(x, y, w, h));
        }
        actions.Clear();
        var layer = new DrawingGroup();
        using (dc = layer.Open())
        {
            dc.PushTransform(new TranslateTransform(-tw / 2, 0));
            switch (state)
            {
                case "board": break;
                case "compact": Compact(); break;
                case "preview": HoverPreview(); break;
                case "notice": if (app.Banners.Active is Notice n) Banner(n); break;
                default:
                    if (state == "music") { if (Music.Present) NowPlaying(); else Home(); }
                    if (state == "stats") Stats();
                    if (state == "timer") TimerPage();
                    if (state == "folder") Files();
                    if (state == "favorites") FavoritePage();
                    Toolbar();
                    break;
            }
            if (InlineCopy && displayedCopy != null)
            {
                dc.PushTransform(new TranslateTransform(0, th-58));
                Box(glass, 20, 0, tw-40, 1, 0);
                Banner(displayedCopy);
                dc.Pop();
                Hit("clipboard", 0, th-58, tw, 58);
            }
            dc.Pop();
        }
        content = layer;
        context.PushTransform(new TranslateTransform(cx, y));
        if (previous != null && fade < 1)
        {
            context.PushOpacity(Math.Pow(1 - fade, 2)); context.DrawDrawing(previous); context.Pop();
        }
        var eased = 1 - Math.Pow(1 - fade, 3);
        context.PushOpacity(eased);
        context.PushTransform(new TranslateTransform(0, (1 - eased) * 8));
        context.DrawDrawing(layer);
        context.Pop(); context.Pop(); context.Pop(); context.Pop(); context.Pop();
    }
    void Compact()
    {
        if (th < 8) return;
        double mid = th * .5;
        bool mic = P.Mic && Sound.MicActive;
        if (Music.Present)
        {
            double s = Math.Min(40, th * .66);
            Cover(12, mid - s / 2, s);
            Wave(tw - 29, mid, Math.Min(26, th - 10));
        }
        if (C.Live) Label(C.Clock.IsRunning ? Time(Math.Ceiling(C.Left)) : Time(C.Watch.Elapsed.TotalSeconds), tw / 2, mid - 1, 13, orange, tw - 94, true, 1);
        else if (!Music.Present && P.Idle == 0) Label(DateTime.Now.ToString("HH:mm"), tw / 2, mid - 1, Math.Min(17, th * .41), white, 80, true, 1);
        if (P.Vpn && P.VpnIndicator && app.Vpn.State==VpnState.Connected && tw>=175)
            Symbols.Draw(dc,"shield",Music.Present ? 53 : tw-40,mid,13,green);
        if (mic) Dot(Sound.MicMuted ? pink : orange, Music.Present ? tw - 54 : tw - 19, mid, 3.8);
        if (!Music.Present && app.Shelf.Count > 0) Symbols.Draw(dc, "folder", 21, mid, 16, blue);
    }
    Brush VpnInk => app.Vpn.State switch { VpnState.Connected=>green,VpnState.Error=>pink,
        VpnState.Connecting or VpnState.Disconnecting=>blue,_=>muted };
    void Toolbar()
    {
        double y = th - 29 - (InlineCopy ? 58 : 0);
        Box(glass, 20, y - 25, tw - 40, 1, 0);
        string[] names = ["music", "timer", "stats", "folder", "clipboard", "languages", "scan", "shield"];
        double x = 32;
        foreach (var name in names)
        {
            if (name == "timer" && !P.Clocks || name == "stats" && !P.Stats || name == "folder" && !P.Files) continue;
            if (name == "languages" && !P.Translator || name == "scan" && !P.ScreenOcr || name == "shield" && !P.Vpn) continue;
            var ink = name == "shield" && P.VpnIndicator ? VpnInk : state == name ? white : muted;
            Button(name, name == "music" && !Music.Present ? "clock" : name, x, y, ink, 18, 33, state == name);
            if (name=="shield" && app.Vpn.Busy && P.Motion)
            {
                double direction = app.Vpn.State==VpnState.Disconnecting ? -1 : 1;
                double a = Environment.TickCount64 * .006 * direction;
                Dot(blue, x+12*Math.Cos(a), y+12*Math.Sin(a), 1.8);
            }
            if (name == "timer" && C.Live || name == "folder" && app.Shelf.Count > 0) Dot(name == "timer" ? orange : blue, x + 11, y - 9, 3);
            x += 37;
            if (name=="clipboard" && (P.Translator || P.ScreenOcr || P.Vpn))
            {
                Box(glass,x-13,y-9,1,18,.5);
                x+=10;
            }
        }
        Button("pin", "pin", tw - 78, y, P.Pinned ? blue : muted, 18, 34, P.Pinned);
        Button("settings", "settings", tw - 36, y, muted, 21);
    }
    void Mixer(double y, double right, double left = 35)
    {
        Button("mute", Sound.Muted ? "mute" : "volume", left, y, muted, 19, 30, false, Sound.Available);
        Bar("volume", left + 23, y, right - left - 23, Sound.Muted ? 0 : Sound.Volume, muted, Sound.Available);
    }
    string CalendarDate(DateTime now)
    {
        var date = now.ToString(English ? "dddd, MMM d" : "dddd, d MMMM", CultureInfo.GetCultureInfo(English ? "en-US" : "ru-RU"));
        return char.ToUpper(date[0]) + date[1..];
    }
    double PlaybackFraction => seek >= 0 ? seek : Music.Duration > 0 ? Music.Current / Music.Duration : 0;
    void HoverPreview()
    {
        if (!Music.Present)
        {
            var now = DateTime.Now;
            Label(now.ToString("HH:mm"), 21, 26, 25, white, 120, true);
            Label(CalendarDate(now), 22, 53, 12.5, muted, tw - 208);
            if (P.Mic && Sound.MicActive) Dot(Sound.MicMuted ? pink : orange, 101, 28, 3.5);
            Mixer(40, tw - 23, tw - 166);
            return;
        }

        Cover(18, 13, 46);
        Label(Music.Title, 77, 24, 16, white, tw - 254, true);
        double artistX = 77;
        if (P.Spectrum && !ShowingSaveStatus)
        {
            Wave(87, 47, 14, .67);
            artistX += 28;
        }
        ArtistLine(artistX, 46, 13, tw - 177 - artistX);
        HeartButton(tw - 155,36,19);
        Button("prev", "prev", tw - 116, 36, white, 20, 34, false, Music.CanBack);
        Button("play", Music.Playing ? "pause" : "play", tw - 74, 36, white, 23, 40, true, Music.CanPause);
        Button("next", "next", tw - 32, 36, white, 20, 34, false, Music.CanNext);

        var value = PlaybackFraction;
        double inset = Music.Duration >= 3600 ? 79 : 60;
        Label(Time(value * Music.Duration), 20, 75, 11.5, muted, inset - 24);
        Bar("seek", inset, 76, tw - 2 * inset, value, white, Music.CanSeek);
        Label(Music.Duration > 0 ? Time(Music.Duration) : "—", tw - 20, 75, 11.5, muted, inset - 24, false, 2);
    }
    void Home()
    {
        var now = DateTime.Now;
        Label(now.ToString("HH:mm"), 24, 46, 43, white, 174, true);
        Label(CalendarDate(now), 27, 82, 13, muted, 212);
        Button("favorites","songlist",tw - (P.Mic && Sound.HasMic ? 101 : 49),54,muted,22,42,true);
        if (P.Mic && Sound.HasMic)
        {
            Button("mic", Sound.MicMuted ? "micoff" : "mic", tw - 49, 54, Sound.MicMuted ? pink : Sound.MicActive ? orange : muted, 22, 44, true);
            if (Sound.MicActive) Dot(orange, tw - 30, 39, 4);
        }
        Mixer(116, tw - 28);
    }
    void NowPlaying()
    {
        Cover(23, 21, 76);
        Label(Music.Title, 116, 45, 19, white, tw - 174, true);
        ArtistLine(116,72,14,tw - 174);
        HeartButton(tw - 38,43,22);
        Wave(tw - 38, 75, 19, .8);
        var value = PlaybackFraction;
        Bar("seek", 25, 116, tw - 50, value, white, Music.CanSeek);
        Label(Time(value * Music.Duration), 25, 132, 11.5, muted, 80);
        Label(Music.Duration > 0 ? Time(Music.Duration) : "—", tw - 25, 132, 11.5, muted, 80, false, 2);
        Button("prev", "prev", 42, 162, white, 23, 36, false, Music.CanBack);
        Button("play", Music.Playing ? "pause" : "play", 96, 162, white, 28, 44, false, Music.CanPause);
        Button("next", "next", 150, 162, white, 23, 36, false, Music.CanNext);
        Button("favorites","songlist",197,162,muted,21);
        Mixer(162,tw - 26,239);
    }
    void TimerPage()
    {
        void Line(bool countdown, double y)
        {
            var clock = countdown ? C.Clock : C.Watch;
            string id = countdown ? "time" : "watch";
            Label(countdown ? T("ТАЙМЕР", "TIMER") : T("СЕКУНДОМЕР", "STOPWATCH"), 25, y - 17, 10.5, countdown ? orange : blue, 150, true);
            Label(countdown ? Time(Math.Ceiling(C.Left)) : Time(clock.Elapsed.TotalSeconds), 24, y + 9, 26, white, 150, true);
            if (countdown)
            {
                Button("minus", "minus", tw - 186, y, muted, 18, 30, true, !clock.IsRunning);
                Button("plus", "plus", tw - 149, y, muted, 18, 30, true, !clock.IsRunning);
            }
            Button(id + "Reset", "reset", tw - 90, y, muted, 19, 33);
            Button(id + "Start", clock.IsRunning ? "pause" : "play", tw - 43, y, countdown ? orange : blue, 19, 40, true);
        }
        Line(true, 45); Box(glass, 24, 80, tw - 48, 1, 0); Line(false, 116);
    }
    void Stats()
    {
        var m = app.Metrics;
        void Ring(string title, double x, double rate, Brush ink)
        {
            dc.DrawEllipse(null, Symbols.Line(glass, 5), new(x, 63), 33, 33);
            if (rate > 0)
            {
                double a = Math.Min(rate, .9999) * Math.PI * 2;
                var arc = new StreamGeometry();
                using (var p = arc.Open())
                {
                    p.BeginFigure(new(x, 30), false, false);
                    p.ArcTo(new(x + 33 * Math.Sin(a), 63 - 33 * Math.Cos(a)), new(33, 33), 0, a > Math.PI, SweepDirection.Clockwise, true, false);
                }
                dc.DrawGeometry(null, Symbols.Line(ink, 5), arc);
            }
            Label(rate < 0 ? "—" : $"{rate * 100:0}%", x, 62, 16, white, 62, true, 1);
            Label(title, x, 115, 12, muted, 74, true, 1);
        }
        Ring("CPU", tw * .2, m.Cpu, blue); Ring("GPU", tw * .5, m.Gpu, purple); Ring("RAM", tw * .8, m.Ram, green);
    }
    void Files()
    {
        int count = app.Shelf.Count;
        if (count == 0)
        {
            Symbols.Draw(dc, "folder", tw / 2, 37, 32, blue);
            Label(T("Перетащите файл сюда", "Drop a file here"), tw / 2, 76, 17, white, tw - 40, true, 1);
            Label(T("Оригинал останется на месте", "The original stays where it is"), tw / 2, 100, 13, muted, tw - 40, false, 1);
        }
        else
        {
            fileIndex = Math.Clamp(fileIndex, 0, count - 1);
            Hit("drag", 20, 15, tw - 76, 61);
            Box(glass, 20, 19, 48, 48, 13);
            Symbols.Draw(dc, "file", 44, 43, 24, blue);
            Label(Path.GetFileName(app.Shelf[fileIndex]), 80, 32, 15, white, tw - 143, true);
            Label(T("Потяните в нужную папку", "Drag to another folder"), 80, 55, 12, muted, tw - 142);
            Button("forget", "x", tw - 35, 40, muted, 18, 30, true);
            Label($"{fileIndex + 1} / {count}", tw / 2, 97, 13, muted, 72, false, 1);
            Button("left", "left", tw * .5 - 63, 97, white, 17, 30, false, fileIndex > 0);
            Button("right", "right", tw * .5 + 63, 97, white, 17, 30, false, fileIndex < count - 1);
        }
    }
    void Banner(Notice n)
    {
        if (n.Icon == "clipboard")
        {
            if (n.Logo != null) Image(n.Logo, 17, 12, 34, 8);
            else if (n.AppName == "color" && n.Detail.Length > 0) Dot(new SolidColorBrush((Color)ColorConverter.ConvertFromString(n.Detail)), 34, 29, 13);
            else Symbols.Draw(dc, n.AppName, 34, 29, 23, blue);
            bool details = n.Detail.Length > 0;
            Label(n.Title, 62, details ? 18 : 29, details ? 12 : 14, details ? muted : white, tw - 112, !details);
            Label(n.Detail, 62, 37, 14, white, tw - 112, true);
            var progress = P.Motion ? 1 - Math.Pow(1 - glide, 4) : 1;
            dc.PushOpacity(progress);
            Dot(Ink(0x55E39B, 42), tw - 31, 29, 13 * progress);
            Symbols.Draw(dc, "check", tw - 31, 29, 17 * progress, green);
            dc.Pop();
            return;
        }
        if (n.Toast)
        {
            if (IsVisible && app.Banners.MarkRendered() && app.Options != null)
                Post(() => app.Options?.RefreshNotificationStatus());
            if (n.Logo != null) Image(n.Logo, 21, 19, 39, 10);
            else Symbols.Draw(dc, "bell", 40, 39, 25, blue);
            Label(n.AppName, 73, 24, 12, muted, tw - 180, true);
            Label(n.When, tw - 60, 24, 12, muted, 56, false, 2);
            Button("close", "x", tw - 30, 26, muted, 17, 26, true);
            Label(P.Private ? T("Новое уведомление", "New notification") : n.Title, 73, 48, 16, white, tw - 100, true);
            if (!P.Private) Label(n.Detail, 73, 80, 13.2, muted, tw - 97, false, 0, 2);
            return;
        }
        double y = th * .5;
        Brush color = n.Icon switch
        {
            "mic" or "alarm" or "sun" => orange,
            "mute" or "micoff" => pink,
            "battery" or "bolt" => green,
            "usb" => purple,
            "shield" => VpnInk,
            "bluetooth" or "headphones" => blue,
            _ => white
        };
        double wave = Math.Sin(glide * Math.PI) * (1 - glide);
        double spin = n.Icon switch { "sun" => 90 * (1 - glide), "alarm" => Math.Sin(glide * 19) * 25 * (1 - glide), "bluetooth" => -45 * wave, "mute" => -15 * wave, _ => 0 };
        double lift = n.Icon switch { "bolt" => -10 * wave, "usb" or "headphones" => 9 * wave, "battery" => -5 * wave, _ => 0 };
        double zoom = n.Icon switch { "volume" or "mic" => 1 + .4 * wave, "micoff" => 1 - .27 * wave, _ => 1 + wave * .18 };
        dc.PushTransform(new RotateTransform(spin, 36, y));
        Symbols.Draw(dc, n.Icon, 36, y + lift, 24 * zoom, color); dc.Pop();
        if (n.Value >= 0)
        {
            Label(n.Title, 62, y, 14, white, 100, true);
            Bar("", 164, y, tw - 233, n.Value, color, false);
            Label($"{n.Value * 100:0}%", tw - 22, y, 13, white, 46, true, 2);
        }
        else
        {
            Label(n.Title, 61, n.Detail == "" ? y : y - 11, 15, white, tw - 82, true);
            if (n.Detail != "") Label(n.Detail, 61, y + 11, 13, muted, tw - 85);
        }
    }
}
