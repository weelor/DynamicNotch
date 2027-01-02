using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using DynamicNotch;
using Heart = DynamicNotch.PlayerLibrary.Heart;

internal partial class Checks
{
    static async Task TestPlayerButton(TrackKey song)
    {
        int clicks = 0;
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Height = 48, VerticalAlignment = VerticalAlignment.Bottom };
        var button = new Button { Content = "Add to liked songs" };
        button.Click += (_,_) => { clicks++; button.Content = "Remove from liked songs"; };
        bar.Children.Add(new TextBlock { Text = song.Title });
        bar.Children.Add(new TextBlock { Text = song.Artist });
        bar.Children.Add(button);
        var window = new Window { Width = 560, Height = 230, Content = bar, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            nint hwnd = new WindowInteropHelper(window).Handle;
            Task<Heart> Try(TrackKey key) => Task.Run(() =>
                PlayerLibrary.NamedButton(AutomationElement.FromHandle(hwnd),key,CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(6));
            await Task.Delay(180);
            Check(await Try(song with { Artist = "Other" }) == Heart.Unknown && clicks == 0,"wrong artist blocked");
            Check(await Try(song) == Heart.Full && clicks == 1,"UI Automation saves in test player");
            Check(await Try(song) == Heart.Full && clicks == 1,"never invoke remove");
            button.Content = "Like";
            Check(await Try(song) == Heart.Unknown && clicks == 1,"ambiguous action blocked");
        }
        finally { window.Close(); }
    }

    static int RunFavorites(bool inspect)
    {
        int calls = 0;
        var first = new TrackKey("LumiRust.exe","A long test title","Test artist","");
        var other = first with { Source = "Other.exe" };
        var app = new App();
        var favorites = app.Favorites = new FavoriteSongs((key,token) =>
        {
            Interlocked.Increment(ref calls);
            if (key.Title == "Slow") { token.WaitHandle.WaitOne(2000); token.ThrowIfCancellationRequested(); }
            return key == first ? Heart.Full : Heart.Unknown;
        });
        app.P.Toasts = app.P.SystemEvents = false;
        app.Startup += async (_,_) =>
        {
            int result = 1;
            try
            {
                await Task.Delay(1800);
                var panel = app.Screens.First().Panel;
                if (inspect && app.Music.Track is { } live)
                {
                    using var timeout = new CancellationTokenSource(4000);
                    var state = await Task.Run(()=>PlayerLibrary.Apply(live,false,timeout.Token)).WaitAsync(timeout.Token);
                    Console.WriteLine("Read-only heart: " + state);
                }
                await CheckHover(app,panel,true);
                panel.Invoke("music");
                await Task.Delay(680);
                Snapshot(panel,"favorite-player",290);
                app.Music.Enable(false);
                await Task.Delay(350);
                using var blank = new System.Drawing.Bitmap(48,48);
                Check(PlayerLibrary.HeartState(blank,20)==Heart.Unknown,"blank image blocked");
                Check(PlayerLibrary.Label("Добавить в любимые треки")==Heart.Empty &&
                    PlayerLibrary.Label("Убрать из любимых треков")==Heart.Full,"Russian labels");
                await TestPlayerButton(first);
                favorites.Select(first);
                await favorites.Add(other,true);
                Check(calls == 0 && favorites.Songs.Length == 0,"stale request ignored");
                await favorites.Add(first,true);
                Check(calls == 1 && favorites.Saved?.Confirmed == true && favorites.Saved.Player == "Lumi","player confirmation");
                await favorites.Add(first,false);
                Check(calls == 1 && favorites.Songs.Length == 1,"local-only switch and de-duplication");
                favorites.Select(other);
                await favorites.Add(other,true);
                Check(calls == 2 && favorites.Songs.Length == 2 && favorites.Saved?.Confirmed == false,"separate sources and fallback");
                var fresh = new SongFile(Preferences.Folder).Read();
                Check(fresh.SequenceEqual(favorites.Songs),"DPAPI roundtrip");
                var file = Path.Combine(Preferences.Folder,"favorites.dpapi");
                Check(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(first.Title),"no plaintext title");
                await favorites.Remove(fresh[0]);
                Check(calls == 2 && favorites.Saved == null && new SongFile(Preferences.Folder).Read().Length == 1,"remove locally only");
                var slow = other with { Title = "Slow" };
                favorites.Select(slow);
                var pending = favorites.Add(slow,true);
                await Task.Delay(80);
                favorites.Select(first);
                await pending;
                Check(favorites.Saved?.Confirmed == true && !favorites.Busy && favorites.Message.Length == 0,"cancel on song change");
                for (int i=0; i<3; i++)
                {
                    var item = other with { Title = i == 1 ? new string('W',90) : "Тестовая запись " + i };
                    favorites.Select(item);
                    await favorites.Add(item,false);
                }
                favorites.Select(null);
                panel.Invoke("favorites");
                await Task.Delay(800);
                Check(panel.Inside(new(panel.ActualWidth/2,310)),"favorites panel expands");
                Snapshot(panel,"favorites",350);
                panel.Invoke("laterSongs");
                await Task.Delay(120);
                Snapshot(panel,"favorites-last",350);
                panel.Invoke("forgetSong0");
                await Task.Delay(320);
                Check(favorites.Songs.Length == 4 && !favorites.Songs.Any(s=>s.Player=="Lumi"),"page actions target correct song");
                panel.Invoke("music");
                await Task.Delay(750);
                Check(!panel.Inside(new(panel.ActualWidth/2,260)),"back to player");
                result = 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); }
            finally { app.Shutdown(result); }
        };
        return app.Run();
    }
}
