using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DynamicNotch;
using Windows.Media.Control;

internal partial class Checks
{
    static int RunTracks(bool live)
    {
        var host = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        host.Startup += async (_, _) =>
        {
            try
            {
                if (live) await CheckLive();
                else await CheckTracks();
                Console.WriteLine($"Passed {checks}");
                host.Shutdown(0);
            }
            catch (Exception e) { Console.Error.WriteLine(e); host.Shutdown(1); }
        };
        return host.Run();
    }

    // Optional read-only integration check. Never play, skip, log titles or take screenshots.
    static async Task CheckLive()
    {
        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        using var player = new Player();
        player.Enable(true);
        await Task.Delay(1700);
        var first = SpotifyTitles.ReadCaption();
        var session = manager.GetCurrentSession();
        if (first == null || session == null || !SpotifyTitles.Desktop(session.SourceAppUserModelId) || !player.Playing)
        {
            Console.WriteLine($"SKIP Spotify Desktop unavailable. Session={session != null}, supported={SpotifyTitles.Desktop(session?.SourceAppUserModelId ?? "")}, playing={player.Playing}, caption={first != null}");
            return;
        }
        bool Match(string caption) => player.Title.Length > 0 &&
            caption.EndsWith(" - " + player.Title, StringComparison.OrdinalIgnoreCase);
        Check(Match(first), "live title agrees with desktop player");
        for (int i = 0; i < 360; i++)
        {
            await Task.Delay(500);
            var next = SpotifyTitles.ReadCaption();
            if (next == null || next == first) continue;
            var item = await session.TryGetMediaPropertiesAsync();
            bool stale = item != null && !next.EndsWith(" - " + item.Title, StringComparison.OrdinalIgnoreCase);
            for (int n = 0; n < 30 && !Match(next); n++) await Task.Delay(100);
            Console.WriteLine($"Windows title delayed={stale}, artwork={player.CoverStatus}");
            if (SpotifyTitles.ReadCaption() != next) continue;
            Check(Match(next), "song change visible in player model within three seconds");
            if (stale && player.CoverStatus == CoverState.Ready)
            {
                item = await session.TryGetMediaPropertiesAsync();
                Check(next.EndsWith(" - " + item.Title, StringComparison.OrdinalIgnoreCase), "artwork belongs to current metadata");
            }
            if (stale && player.CoverStatus == CoverState.Syncing)
            {
                Check(player.Art == null, "previous cover hidden during actual Spotify delay");
                for (int n = 0; n < 90 && player.CoverStatus != CoverState.Ready; n++)
                {
                    await Task.Delay(500);
                    if (SpotifyTitles.ReadCaption() != next) break;
                }
                item = await session.TryGetMediaPropertiesAsync();
                if (SpotifyTitles.ReadCaption() == next && item?.Thumbnail != null &&
                    next.EndsWith(" - " + item.Title, StringComparison.OrdinalIgnoreCase))
                    Check(Match(next) && player.Art != null, "current cover restored after Windows caught up");
                else Console.WriteLine("SKIP no matching thumbnail before timeout or next change");
            }
            return;
        }
        Console.WriteLine("SKIP no stable change observed within three minutes");
    }

    static async Task CheckTracks()
    {
        var tabs = new[] { "paused", "playing", "another" };
        bool Playing(string id) => id != "paused";
        Check(Player.Choose("paused", null, tabs, Playing) == "playing", "paused system session yields to playing source");
        Check(Player.Choose("playing", "another", tabs, Playing) == "playing", "system priority for simultaneous players");
        Check(Player.Choose("paused", "another", tabs, Playing) == "another", "keep previous active source");
        Check(Player.Choose("paused", "gone", tabs, _ => false) == "paused", "paused controls remain available");
        Check(Player.Choose(null, "gone", Array.Empty<string>(), Playing) == null, "removed source not reused");
        Check(TrackFeed.CrossedBoundary(199, 200, 0, 200), "restarted position with same duration");
        Check(TrackFeed.CrossedBoundary(0, 200, 0, 120), "changed duration during rapid skip");
        Check(!TrackFeed.CrossedBoundary(50, 180, 51, 180), "normal timeline update");
        var first = new TrackKey(@"C:\Music\Spotify.exe", "A", "X", "I");
        var second = first with { Title = "B" };
        var third = first with { Title = "C" };
        var titles = new SpotifyTitles();
        Check(SpotifyTitles.Desktop("SpotifyAB.SpotifyMusic_abc!Spotify") &&
            !SpotifyTitles.Desktop("other-Spotify.exe"), "Spotify source detection");
        Check(titles.Resolve(first, "X - A") == first, "matching Spotify metadata retains album");
        Check(titles.Resolve(first, "X - B").Title == "B", "desktop title wins over delayed metadata");
        Check(titles.Resolve(first, null).Title == "B", "pause does not restore stale track");
        Check(titles.Resolve(first, "X - C").Title == "C" && titles.Resolve(second, "X - C").Title == "C",
            "intermediate SMTC result does not revert rapid skip");
        Check(titles.Resolve(third, "X - C") == third, "published metadata catches up");
        Check(titles.Resolve(first, "X - C") == first && titles.Resolve(first, "X - C") == first,
            "stale caption cannot override newer SMTC metadata");
        Check(titles.Resolve(first, "Y - A").Artist == "Y", "same title by different artist");
        Check(titles.Resolve(second, "X - B - Part 2").Title == "B - Part 2", "dash within song title");
        var browser = first with { Source = "Chrome" };
        Check(titles.Resolve(browser, "X - C") == browser, "never substitute browser metadata");

        var bmp = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
        bmp.Freeze();
        var image = new Images(bmp, Images.Default, bmp);
        var feed = new TrackFeed();
        int loads = 0;
        Task<Images?> Cover(System.Threading.CancellationToken _) { loads++; return Task.FromResult<Images?>(image); }
        TrackSnapshot? published = null;
        void Set(TrackSnapshot value)
        {
            published = value;
            feed.Read = _ => Task.FromResult<TrackSnapshot?>(published);
        }
        Set(new(first, Cover, "X - A"));
        feed.Refresh(false);
        Check(feed.Key == first && feed.Image == image, "first track and cover");
        Set(new(first, Cover, "X - B"));
        feed.Refresh(false);
        Check(feed.Key?.Title == "B" && feed.Image == null && loads == 1, "old cover never read for new title");
        Set(new(second, Cover, "X - B"));
        for (int i = 0; i < 30 && feed.Busy; i++) await Task.Delay(50);
        Check(feed.Key == second && feed.Image == image && !feed.Busy, "cover restored when SMTC catches up");

        var late = new TaskCompletionSource<Images?>();
        Set(new(third, _ => late.Task, "X - C"));
        feed.Refresh(false);
        Check(feed.Key == third && feed.Image == null && feed.Busy, "text changes before slow image");
        Set(new(first, Cover, "X - A"));
        feed.Refresh(false);
        late.SetResult(null);
        await Task.Yield();
        Check(feed.Key == first && feed.Image == image, "superseded artwork discarded");
        var old = new TaskCompletionSource<TrackSnapshot?>();
        feed.Read = _ => old.Task;
        feed.Refresh();
        feed.Reset();
        old.SetResult(new(second, Cover, "X - B"));
        await Task.Yield();
        Check(feed.Key == null && feed.Image == null && !feed.Busy, "late metadata discarded after disconnect");
        Set(new(first, Cover));
        feed.Refresh();
        Set(new(second, Cover));
        await Task.Delay(1150);
        Check(feed.Key == second, "delayed metadata without a second event");
        feed.Reset(true);
        await CheckArtwork();
    }
}
