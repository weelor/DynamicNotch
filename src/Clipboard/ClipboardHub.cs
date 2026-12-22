using System.Windows.Interop;

namespace DynamicNotch;

internal sealed class ClipboardHub : IDisposable
{
    readonly HwndSource source;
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
    public string Status => !p.ClipHistory ? T("История выключена", "History off")
        : p.ClipPrivate ? T("Приватный режим", "Private mode")
        : Paused ? T("Пауза до ", "Paused until ") + p.ClipResumeUtc.ToLocalTime().ToString("HH:mm")
        : !listening ? T("Запись недоступна", "Recording unavailable")
        : T("Запись включена", "Recording on");
    public event Action? Changed;
    public event Action<Notice>? Copied;
    public string Error { get; private set; } = "";
    public ClipboardHub(Preferences prefs, HwndSource input)
    {
        p = prefs; source = input; hwnd = input.Handle;
        source.AddHook(Hook);
        maintenance = Pulse(1000, () => Configure(locked, true), true);
    }
    public void Configure(bool sessionLocked = false, bool force = false)
    {
        if (disposed) return;
        locked = sessionLocked;
        var next = ClipPolicy.From(p);
        var opt = p.ClipHistory && !locked && !p.ClipPrivate && !Paused
            ? new WinClipboard.Options(p.ClipText, p.ClipImages, p.ClipFiles, p.ClipExcluded) : null;
        var nextMode = (p.ClipHistory, p.ClipPrivate, locked, p.ClipResumeUtc);
        bool update = options != opt || policy != next || force || mode != nextMode;
        mode = nextMode;
        if (!update) return;
        policy = next;
        if (options != opt || !listening && opt != null)
        {
            recording.Cancel(); recording.Dispose(); recording = new(); newest = null;
            if (listening) WinClipboard.RemoveClipboardFormatListener(hwnd);
            options = opt;
            listening = opt != null && WinClipboard.AddClipboardFormatListener(hwnd);
            if (listening) last = WinClipboard.GetClipboardSequenceNumber();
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
        DateTime? next = p.ClipHistory && Paused ? p.ClipResumeUtc : null;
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
        if (message != 0x31D || SelectionInProgress || !listening || options == null || locked || disposed || p.ClipPrivate || !p.ClipHistory || Paused) return 0;
        var seq = WinClipboard.GetClipboardSequenceNumber();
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
            try
            {
                var clip = await Task.Run(() => WinClipboard.Read(seq, opt, foreground, token), token);
                if (clip == null || token.IsCancellationRequested) return;
                var result = await store.Save(ClipPolicy.From(p), clip.Data, clip.Source, clip.Icon, token:token, timestamp:stamp);
                if (token.IsCancellationRequested) return;
                Apply(result);
                if (p.ClipAlerts && result.Added is { } item)
                {
                    var thumb = p.ClipPreview && item.Info.Kind == ClipKind.Image ? await store.Thumbnail(item.Id, token) : null;
                    if (p.ClipPreview && item.Info is {Kind:ClipKind.Files, Count:1})
                        thumb = await Task.Run(() => WinClipboard.TypeIcon(item.Info.Extra), token);
                    if (!token.IsCancellationRequested && p.ClipAlerts && seq == last)
                        Copied?.Invoke(Banner(item.Info, p.ClipPreview && !p.Private, thumb));
                }
            }
            finally { reader.Release(); }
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
    internal static Notice Banner(ClipInfo info, bool preview, BitmapSource? thumb = null)
    {
        var title = info.Kind == ClipKind.Code ? T("Код", "Code") : ClipData.TypeName(info);
        var icon = info.Kind switch { ClipKind.Link => "link", ClipKind.Image => "image", ClipKind.Files => "folder",
            ClipKind.Color => "color", ClipKind.Code => "code", _ => "file" };
        string detail = !preview ? "" : info.Kind switch
        {
            ClipKind.Image => info.Label, ClipKind.Link or ClipKind.Color => info.Extra,
            ClipKind.Files => info.Count > 1 ? T($"Файлов — {info.Count}", $"{info.Count} files") : info.Label,
            _ => T($"Символов — {info.Count:N0}", $"{info.Count:N0} characters")
        };
        return new("clipboard", title, detail, AppName:icon, Logo:preview ? thumb : null);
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
