using Windows.Media.Control;
using Windows.Storage.Streams;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace DynamicNotch;

internal sealed class Player : IDisposable
{
    Manager? manager;
    Session? session, preferred;
    Session[] observed = [];
    readonly TrackFeed feed = new();
    public CoverState CoverStatus => feed.UsingCaption && feed.Image == null ? CoverState.Syncing : feed.State;
    public bool CanRefresh => session != null && enabled && !feed.Busy;
    bool enabled, busy;
    public event Action? Changed;
    public Player() => feed.Changed += () => Changed?.Invoke();
    public string Title => feed.Key?.Title ?? "";
    internal TrackKey? Track => Present ? feed.Key : null;
    public string Artist => feed.Key?.Artist ?? "";
    public ImageSource? Art => feed.Image?.Image;
    public ImageSource? Blur => feed.Image?.Blur;
    public Color Accent => feed.Image?.Accent ?? Images.Default;
    public bool Present => enabled && session != null && Title.Length > 0;
    public bool Playing, CanSeek, CanBack, CanNext, CanPause;
    public double Start, Duration, Position, Rate = 1;
    public DateTimeOffset Stamp;
    public double Current => Math.Clamp(Position + (Playing ? (DateTimeOffset.UtcNow - Stamp).TotalSeconds * Rate : 0), 0, Duration);
    public async void Enable(bool value)
    {
        if (enabled == value) return;
        enabled = value;
        if (!value) { Dispose(); return; }
        if (busy) return;
        busy = true;
        try
        {
            var m = await Manager.RequestAsync();
            if (!enabled) return;
            manager = m;
            m.CurrentSessionChanged += Selected;
            m.SessionsChanged += Sessions;
            Observe();
        }
        catch (Exception e) { Issue(e); enabled = false; }
        finally { busy = false; }
    }
    void Sessions(Manager sender, SessionsChangedEventArgs args) => Post(Observe);
    void Selected(Manager sender, CurrentSessionChangedEventArgs args) => Post(Observe);
    void Observe()
    {
        // GetCurrentSession and GetSessions can return different projections of
        // one player. Keep the system object for controls whenever it is playing.
        var current = manager?.GetCurrentSession();
        var next = manager?.GetSessions().ToList() ?? [];
        if (current != null && !next.Contains(current)) next.Add(current);
        foreach (var old in observed.Except(next))
            Safely(() => old.PlaybackInfoChanged -= Playback);
        foreach (var item in next.Except(observed))
            Safely(() => item.PlaybackInfoChanged += Playback);
        preferred = current;
        observed = next.ToArray();
        Select();
    }
    internal static T? Choose<T>(T? current, T? previous, IReadOnlyList<T> candidates, Func<T, bool> playing) where T : class
    {
        if (current != null && playing(current)) return current;
        if (previous != null && candidates.Contains(previous) && playing(previous)) return previous;
        return candidates.FirstOrDefault(playing) ?? current ?? candidates.FirstOrDefault();
    }
    static bool IsPlaying(Session source)
    {
        try { return source.GetPlaybackInfo()?.PlaybackStatus == Status.Playing; }
        catch (Exception e) { Issue(e); return false; }
    }
    void Select()
    {
        var next = Choose(preferred, session, observed, IsPlaying);
        if (next == session) { Update(); return; }
        if (session != null)
        {
            Safely(() => session.MediaPropertiesChanged -= Metadata);
            Safely(() => session.TimelinePropertiesChanged -= Timeline);
        }
        session = next;
        feed.Reset();
        Playing = CanSeek = CanPause = CanBack = CanNext = false;
        Start = Duration = Position = 0;
        if (next != null)
        {
            Safely(() => next.MediaPropertiesChanged += Metadata);
            Safely(() => next.TimelinePropertiesChanged += Timeline);
            feed.Read = token => ReadTrack(next, token);
            Update(initial: true);
            ReadMeta();
        }
        else Changed?.Invoke();
    }
    void Metadata(Session sender, MediaPropertiesChangedEventArgs args) => Post(() => { if (sender == session) ReadMeta(); });
    void Playback(Session sender, PlaybackInfoChangedEventArgs args) => Post(Select);
    void Timeline(Session sender, TimelinePropertiesChangedEventArgs args) => Post(() => { if (sender == session) Update(); });
    void Update(bool initial = false)
    {
        if (session == null) return;
        var info = session.GetPlaybackInfo();
        var c = info?.Controls;
        // A newly announced session can exist before its playback and timeline data.
        if (info == null || c == null)
        {
            CanBack = CanNext = CanPause = CanSeek = Playing = false;
            Changed?.Invoke();
            return;
        }
        bool resumed = !Playing && info.PlaybackStatus == Status.Playing;
        Playing = info.PlaybackStatus == Status.Playing;
        Rate = info.PlaybackRate ?? 1;
        CanBack = c.IsPreviousEnabled; CanNext = c.IsNextEnabled;
        CanPause = c.IsPlayPauseToggleEnabled || (Playing ? c.IsPauseEnabled : c.IsPlayEnabled);
        var time = session.GetTimelineProperties();
        if (time == null)
        {
            Start = Duration = Position = 0;
            CanSeek = false;
            if (!initial && resumed) ReadMeta();
            Changed?.Invoke();
            return;
        }
        double lastPosition = Position, lastDuration = Duration;
        Start = time.StartTime.TotalSeconds;
        Duration = Math.Max(0, time.EndTime.TotalSeconds - Start);
        Position = time.Position.TotalSeconds - Start;
        CanSeek = c.IsPlaybackPositionEnabled && Duration > 0;
        Stamp = time.LastUpdatedTime;
        if (Stamp.Year < 2000 || Stamp > DateTimeOffset.UtcNow) Stamp = DateTimeOffset.UtcNow;
        if (!initial)
        {
            if (resumed || TrackFeed.CrossedBoundary(lastPosition, lastDuration, Position, Duration)) ReadMeta();
            else if (Playing) feed.CheckIfDue();
        }
        Changed?.Invoke();
    }
    internal void ReadMeta() => feed.Refresh();
    internal void CheckTrack() => feed.CheckIfDue(onOpen: true);
    async Task<TrackSnapshot?> ReadTrack(Session source, CancellationToken token)
    {
        var id = source.SourceAppUserModelId ?? "";
        var item = await source.TryGetMediaPropertiesAsync().AsTask(token).WaitAsync(TimeSpan.FromSeconds(4), token);
        string? caption = null;
        if (Playing && SpotifyTitles.Desktop(id))
        {
            try { caption = await Task.Run(SpotifyTitles.ReadCaption, token); }
            catch (Exception e) when (!token.IsCancellationRequested) { Issue(e); }
        }
        if (item == null && caption == null) return null;
        var artist = string.IsNullOrEmpty(item?.Artist) ? item?.AlbumArtist ?? "" : item.Artist;
        var key = new TrackKey(id, item?.Title ?? "", artist, item?.AlbumTitle ?? "");
        return new(key, t => Images.Load(item?.Thumbnail, t), caption);
    }
    public async void Command(string button, double ratio = 0)
    {
        try
        {
            var s = session;
            if (s == null) return;
            switch (button)
            {
                case "prev" when CanBack:
                case "next" when CanNext:
                    bool skipped = button == "prev" ? await s.TrySkipPreviousAsync() : await s.TrySkipNextAsync();
                    if (skipped && s == session) ReadMeta();
                    break;
                case "play" when CanPause:
                    if (s.GetPlaybackInfo()?.Controls?.IsPlayPauseToggleEnabled == true) await s.TryTogglePlayPauseAsync();
                    else if (Playing) await s.TryPauseAsync(); else await s.TryPlayAsync();
                    break;
                case "seek" when CanSeek:
                    double pos = Math.Clamp(ratio, 0, 1) * Duration;
                    if (await s.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(Start + pos).Ticks) && s == session)
                    {
                        Position = pos; Stamp = DateTimeOffset.UtcNow; Changed?.Invoke();
                    }
                    break;
            }
        }
        catch (Exception e) { Issue(e); }
    }
    public void Dispose()
    {
        enabled = false;
        feed.Reset(clear: true);
        if (manager != null)
        {
            Safely(() => manager.CurrentSessionChanged -= Selected);
            Safely(() => manager.SessionsChanged -= Sessions);
            manager = null;
        }
        Observe();
    }
}

internal record Images(BitmapSource Image, Color Accent, BitmapSource Blur)
{
    public static Color Default => Color.FromRgb(153, 196, 255);
    public static async Task<Images?> Load(IRandomAccessStreamReference? source, CancellationToken token = default)
    {
        if (source == null) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            using var stream = await source.OpenReadAsync().AsTask(timeout.Token).WaitAsync(timeout.Token);
            if (stream.Size is 0 or > 16777216) return null;
            using var data = stream.AsStreamForRead();
            using var memory = new MemoryStream();
            await data.CopyToAsync(memory, timeout.Token);
            return await Task.Run(() => Decode(memory), timeout.Token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception e) { Issue(e); return null; }
    }
    static Images Decode(Stream data)
    {
        data.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = 224; bitmap.StreamSource = data; bitmap.EndInit(); bitmap.Freeze();
        var tiny = new TransformedBitmap(bitmap, new ScaleTransform(10d / bitmap.PixelWidth, 10d / bitmap.PixelHeight));
        var b = new FormatConvertedBitmap(tiny, PixelFormats.Bgra32, null, 0);
        int w = b.PixelWidth, h = b.PixelHeight;
        byte[] raw = new byte[w * h * 4], blur = new byte[raw.Length];
        b.CopyPixels(raw, 4 * w, 0);
        Color color = Default;
        double best = -1;
        // A tiny box-filtered texture is upscaled with bilinear interpolation at draw time.
        for (int i = 0; i < raw.Length; i += 4)
        {
            int red = raw[i + 2], green = raw[i + 1], blue = raw[i], max = Math.Max(red, Math.Max(green, blue));
            double score = (max - Math.Min(red, Math.Min(green, blue))) * .85 + max * .15;
            if (score > best && max > 20)
            {
                best = score;
                byte Channel(int value) => (byte)(92 + 163 * value / max);
                color = Color.FromRgb(Channel(red), Channel(green), Channel(blue));
            }
            int x = i / 4 % w, y = i / 4 / w;
            for (int c = 0; c < 3; c++)
            {
                int sum = 0;
                for (int u = -2; u <= 2; u++) for (int v = -2; v <= 2; v++)
                    sum += raw[4 * (Math.Clamp(y + u, 0, h - 1) * w + Math.Clamp(x + v, 0, w - 1)) + c];
                blur[i + c] = (byte)(sum / 25);
            }
            blur[i + 3] = 255;
        }
        var texture = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, blur, w * 4);
        texture.Freeze();
        // Detach cached pixels from the original encoded stream.
        if (bitmap.PixelHeight > 448) return new(bitmap, color, texture);
        var pixels = new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0);
        int stride = pixels.PixelWidth * 4;
        byte[] copy = new byte[stride * pixels.PixelHeight];
        pixels.CopyPixels(copy, stride, 0);
        var detached = BitmapSource.Create(pixels.PixelWidth, pixels.PixelHeight, 96, 96, pixels.Format, null, copy, stride);
        detached.Freeze();
        return new(detached, color, texture);
    }
}
