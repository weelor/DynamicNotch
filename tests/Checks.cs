using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Diagnostics;
using DynamicNotch;
using static DynamicNotch.Texts;

internal partial class Checks
{
    static int checks;
    static readonly string Root = Path.GetFullPath(".snapshots");
    static void Check(bool success, string title)
    {
        if (!success) throw new Exception("FAIL " + title);
        Console.WriteLine("OK " + title); checks++;
    }
    static void TestLogic()
    {
        var p = new Preferences { Width = 999, Blocked = " alpha, beta ", Island = true, EnglishUI = true };
        Check(p.Save(), "save");
        p = Preferences.Load();
        Check(p.Width == 380 && p.Island && p.EnglishUI && p.Excluded("ALPHAbet", "") && p.Excluded("", "Some.beta"), "settings and exclusions");
        Check(!p.HideFull, "fullscreen visibility enabled by default");
        p.HideFull = true;
        Check(p.Save() && Preferences.Load().HideFull, "optional fullscreen hiding survives restart");
        Check(Time(3601.7) == "1:00:01" && Time(-2) == "0:00", "clock formatting");
        foreach (int fps in new[] { 60, 120, 144, 165 })
        {
            var curve = new Spring();
            curve.Reset(30);
            bool more = true; double peak = 0;
            for (int i = 0; i < fps; i++)
            {
                more = curve.Advance(240, 1d / fps, .7);
                peak = Math.Max(peak, curve.Value);
            }
            Check(!more && curve.Value == 240 && peak > 240 && peak < 265, "spring " + fps + " Hz (math)");
        }
        var a = new Analyzer();
        var samples = Enumerable.Range(0, 1024).Select(i => (float)(Math.Sin(i * 2 * Math.PI * 960 / 48000) * .3)).ToArray();
        a.Process(MemoryMarshal.AsBytes(samples.AsSpan()), 48000, 1, 32, true);
        Check(a.Bars[3] > .7 && a.Bars[3] == a.Bars.Max(), "FFT peak");
        a.Process(new byte[4096], 48000, 2, 16, false);
        Check(a.Bars.All(x => x == 0), "PCM silence");
        var q = new BannerQueue(p);
        Check(!q.MarkRendered() && q.LastShown == null, "empty queue has no delivery timestamp");
        q.Push(new("bell", "", Id: 41)); q.Push(new("bell", "", Id: 42)); q.Push(new("bell", "", Id: 43));
        Check(q.MarkRendered() && q.LastShown != null && !q.MarkRendered(), "one timestamp per displayed notification");
        q.Remove(42);
        Check(q.Active?.Id == 41, "queue insertion");
        q.Next(); Check(q.Active?.Id == 43 && q.MarkRendered(), "queue removal");
        q.Clear();
        Check(Notices.DeliveryStatus(Windows.UI.Notifications.NotificationSetting.DisabledForUser)
            != Notices.DeliveryStatus(Windows.UI.Notifications.NotificationSetting.Enabled), "Windows delivery independent from read access");
        var c = new Chrono { Minutes = 0 };
        c.Clock.Start(); Check(c.Finish() && !c.Finish(), "timer finishes once");
        new Preferences().Save();
    }
    static async Task CheckArtwork()
    {
        var key = new TrackKey("Chrome", "A", "B", "C");
        var cover = new Artwork();
        var bitmap = BitmapSource.Create(32, 32, 96, 96, PixelFormats.Bgra32, null,
            Enumerable.Repeat((byte)255, 32 * 32 * 4).ToArray(), 32 * 4);
        bitmap.Freeze();
        var real = new Images(bitmap, Images.Default, bitmap);
        Check(!Artwork.IsChromeIcon(bitmap), "ordinary square thumbnail preserved");
        var chrome = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.LocalApplicationData }
            .Select(f => Path.Combine(Environment.GetFolderPath(f), @"Google\Chrome\Application\chrome.exe"))
            .FirstOrDefault(File.Exists);
        Images? logo = null;
        if (chrome != null)
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(chrome)!;
            using var pixels = icon.ToBitmap();
            using var png = new MemoryStream();
            pixels.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            using var input = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(input))
            {
                writer.WriteBytes(png.ToArray());
                await writer.StoreAsync();
                writer.DetachStream();
            }
            input.Seek(0);
            logo = await Images.Load(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(input));
            Check(logo != null && Artwork.IsChromeIcon(logo.Image), "installed Chrome icon recognized after WinRT decode");
        }
        else Console.WriteLine("SKIP installed Chrome icon unavailable");
        int reads = 0;
        var states = new System.Collections.Generic.List<CoverState>();
        await cover.Refresh(_ => Task.FromResult<(TrackKey, Images?)?>((key, ++reads == 1 ? logo : real)),
            (_, _, state) => states.Add(state));
        Check(reads == 2 && states.SequenceEqual(new[] { CoverState.Waiting, CoverState.Ready }),
            "delayed artwork replaces missing or browser thumbnail");
        Check(cover.Find(key) == real && cover.Find(key with { Title = "D" }) == null &&
            cover.Find(key with { Album = "D" }) == null && cover.Find(key with { Source = "D" }) == null &&
            cover.Find(key with { Artist = "D" }) == null, "exact source, title, artist and album cache key");
        CoverState reported = CoverState.None;
        var fallback = cover.Refresh(_ => Task.FromResult<(TrackKey, Images?)?>((key, null)), (_, art, state) =>
        {
            if (art == real) reported = state;
        });
        Check(reported == CoverState.Cached, "same track retains valid artwork on missing thumbnail");
        var delayed = new TaskCompletionSource<(TrackKey, Images?)?>();
        bool stale = false;
        var first = cover.Refresh(_ => delayed.Task, (_, _, _) => stale = true);
        await fallback;
        for (int i = 0; i < 8; i++)
        {
            var other = key with { Title = i.ToString() };
            await cover.Refresh(_ => Task.FromResult<(TrackKey, Images?)?>((other, real)), (_, _, _) => { });
        }
        delayed.SetResult((key, real));
        await first;
        Check(!stale && cover.Find(key) == null && !cover.Busy, "late reads ignored and cache limited to eight");
        if (logo != null)
        {
            var other = key with { Source = "Another player" };
            await cover.Refresh(_ => Task.FromResult<(TrackKey, Images?)?>((other, logo)), (_, _, _) => { });
            Check(cover.Find(other) == logo, "other apps do not use the Chrome filter");
        }
        cover.Clear();
        Check(cover.Find(key with { Title = "7" }) == null, "cleared artwork cache");
        reads = 0;
        await cover.Refresh(_ => Task.FromResult<(TrackKey, Images?)?>((key, logo)),
            (_, _, state) => { reported = state; reads++; });
        Check(reads == 5 && !cover.Busy && cover.Find(key) == null &&
            reported == (logo == null ? CoverState.Missing : CoverState.BrowserIcon),
            "missing artwork stops after four retries without caching a placeholder");
    }
    static async Task CheckHover(App app, IslandView panel, bool snapshot)
    {
        if (panel.Manual) { app.Key(1); await Task.Delay(700); }
        double x = panel.ActualWidth / 2;
        double gap = app.P.Offset;
        bool media = app.Music.Present;
        double expected = media ? 96 : 80;
        void MouseEvent(RoutedEvent kind) => panel.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = kind });
        MouseEvent(Mouse.MouseEnterEvent);
        await Task.Delay(760);
        Check(panel.Inside(new(x, gap + expected - 1)) && !panel.Inside(new(x, gap + expected + 1)),
            $"hover height {expected}, media={media}");
        if (snapshot) Snapshot(panel, media ? "hover-player" : "hover-clock");
        panel.Invoke("surface");
        await Task.Delay(600);
        Check(panel.Inside(new(x, gap + (media ? 240 : 190))), "click opens full panel from preview");
        MouseEvent(Mouse.MouseLeaveEvent);
        await Task.Delay(950);
        Check(!panel.Inside(new(x, gap + app.P.Height + 1)), "pointer leave collapses panel");
    }
    static async Task MediaTest(App app, IslandView panel)
    {
        if (app.Music.Present || !app.Audio.Available) { Console.WriteLine("SKIP dedicated media test"); return; }
        using var player = new Windows.Media.Playback.MediaPlayer { Volume = 0, AutoPlay = false };
        using var data = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var writer = new BinaryWriter(data.AsStreamForWrite(), System.Text.Encoding.UTF8, true))
        {
            int length = 48000 * 2 * 25;
            writer.Write("RIFF"u8); writer.Write(36 + length); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)1);
            writer.Write(48000); writer.Write(96000); writer.Write((short)2); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(length); writer.Write(new byte[length]);
        }
        data.Seek(0);
        using var source = Windows.Media.Core.MediaSource.CreateFromStream(data, "audio/wav");
        var item = new Windows.Media.Playback.MediaPlaybackItem(source);
        var properties = item.GetDisplayProperties();
        properties.Type = Windows.Media.MediaPlaybackType.Music;
        properties.MusicProperties.Title = "GSMTC • 48 kHz";
        properties.MusicProperties.Artist = "Local integration test";
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(Path.GetFullPath("src/Assets/Logo.png"));
        properties.Thumbnail = Windows.Storage.Streams.RandomAccessStreamReference.CreateFromFile(file);
        item.ApplyDisplayProperties(properties);
        player.Source = item;
        player.Play();
        for (int i = 0; i < 35 && (!app.Music.Playing || !app.Music.Present); i++) await Task.Delay(150);
        await Task.Delay(500);
        Console.WriteLine($"MediaPlayer {player.PlaybackSession.PlaybackState} / session {app.Music.Present} / loopback {app.Audio.Capturing} / packets {app.Audio.Analysis.Fresh}");
        if (app.Music.Title == "GSMTC • 48 kHz")
        {
            Check(app.Music.Playing && app.Music.Duration > 24 && app.Music.Art != null, "real SMTC metadata, cover and timeline");
            Check(app.Audio.Capturing && app.Audio.Analysis.Fresh, "WASAPI packets on a silent stream");
            await CheckHover(app, panel, true);
            panel.Invoke("music"); await Task.Delay(550); Snapshot(panel, "music");
            if (app.Music.CanSeek)
            {
                panel.Invoke("play"); await Task.Delay(600);
                Check(!app.Music.Playing && !app.Audio.Capturing, "pause command and capture suspension");
                app.Music.Command("seek", .6); await Task.Delay(500);
                Check(player.PlaybackSession.Position.TotalSeconds > 13, "SMTC seek");
            }
        }
        else Console.WriteLine("SKIP control commands, our session not selected");
        player.Pause();
        player.Source = null;
        await Task.Delay(400);
    }
    static void Snapshot(FrameworkElement element, string name, int? height = null)
    {
        element.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)element.ActualWidth, height ?? (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var output = File.Create(Path.Combine(Root, name + ".png")); encoder.Save(output);
    }
    [DllImport("user32")] static extern nint WindowFromPoint(Native.POINT pt);
    [DllImport("user32")] static extern int GetWindowLong(nint h, int index);
    [StructLayout(LayoutKind.Sequential)]
    struct InputRegistration { public ushort Page, Usage; public uint Flags; public nint Target; }
    [DllImport("user32")]
    static extern uint GetRegisteredRawInputDevices([Out] InputRegistration[] devices, ref uint count, uint size);
    static void CheckKeyboardRegistration(App app)
    {
        var devices = new InputRegistration[16];
        uint count = (uint)devices.Length;
        uint read = GetRegisteredRawInputDevices(devices, ref count, (uint)Marshal.SizeOf<InputRegistration>());
        Check(app.P.SystemEvents && read <= devices.Length &&
            !devices.Take((int)read).Any(d => d.Page == 1 && d.Usage == 6),
            "system events enabled without a raw keyboard subscription");
    }
    static async Task CheckFullscreen(App app, Overlay w)
    {
        // A borderless topmost window covers the monitor. Only a small patch over
        // the island is opaque, so the test leaves the user's desktop accessible.
        var b = w.Screen.Bounds;
        double scale = Native.Scale(w.Screen);
        var other = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Topmost = true,
            AllowsTransparency = true, Background = Brushes.Transparent,
            Left = b.Left / scale, Top = b.Top / scale, Width = b.Width / scale, Height = b.Height / scale,
            Content = new System.Windows.Controls.Border
            {
                Background = Brushes.Black, Width = 24, Height = 24,
                VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center
            }
        };
        var island = new WindowInteropHelper(w).Handle;
        var testWindow = new WindowInteropHelper(other).EnsureHandle();
        Native.Overlay(testWindow);
        var point = new Native.POINT { X = b.Left + b.Width / 2, Y = b.Top + (int)(12 * scale) };
        try
        {
            other.Show();
            Native.SetWindowPos(testWindow, -1, b.Left, b.Top, b.Width, b.Height, 0x10);
            await Task.Delay(180);
            var bounds = Native.WindowBounds(testWindow);
            Check(bounds.Contains(b) && WindowFromPoint(point) == testWindow, "borderless topmost window covers island");
            var active = Native.Foreground;
            app.ApplyVisibility(bounds);
            Check(w.IsVisible && WindowFromPoint(point) == island, "island returns above fullscreen window");
            Check(Native.Foreground == active && active != island, "fullscreen overlay preserves input focus");
            app.P.HideFull = true;
            app.ApplyVisibility(bounds);
            Check(!w.IsVisible, "optional fullscreen hiding");
            app.ApplyVisibility(System.Drawing.Rectangle.Empty);
            Check(w.IsVisible, "island returns after leaving fullscreen");
            app.P.HideFull = false;
            app.Sleeping = true;
            app.ApplyVisibility(bounds);
            Check(!w.IsVisible, "manual hide still takes precedence");
        }
        finally
        {
            other.Close();
            app.P.HideFull = app.Sleeping = false;
            app.FocusChanged();
        }
    }
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] is "--write-profile" or "--read-profile" && Guid.TryParseExact(args[1],"N",out var key))
            return RestartProfile(key, args[0]=="--write-profile").GetAwaiter().GetResult();
        if (args.Contains("--station")) return IsolatedClipboard();
        Directory.CreateDirectory(Root);
        Preferences.Folder = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        if (args.Contains("--favorites")) return RunFavorites(args.Contains("--read-heart"));
        if (args.Contains("--delivery") || args.Contains("--delivery-live"))
            return RunDelivery(args.Contains("--delivery-live"));
        if (args.Contains("--track-live") || args.Contains("--track-sync"))
            return RunTracks(args.Contains("--track-live"));
        Console.WriteLine("Test profile " + Preferences.Folder);
        TestLogic();
        int result = 1;
        AppDomain.CurrentDomain.FirstChanceException += (_, info) =>
        {
            if (info.Exception is NullReferenceException) Console.Error.WriteLine(info.Exception.StackTrace);
        };
        var app = new App();
        if (args.Contains("--idle")) app.P.Media = false;
        app.DispatcherUnhandledException += (_, a) => { Console.Error.WriteLine(a.Exception); app.Shutdown(1); };
        app.Startup += async (_, _) =>
        {
            try
            {
                await Task.Delay(1500);
                if (args.Contains("--photo-ocr"))
                {
                    await CheckPhotoOcr(app);
                    result = 0;
                    return;
                }
                if (args.Contains("--idle"))
                {
                    await Task.Delay(3500);
                    using var proc = Process.GetCurrentProcess();
                    var start = proc.TotalProcessorTime;
                    var elapsed = Stopwatch.StartNew();
                    await Task.Delay(15000);
                    proc.Refresh();
                    var load = (proc.TotalProcessorTime - start).TotalSeconds / elapsed.Elapsed.TotalSeconds / Environment.ProcessorCount;
                    Console.WriteLine($"Idle CPU {load:P3} working set {proc.WorkingSet64/1048576d:0.0} MiB private {proc.PrivateMemorySize64/1048576d:0.0} MiB");
                    result = 0;
                    return;
                }
                if (args.Contains("--happ"))
                {
                    await CheckHapp(app);
                    result = 0;
                    return;
                }
                if (args.Contains("--incy"))
                {
                    await CheckIncy(app);
                    result = 0;
                    return;
                }
                if (args.Contains("--tools"))
                {
                    await CheckTools(app,args.Contains("--online"));
                    result = 0;
                    return;
                }
                if (args.Contains("--clips-only"))
                {
                    await CheckClips(app);
                    result = 0;
                    return;
                }
                var artChecks = args.Contains("--fullscreen-only") || args.Contains("--hover-only")
                    ? Task.CompletedTask : CheckArtwork();
                if (args.Contains("--cover-only"))
                {
                    await artChecks;
                    Console.WriteLine($"Live session present={app.Music.Present}, artwork={app.Music.CoverStatus}");
                    result = 0;
                    return;
                }
                CheckKeyboardRegistration(app);
                var w = app.Screens.First(); var panel = w.Panel;
                var h = new WindowInteropHelper(w).Handle;
                Console.WriteLine($"Render tier {RenderCapability.Tier >> 16}, audio {app.Audio.Available}, mic {app.Audio.HasMic}, media {app.Music.Present}, hotkeys {app.KeyError}");
                app.P.HideFull = false; app.FocusChanged();
                await Task.Delay(350);
                Check(w.IsVisible && (GetWindowLong(h, -20) & 0x8000000) != 0, "no-activate top overlay");
                var center = panel.ActualWidth / 2;
                Check(panel.Inside(new(center, 12)) && !panel.Inside(new(20, 40)), "geometry hit test");
                var point = panel.PointToScreen(new(center, 12));
                Console.WriteLine($"Screen {w.Screen.Bounds}, center {point}");
                var under = WindowFromPoint(new() { X = (int)point.X, Y = (int)point.Y });
                var outHit = WindowFromPoint(new() { X = (int)point.X - 192, Y = (int)point.Y + 145 });
                Console.WriteLine($"Expected {h}, actual {under}, outside {outHit}"); Check(under == h && outHit != h, "Windows hit-through");
                await CheckFullscreen(app, w);
                if (args.Contains("--fullscreen-only")) { await artChecks; result = 0; return; }
                if (!app.Music.Present) Snapshot(panel, "compact");
                await CheckHover(app, panel, !app.Music.Present || args.Contains("--snapshot-hover"));
                if (args.Contains("--hover-only"))
                {
                    if (app.Music.Present)
                    {
                        // Detach only this test client. Do not send commands to the user's player.
                        app.Music.Enable(false);
                        await Task.Delay(550);
                        await CheckHover(app, panel, true);
                    }
                    app.P.Hover = false;
                    panel.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
                    await Task.Delay(600);
                    Check(!panel.Inside(new(center, 60)), "hover disabled");
                    await artChecks;
                    result = 0;
                    return;
                }
                app.Banners.Push(new("volume", "", Value: .52));
                await Task.Delay(450);
                Check(panel.Inside(new(center + 130, 25)), "system banner expansion");
                app.Banners.Next(); await Task.Delay(480);
                Check(!panel.Inside(new(center + 130, 25)), "collapse after system banner");
                app.Key(2); await Task.Delay(500);
                Check(app.P.Pinned && panel.Inside(new(center, 150)), "pin");
                app.Key(2);
                app.Sleeping = true; app.FocusChanged();
                Check(!w.IsVisible && !app.Audio.Capturing, "hide and suspend");
                app.Sleeping = false; app.FocusChanged();
                if (app.Audio.Available)
                {
                    app.Audio.Listen(true); await Task.Delay(360);
                    Console.WriteLine($"Loopback opened {app.Audio.Capturing}, received packets {app.Audio.Analysis.Fresh}");
                    app.Audio.Listen(false);
                }
                if (args.Contains("--media"))
                {
                    int runs = args.Contains("--repeat") ? 5 : 1;
                    for (int attempt = 0; attempt < runs; attempt++) await MediaTest(app, panel);
                }
                app.P.Motion = false;
                panel.Invoke("timer"); await Task.Delay(100);
                Snapshot(panel, "timer");
                panel.Invoke("watchStart"); await Task.Delay(250);
                panel.Invoke("watchStart");
                Check(app.Timekeeper.Watch.ElapsedMilliseconds >= 200, "stopwatch controls");
                panel.Invoke("watchReset");
                panel.Invoke("stats");
                // CPU needs a second sample. Opening PDH counters can slow the first one.
                for (int wait = 0; wait < 40 && app.Metrics.Cpu < 0; wait++) await Task.Delay(200);
                Console.WriteLine($"CPU {app.Metrics.Cpu:P1} GPU {app.Metrics.Gpu:P1} RAM {app.Metrics.Ram:P1}");
                Check(app.Metrics.Ram > 0 && app.Metrics.Cpu >= 0, "live system measurements");
                Snapshot(panel, "stats");
                panel.Invoke("folder"); await Task.Delay(80); Snapshot(panel, "shelf");
                if (!app.Music.Present) { panel.Invoke("music"); await Task.Delay(100); Snapshot(panel, "clock"); }
                if (args.Contains("--background"))
                {
                    // Render settings outside the desktop without activating a window.
                    app.Options = new Settings(app)
                    {
                        ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = SystemParameters.VirtualScreenLeft - 1000, Top = SystemParameters.VirtualScreenTop
                    };
                    app.Options.Show();
                }
                else app.Settings();
                await Task.Delay(330);
                for (int lang = 0; lang < 2; lang++)
                {
                    English = lang == 1;
                    for (int i = 0; i < 12; i++)
                    {
                        app.Options!.Page(i);
                        await Task.Delay(190);
                        Snapshot((FrameworkElement)app.Options.Content, $"settings{lang}-{i}");
                    }
                }
                Check(true, "settings render, 12 pages in 2 languages");
                app.Options!.Close();
                app.P.Island = true; app.P.Motion = true;
                await CheckHover(app, panel, false);
                app.Key(1);
                await Task.Delay(850);
                Check(!panel.Inside(new(center, 2)) && panel.Inside(new(center, 25)), "floating gap");
                await artChecks;
                Console.WriteLine($"Live session present={app.Music.Present}, artwork={app.Music.CoverStatus}");
                result = 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { app.Shutdown(result); }
        };
        app.Run();
        Console.WriteLine($"Passed {checks}");
        var log = Path.Combine(Preferences.Folder, "status.log");
        if (File.Exists(log))
        {
            var issues = File.ReadAllText(log);
            Console.WriteLine(issues);
            if (issues.Contains(nameof(NullReferenceException))) return 1;
        }
        return result;
    }
}


