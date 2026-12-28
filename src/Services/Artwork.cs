namespace DynamicNotch;

internal readonly record struct TrackKey(string Source, string Title, string Artist, string Album)
{
    internal bool Chrome => Source.Contains("Chrome", StringComparison.OrdinalIgnoreCase);
    internal bool Cacheable => !string.IsNullOrWhiteSpace(Source) && !string.IsNullOrWhiteSpace(Title)
        && !string.IsNullOrWhiteSpace(Artist);
}

internal enum CoverState { None, Waiting, Ready, Cached, Missing, BrowserIcon, Syncing }

// Keep only small decoded images from this process. No network lookups or disk cache.
internal sealed class Artwork
{
    const int Capacity = 8;
    static readonly int[] Delays = [0, 600, 1600, 4000, 8000];
    readonly LinkedList<(TrackKey Key, Images Art)> recent = new();
    CancellationTokenSource? active;
    internal bool Busy => active != null;

    internal void Cancel()
    {
        var old = active;
        active = null;
        old?.Cancel();
    }

    internal void Clear() { Cancel(); recent.Clear(); }

    internal Images? Find(TrackKey key)
    {
        for (var node = recent.First; node != null; node = node.Next)
        {
            if (node.Value.Key != key) continue;
            recent.Remove(node);
            recent.AddFirst(node);
            return node.Value.Art;
        }
        return null;
    }

    void Remember(TrackKey key, Images art)
    {
        if (!key.Cacheable || art.Image.PixelHeight > 448 || art.Image.PixelWidth > 448) return;
        if (Find(key) != null) recent.RemoveFirst();
        recent.AddFirst((key, art));
        if (recent.Count > Capacity) recent.RemoveLast();
    }

    // Called on the dispatcher. A session change or new metadata supersedes all
    // outstanding reads, including ones whose WinRT provider ignores cancellation.
    internal async Task Refresh(
        Func<CancellationToken, Task<(TrackKey Key, Images? Art)?>> read,
        Action<TrackKey, Images?, CoverState> display)
    {
        Cancel();
        using var request = new CancellationTokenSource();
        active = request;
        var token = request.Token;
        try
        {
            foreach (int delay in Delays)
            {
                if (delay > 0) await Task.Delay(delay, token);
                (TrackKey Key, Images? Art)? result;
                try { result = await read(token); }
                catch (Exception e) when (!token.IsCancellationRequested)
                {
                    if (delay == 0) Issue(e);
                    continue;
                }
                if (token.IsCancellationRequested) return;
                if (result is not { } entry) continue;
                var (key, art) = entry;
                bool logo = art != null && key.Chrome && IsChromeIcon(art.Image);
                if (art != null && !logo)
                {
                    Remember(key, art);
                    display(key, art, CoverState.Ready);
                    return;
                }
                var cached = Find(key);
                var state = cached != null ? CoverState.Cached :
                    delay != Delays[^1] && key.Title.Length > 0 ? CoverState.Waiting :
                    logo ? CoverState.BrowserIcon : CoverState.Missing;
                display(key, cached, state);
                if (key.Title.Length == 0 || token.IsCancellationRequested) return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { if (active == request) active = null; }
    }

    // Chrome can provide its product icon as a valid SMTC bitmap. Match its
    // geometry as well as its colors, only for Chrome sessions.
    internal static bool IsChromeIcon(BitmapSource image)
    {
        int w = image.PixelWidth, h = image.PixelHeight;
        if (w < 16 || Math.Abs(w - h) > w / 20) return false;
        var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var sample = new byte[4];
        bool Match(double x, double y, char color)
        {
            pixels.CopyPixels(new Int32Rect((int)(x*w), (int)(y*h), 1, 1), sample, 4, 0);
            int b = sample[0], g = sample[1], r = sample[2];
            if (sample[3] < 160) return false;
            return color switch
            {
                'B' => b > 155 && b > r + 65 && b > g + 35,
                'R' => r > 165 && r > g + 75 && r > b + 65,
                'G' => g > 92 && g > r + 35 && g > b + 25,
                'Y' => r > 175 && g > 130 && b < 115 && r > g,
                _ => false
            };
        }
        if (!Match(.5, .5, 'B') || !Match(.45, .55, 'B')) return false;
        foreach (double radius in new[] { .34, .27, .21 })
        {
            int hits = 0;
            for (int i = 0; i < 3; i++)
            {
                double angle = (i - 1) * .35;
                foreach (char c in "RYG")
                {
                    if (Match(.5 + radius * Math.Sin(angle), .5 - radius * Math.Cos(angle), c)) hits++;
                    angle += 2 * Math.PI / 3;
                }
            }
            if (hits >= 8) return true;
        }
        return false;
    }
}
