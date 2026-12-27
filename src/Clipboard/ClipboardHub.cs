using System.Windows.Interop;

namespace DynamicNotch;

internal sealed class ClipboardHub : IDisposable
{
    readonly HwndSource source;
    readonly WinClipboard.Input clipboard;
    readonly nint hwnd;
    readonly Preferences p;
    readonly ClipStore store = new();
    readonly Timer maintenance;
    readonly SemaphoreSlim reader = new(1,1);
    CancellationTokenSource recording = new();
    WinClipboard.Options? options;
    ClipPolicy? policy;
    (bool enabled, bool privacy, bool locked, DateTime resume) mode;
    uint last;
    internal bool SelectionInProgress;
    bool listening, disposed, locked;
    int pending;
    (uint seq, nint foreground)? newest;
    public ClipItem[] Items { get; private set; } = [];
    public long Usage => store.Usage;
    public bool Paused => p.ClipResumeUtc > DateTime.UtcNow;
    bool Enabled => p.ClipHistory || p.ClipLive && p.ClipAlerts;
    public string Status => p.ClipPrivate ? T("Приватный режим", "Private mode")
        : Paused ? T("Пауза до ", "Paused until ") + p.ClipResumeUtc.ToLocalTime().ToString("HH:mm")
        : !Enabled ? T("История выключена", "History off")
        : !listening ? T("Запись недоступна", "Recording unavailable")
        : !p.ClipHistory ? T("Только уведомления","Banners only")
        : T("Запись включена", "Recording on");
    public event Action? Changed;
    public event Action<Notice>? Copied;
    public string Error { get; private set; } = "";
    public ClipboardHub(Preferences prefs, HwndSource input, WinClipboard.Input? clipboard = null)
    {
        p = prefs; source = input; hwnd = input.Handle;
        this.clipboard = clipboard ?? new();
        source.AddHook(Hook);
        maintenance = Pulse(1000, () => Configure(locked, true), true);
    }
    public void Configure(bool sessionLocked = false, bool force = false)
    {
        if (disposed) return;
        locked = sessionLocked;
        var next = ClipPolicy.From(p);
        var opt = Enabled && !locked && !p.ClipPrivate && !Paused
            ? new WinClipboard.Options(p.ClipText, p.ClipImages, p.ClipFiles, p.ClipExcluded) : null;
        var nextMode = (p.ClipHistory, p.ClipPrivate, locked, p.ClipResumeUtc);
        bool reset = options != opt || mode != nextMode || !listening && opt != null;
        bool update = reset || policy != next || force;
        mode = nextMode;
        if (!update) return;
        policy = next;
        if (reset)
        {
            recording.Cancel(); recording.Dispose(); recording = new(); newest = null;
            if (listening) WinClipboard.RemoveClipboardFormatListener(hwnd);
            options = opt;
            listening = opt != null && WinClipboard.AddClipboardFormatListener(hwnd);
            if (listening) last = clipboard.Sequence;
        }
        Changed?.Invoke();
        if (!locked && (p.ClipHistory || Items.Length > 0)) _ = Refresh();
        Schedule();
    }
    void Schedule()
    {
        maintenance.Stop();
        if (disposed) return;
        var now = DateTime.UtcNow;
        DateTime? next = Enabled && Paused ? p.ClipResumeUtc : null;
        if (!locked && p.ClipDays > 0 && Items.LastOrDefault(i => !i.Pin) is { } oldest)
        {
            var expiry = oldest.Utc.AddDays(p.ClipDays);
            if (!next.HasValue || expiry < next) next = expiry;
        }
        if (next.HasValue)
        {
            maintenance.Interval = TimeSpan.FromSeconds(Math.Clamp((next.Value - now).TotalSeconds + .25, 1, 86400));
            maintenance.Start();
        }
    }
    nint Hook(nint h, int message, nint wp, nint lp, ref bool handled)
    {
        if (message != 0x31D || SelectionInProgress || !listening || options == null || locked || disposed || p.ClipPrivate || !Enabled || Paused) return 0;
        var seq = clipboard.Sequence;
        if (seq != last)
        {
            last = seq;
            if (pending >= 4) newest = (seq, Native.Foreground);
            else _ = Capture(seq, Native.Foreground, options, recording.Token);
        }
        return 0;
    }
    async Task Capture(uint seq, nint foreground, WinClipboard.Options opt, CancellationToken token)
    {
        pending++;
        try
        {
            var stamp = DateTime.UtcNow;
            await reader.WaitAsync(token);
            Task<ClipStore.Result> write;
            try
            {
                bool save = p.ClipHistory;
                var clip = await Task.Run(() => clipboard.Snapshot(seq, opt, foreground, save, token), token);
                if (clip == null || token.IsCancellationRequested) return;
                // Render directly from this copy. Disk latency, retention and duplicates
                // must not decide whether a successful copy is visible.
                bool details = p.ClipAlerts && p.ClipPreview && !p.Private;
                var (info,thumb) = await Task.Run(() =>
                {
                    var meta = clip.Data.Describe(clip.Source, clip.Icon);
                    BitmapSource? image = null;
                    if (meta.Kind == ClipKind.Image && (details || save)) image = ClipData.Decode(clip.Data.Data,144);
                    if (details && meta is {Kind:ClipKind.Files, Count:1}) image = WinClipboard.TypeIcon(meta.Extra);
                    return (meta,image);
                }, token);
                token.ThrowIfCancellationRequested();
                if (p.ClipAlerts && seq == last)
                    Copied?.Invoke(Banner(info, details && p.ClipPreview && !p.Private, thumb, p.ClipTextPreview));
                if (!save || !p.ClipHistory) return;
                write = store.Save(ClipPolicy.From(p), clip.Data, token:token, timestamp:stamp, info:info, preview:thumb);
            }
            finally { reader.Release(); }
            // SQLite serializes writes independently. A large image must not
            // prevent reading the next copy while the encrypted write completes.
            var result = await write;
            if (!token.IsCancellationRequested) Apply(result);
        }
        catch (OperationCanceledException) { }
        catch { if (!token.IsCancellationRequested) Failure(); }
        finally
        {
            pending--;
            if (newest is { } queued && listening && options != null && !disposed)
            {
                newest = null;
                if (queued.seq == last) _ = Capture(queued.seq, queued.foreground, options, recording.Token);
            }
        }
    }
    internal static Notice Banner(ClipInfo info, bool preview, BitmapSource? thumb = null, bool showText = false)
    {
        var title = info.Kind == ClipKind.Code ? T("Код", "Code") : ClipData.TypeName(info);
        var icon = info.Kind switch { ClipKind.Link => "link", ClipKind.Image => "image", ClipKind.Files => "folder",
            ClipKind.Color => "color", ClipKind.Code => "code", _ => "file" };
        string detail = !preview ? "" : info.Kind switch
        {
            ClipKind.Image => info.Label, ClipKind.Link or ClipKind.Color => info.Extra,
            ClipKind.Files => info.Count > 1 ? T($"Файлов — {info.Count}", $"{info.Count} files") : info.Label,
            _ when showText && info.Label.Length > 0 => info.Label,
            _ => T($"Символов — {info.Count:N0}", $"{info.Count:N0} characters")
        };
        return new("clipboard", T("Скопировано","Copied") + " · " + title, detail, AppName:icon, Logo:preview ? thumb : null);
    }
    void Apply(ClipStore.Result result)
    {
        if (disposed) return;
        Items = result.Rows;
        Error = result.Skipped > 0 ? T($"Пропущено — {result.Skipped}. Проверьте лимиты и типы данных.", $"Skipped {result.Skipped}. Check limits and formats.") : "";
        Schedule(); Changed?.Invoke();
    }
    void Failure()
    {
        Error = T("Не удалось обработать запись. Проверьте доступ и размер.", "Unable to process item. Check access and size.");
        Changed?.Invoke();
    }
    async Task<bool> Update(Task<ClipStore.Result> task)
    {
        try { var result = await task; Apply(result); return result.Skipped == 0; }
        catch { Failure(); return false; }
    }
    public Task<bool> Refresh() => Update(store.Refresh(ClipPolicy.From(p)));
    public Task<bool> Delete(long[]? ids = null, bool pins = false) => Update(store.Delete(ClipPolicy.From(p), ids, pins));
    public Task<bool> Flag(long id, bool pin) => Update(store.Flag(ClipPolicy.From(p), id, pin));
    public Task<bool> Edit(long id, string text) => Update(store.Save(ClipPolicy.From(p), ClipData.FromText(text), edit:id));
    public Task<bool> Import(string path, CancellationToken token) => Update(store.Import(ClipPolicy.From(p), path, token));
    public Task<ClipData> Load(long id) => store.Load(id);
    public Task<HashSet<long>> Search(string text, CancellationToken token) => store.Search(text, token);
    public Task<BitmapSource?> Thumbnail(long id, CancellationToken token) => store.Thumbnail(id, token);
    public Task<uint> Write(ClipData data, bool plain, CancellationToken token) =>
        Task.Run(() => WinClipboard.Write(hwnd, data, plain, token), token);
    public void Dispose()
    {
        disposed = true; maintenance.Stop();
        recording.Cancel(); recording.Dispose();
        if (listening) WinClipboard.RemoveClipboardFormatListener(hwnd);
        source.RemoveHook(Hook);
    }
}
