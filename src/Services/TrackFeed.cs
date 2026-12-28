namespace DynamicNotch;

internal sealed record TrackSnapshot(TrackKey Key, Func<CancellationToken, Task<Images?>> Cover,
    string? Caption = null);

// Spotify Desktop can advance its timeline and window caption many seconds
// before publishing the corresponding SMTC title and thumbnail.
internal sealed class SpotifyTitles
{
    string? lastCaption, laggingCaption;
    TrackKey? lastReported, substitute;

    internal static bool Desktop(string id) =>
        id.Equals("Spotify.exe", StringComparison.OrdinalIgnoreCase) ||
        id.EndsWith(@"\Spotify.exe", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("SpotifyAB.SpotifyMusic_", StringComparison.OrdinalIgnoreCase) &&
            id.EndsWith("!Spotify", StringComparison.OrdinalIgnoreCase);

    internal static string? ReadCaption()
    {
        // Inspect only the desktop player's main window. Never inspect browser
        // tabs, send keystrokes, use network services or log window titles.
        var players = Process.GetProcessesByName("Spotify");
        try
        {
            string? found = null;
            foreach (var player in players)
            {
                string text;
                try { text = player.MainWindowTitle.Trim(); }
                catch (InvalidOperationException) { continue; }
                if (!text.Contains(" - ", StringComparison.Ordinal)) continue;
                if (found != null && found != text) return null;
                found = text;
            }
            return found;
        }
        finally { foreach (var player in players) player.Dispose(); }
    }

    internal TrackKey Resolve(TrackKey reported, string? caption)
    {
        if (!Desktop(reported.Source)) return reported;
        int split = caption?.IndexOf(" - ", StringComparison.Ordinal) ?? -1;
        if (split <= 0 || split + 3 >= caption!.Length)
        {
            // On pause Spotify can replace its caption with just its product name.
            if (lastReported == reported && substitute.HasValue) return substitute.Value;
            lastReported = reported;
            substitute = null;
            return reported;
        }
        var artist = caption[..split].Trim();
        var title = caption[(split + 3)..].Trim();
        bool matches = reported.Title.Length > 0 &&
            caption.EndsWith(" - " + reported.Title, StringComparison.OrdinalIgnoreCase) &&
            (reported.Artist.Length == 0 || caption.StartsWith(reported.Artist + " - ", StringComparison.OrdinalIgnoreCase) ||
             artist.Contains(reported.Artist, StringComparison.OrdinalIgnoreCase) ||
             reported.Artist.Contains(artist, StringComparison.OrdinalIgnoreCase));
        if (caption != lastCaption || matches) laggingCaption = null;
        else if (!substitute.HasValue && lastReported is { } previous && previous.Title != reported.Title)
            laggingCaption = caption; // SMTC changed first. Don't roll it back.
        lastCaption = caption;
        lastReported = reported;
        substitute = matches || caption == laggingCaption || artist.Length == 0 || title.Length == 0
            ? null : new TrackKey(reported.Source, title, artist, "");
        return substitute ?? reported;
    }
}

// All state changes run on the WPF dispatcher. The track identity is published
// before thumbnail I/O, and every new request supersedes older callbacks.
internal sealed class TrackFeed
{
    readonly Artwork artwork = new();
    readonly Timer confirm;
    SpotifyTitles spotify = new();
    int generation;
    long lastRead;
    bool waitingForPublisher, checking;
    public event Action? Changed;
    internal Func<CancellationToken, Task<TrackSnapshot?>>? Read;
    internal TrackKey? Key { get; private set; }
    internal Images? Image { get; private set; }
    internal CoverState State { get; private set; }
    internal bool UsingCaption => waitingForPublisher;
    internal bool Busy => artwork.Busy;

    internal TrackFeed() => confirm = Pulse(800, () =>
    {
        if (!Busy) Refresh(confirmLater: false);
    }, true);

    internal static bool CrossedBoundary(double oldPos, double oldLength, double pos, double length) =>
        oldPos > pos + 1 && pos <= 5 || oldLength > 0 && length > 0 && Math.Abs(oldLength - length) > .5;

    internal async void CheckIfDue(bool onOpen = false)
    {
        // Check only on real timeline activity or opening the panel. No idle poll.
        var age = Environment.TickCount64 - lastRead;
        var read = Read;
        if (read == null || checking || Busy || age < (onOpen ? 800 : waitingForPublisher ? 3500 : 12000)) return;
        int request = generation;
        lastRead = Environment.TickCount64;
        checking = true;
        try
        {
            var sample = await read(CancellationToken.None);
            if (request != generation || sample == null) return;
            var key = spotify.Resolve(sample.Key, sample.Caption);
            if (key != Key || waitingForPublisher != (key != sample.Key))
                Refresh(confirmLater: false, first: sample);
        }
        catch (Exception e) { Issue(e); }
        finally { if (request == generation) checking = false; }
    }

    internal void Reset(bool clear = false)
    {
        generation++;
        confirm.Stop();
        Read = null;
        if (clear) artwork.Clear(); else artwork.Cancel();
        spotify = new();
        Key = null; Image = null; State = CoverState.None;
        waitingForPublisher = checking = false;
    }

    internal async void Refresh(bool confirmLater = true, TrackSnapshot? first = null)
    {
        var read = Read;
        if (read == null) return;
        int request = ++generation;
        checking = false;
        if (confirmLater) confirm.Restart();
        try
        {
            await artwork.Refresh(async token =>
            {
                lastRead = Environment.TickCount64;
                var result = first ?? await read(token);
                first = null;
                token.ThrowIfCancellationRequested();
                if (result == null) return null;
                var key = spotify.Resolve(result.Key, result.Caption);
                waitingForPublisher = key != result.Key;
                if (key != Key)
                {
                    Key = key;
                    Image = artwork.Find(key);
                    State = Image != null ? CoverState.Cached : CoverState.Waiting;
                    Changed?.Invoke();
                    token.ThrowIfCancellationRequested();
                }
                // Never attach stale SMTC artwork to the title from Spotify.
                var art = waitingForPublisher ? null : await result.Cover(token);
                return (key, art);
            }, (key, art, state) =>
            {
                if (request != generation || Key != key) return;
                Image = art; State = state;
                Changed?.Invoke();
            });
        }
        catch (Exception e) { Issue(e); }
        finally
        {
            if (request == generation)
            {
                if (State == CoverState.Waiting) State = CoverState.Missing;
                Changed?.Invoke();
            }
        }
    }
}
