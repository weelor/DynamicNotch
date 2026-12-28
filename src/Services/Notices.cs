using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace DynamicNotch;

internal record Notice(string Icon, string Title, string Detail = "", double Value = -1,
    uint? Id = null, string AppName = "", string AppId = "", string When = "", ImageSource? Logo = null)
{
    internal bool Toast => Id.HasValue;
    internal bool Telegram => Toast && (AppId.Equals("Telegram.TelegramDesktop", StringComparison.OrdinalIgnoreCase)
        || AppId.StartsWith("TelegramMessengerLLP.TelegramDesktop_", StringComparison.OrdinalIgnoreCase));
    internal DateTimeOffset? Created { get; init; }
}

internal sealed class Notices(Preferences prefs) : IDisposable
{
    UserNotificationListener? listener;
    bool subscribed, scanning, scanAgain;
    Timer? scan, immediate, followUp;
    NotificationSignal? signal;
    Dictionary<uint, DateTimeOffset>? known;
    readonly Dictionary<string, ImageSource> logos = new(StringComparer.OrdinalIgnoreCase);
    bool eventUnavailable;
    int generation;
    readonly HashSet<uint> pending = [];
    public event Action<Notice>? Received;
    public event Action<Notice, ImageSource>? IconReady;
    public event Action<uint>? Removed;
    // Permission to read Notification Center and Windows allowing apps to post
    // are independent. Query the delivery switch without sending a notification.
    internal static NotificationSetting? WindowsSetting()
    {
        try
        {
            var notifier = Launch.Packaged ? ToastNotificationManager.CreateToastNotifier()
                : ToastNotificationManager.CreateToastNotifier("DynamicNotch.Notifications");
            return notifier.Setting;
        }
        catch
        {
            // Unpackaged desktop processes can return ERROR_NOT_FOUND for their
            // own unregistered sender ID even when global delivery is enabled.
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\PushNotifications");
                return key?.GetValue("ToastEnabled") switch
                {
                    0 => NotificationSetting.DisabledForUser,
                    1 => NotificationSetting.Enabled,
                    _ => null
                };
            }
            catch { return null; }
        }
    }

    internal static string DeliveryStatus(NotificationSetting? setting) => setting switch
    {
        NotificationSetting.DisabledForUser => T("Выключены для всех приложений. Включите «Уведомления» в параметрах Windows.", "Off for all apps. Turn on Notifications in Windows Settings."),
        NotificationSetting.DisabledByGroupPolicy => T("Заблокированы политикой Windows.", "Blocked by Windows policy."),
        NotificationSetting.Enabled => T("Общий переключатель включён. Проверьте нужные приложения в списке Windows.", "The main switch is on. Check individual apps in Windows Settings."),
        _ => T("Проверьте общий переключатель и нужные приложения в параметрах Windows.", "Check the main switch and individual apps in Windows Settings.")
    };

    public string Status
    {
        get
        {
            try
            {
                if (listener?.GetAccessStatus() == UserNotificationListenerAccessStatus.Denied)
                    return T("Доступ отозван в Windows", "Access revoked in Windows");
                if (scan != null) return signal?.Armed == true
                    ? T("Есть доступ · По сигналу Windows", "Access granted · Windows signal")
                    : T("Есть доступ · Быстрая проверка", "Access granted · Fast checks");
                if (subscribed) return T("Есть доступ · События Windows", "Access granted · Windows events");
                if (eventUnavailable) return T("Windows не дала доступ", "Access unavailable");
                if (!Launch.Packaged && !prefs.Toasts) return T("Требуется доступ к тексту", "Message access required");
                return UserNotificationListener.Current.GetAccessStatus() switch
                {
                    UserNotificationListenerAccessStatus.Allowed => T("Доступ разрешён", "Access granted"),
                    UserNotificationListenerAccessStatus.Denied => T("Запрещено в Windows", "Denied in Windows"),
                    _ => T("Требуется разрешение", "Permission required")
                };
            }
            catch { return T("Служба недоступна", "Service unavailable"); }
        }
    }
    public async Task<bool> Start(bool request)
    {
        if (subscribed || scan != null) return true;
        eventUnavailable = false;
        int token = ++generation;
        try
        {
            var l = UserNotificationListener.Current;
            var status = request ? await l.RequestAccessAsync() : l.GetAccessStatus();
            if (token != generation || status != UserNotificationListenerAccessStatus.Allowed)
            {
                eventUnavailable = true; return false;
            }
            listener = l;
            try
            {
                l.NotificationChanged += Changed;
                subscribed = true;
            }
            catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Certain desktop configurations allow read access but not event registration.
                // Seed only IDs and creation times. Never replay old messages.
                var initial = await l.GetNotificationsAsync(NotificationKinds.Toast);
                if (token != generation) return false;
                known = initial.ToDictionary(n => n.Id, n => n.CreationTime);
                immediate = Pulse(32, Check, true);
                followUp = Pulse(200, Check, true);
                signal = NotificationSignal.Start(() =>
                {
                    if (token != generation) return;
                    // Coalesce bursts. The sender timestamp can change just
                    // before the new notification becomes readable.
                    if (!immediate.IsEnabled) immediate.Start();
                    followUp.Restart();
                });
                scan = Pulse(signal == null ? 450 : 900, Check);
                scan.Start();
                Check();
            }
            return true;
        }
        catch (Exception e) { eventUnavailable = true; Issue(e); return false; }
    }
    async void Check()
    {
        if (listener == null || known == null) return;
        if (scanning) { scanAgain = true; return; }
        scanning = true;
        var token = generation;
        try
        {
            if (listener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed)
            {
                Dispose(); eventUnavailable = true; return;
            }
            var entries = await listener.GetNotificationsAsync(NotificationKinds.Toast);
            if (token != generation || known == null) return;
            var ids = entries.ToDictionary(n => n.Id, n => n.CreationTime);
            foreach (var (id, created) in known)
                if (!ids.TryGetValue(id, out var stamp) || stamp != created) Removed?.Invoke(id);
            foreach (var entry in entries.OrderBy(item => item.CreationTime))
            {
                if ((!known.TryGetValue(entry.Id, out var old) || old != entry.CreationTime)
                    && pending.Add(entry.Id)) Read(entry.Id, token, entry);
            }
            known = ids;
        }
        catch (Exception e)
        {
            // A transient failure must not permanently silence the feed.
            if (token == generation) Issue(e);
        }
        finally
        {
            if (token == generation)
            {
                scanning = false;
                if (scanAgain) { scanAgain = false; immediate?.Start(); }
            }
        }
    }
    void Changed(UserNotificationListener sender, UserNotificationChangedEventArgs args) => Post(() =>
    {
        if (!subscribed || sender != listener) return;
        uint id = args.UserNotificationId;
        if (args.ChangeKind == UserNotificationChangedKind.Removed) { pending.Remove(id); Removed?.Invoke(id); }
        else if (pending.Add(id)) Read(id, generation);
    });
    void Read(uint id, int token, UserNotification? snapshot = null)
    {
        try
        {
            if (listener == null || listener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed) return;
            var n = snapshot ?? listener.GetNotification(id);
            if (n == null) return;
            var app = n.AppInfo?.DisplayInfo;
            string name = app?.DisplayName ?? T("Уведомление", "Notification"), appid = n.AppInfo?.AppUserModelId ?? "";
            if (prefs.Excluded(name, appid)) return;
            var visual = n.Notification?.Visual;
            var binding = visual?.GetBinding(KnownNotificationBindings.ToastGeneric)
                ?? visual?.Bindings.FirstOrDefault();
            var text = prefs.Private ? [] : binding?.GetTextElements().Select(elem => (elem.Text ?? "").Trim()).Where(s => s.Length > 0).ToArray() ?? [];
            string title = text.FirstOrDefault() ?? name;
            string detail = string.Join(" · ", text.Skip(1));
            if (token != generation || !prefs.Toasts) return;
            logos.TryGetValue(appid, out var icon);
            var notice = new Notice("bell", title, detail, -1, id, name, appid,
                n.CreationTime.LocalDateTime.ToString("HH:mm"), icon) { Created = n.CreationTime };
            Received?.Invoke(notice);
            if (icon == null && app != null) LoadIcon(notice, app, token);
        }
        catch (Exception e) { Issue(e); }
        finally { if (token == generation) pending.Remove(id); }
    }
    async void LoadIcon(Notice notice, Windows.ApplicationModel.AppDisplayInfo app, int token)
    {
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (generation != token) return;
            var icon = (await Images.Load(app.GetLogo(new Windows.Foundation.Size(64, 64))))?.Image;
            if (token != generation || icon == null || !prefs.Toasts) return;
            if (notice.AppId.Length > 0)
            {
                if (logos.Count >= 24) logos.Clear();
                logos[notice.AppId] = icon;
            }
            IconReady?.Invoke(notice, icon);
        }
        catch (Exception e) { Issue(e); }
    }
    public void Dismiss(uint id) => Safely(() => { if (listener?.GetAccessStatus() == UserNotificationListenerAccessStatus.Allowed) listener.RemoveNotification(id); });
    public void Dispose()
    {
        generation++;
        if (subscribed && listener != null) Safely(() => listener.NotificationChanged -= Changed);
        scan?.Stop(); scan = null; known = null;
        immediate?.Stop(); immediate = null;
        followUp?.Stop(); followUp = null;
        signal?.Dispose(); signal = null;
        scanning = scanAgain = false;
        logos.Clear();
        subscribed = false; listener = null; pending.Clear();
    }
}

internal sealed class BannerQueue
{
    readonly Queue<Notice> queue = new();
    readonly Timer expiry, forgetCopy;
    Notice? waitingCopy;
    readonly Preferences prefs;
    internal Notice? Active { get; private set; }
    internal DateTime? LastShown { get; private set; }
    internal int? LastDelayMs { get; private set; }
    bool rendered, deferred;
    internal void Defer(bool value)
    {
        if (value == deferred) return;
        deferred = value;
        if (Active?.Toast != true) return;
        if (value) expiry.Stop(); else expiry.Restart();
    }
    internal bool MarkRendered()
    {
        if (rendered || Active?.Toast != true) return false;
        rendered = true;
        LastShown = DateTime.Now;
        LastDelayMs = Active.Created is { } created
            ? (int)Math.Clamp((DateTimeOffset.UtcNow - created).TotalMilliseconds, 0, int.MaxValue) : null;
        return true;
    }
    public event Action? Changed;
    public BannerQueue(Preferences p)
    {
        prefs = p;
        expiry = Pulse(1000, Next, true);
        forgetCopy = Pulse(5000, () => waitingCopy = null, true);
    }
    public void DiscardCopy()
    {
        forgetCopy.Stop(); waitingCopy = null;
        if (Active?.Icon == "clipboard") Next();
    }
    public void Push(Notice n)
    {
        if (n.Icon == "clipboard" && Active is { Icon: not "clipboard" })
        {
            // Let the current event finish. Keep only the most recent copy briefly.
            waitingCopy = n;
            forgetCopy.Restart();
            return;
        }
        if (n.Toast && (Active?.Id == n.Id || queue.Any(q => q.Id == n.Id))) return;
        if (n.Telegram)
        {
            // Keep the latest Telegram alert in a burst. Windows retains the
            // originals. Never interrupt an alarm or replay stale chat banners.
            int count = queue.Count;
            while (count-- > 0) { var old = queue.Dequeue(); if (!old.Telegram) queue.Enqueue(old); }
            if (Active?.Icon != "alarm")
            {
                if (!rendered && Active?.Toast == true && !Active.Telegram && queue.Count < 32) queue.Enqueue(Active);
                Show(n);
                return;
            }
        }
        if (Active != null && (Active.Toast || Active.Icon == "alarm") && n.Icon != "alarm")
        {
            if (n.Toast) { if (queue.Count >= 32) queue.Dequeue(); queue.Enqueue(n); }
            return;
        }
        if (Active?.Toast == true) queue.Enqueue(Active);
        Show(n);
    }
    public void SetIcon(Notice notice, ImageSource icon)
    {
        if (ReferenceEquals(Active, notice))
        {
            Active = notice with { Logo = icon };
            Changed?.Invoke();
            return;
        }
        int count = queue.Count;
        while (count-- > 0)
        {
            var item = queue.Dequeue();
            queue.Enqueue(ReferenceEquals(item, notice) ? item with { Logo = icon } : item);
        }
    }
    void Show(Notice? n)
    {
        expiry.Stop();
        Active = n;
        rendered = false;
        if (n != null)
        {
            expiry.Interval = TimeSpan.FromSeconds(n.Toast ? prefs.Seconds : n.Icon == "alarm" ? 6 : n.Icon == "clipboard" ? prefs.ClipSeconds : 1.75);
            if (!deferred || !n.Toast) expiry.Start();
        }
        Changed?.Invoke();
    }
    public void Next()
    {
        if (queue.TryDequeue(out var n)) { Show(n); return; }
        var copy = waitingCopy;
        waitingCopy = null; forgetCopy.Stop();
        Show(copy);
    }
    public void Remove(uint id)
    {
        int count = queue.Count;
        while (count-- > 0) { var n = queue.Dequeue(); if (n.Id != id) queue.Enqueue(n); }
        if (Active?.Id == id) Next();
    }
    public void Clear() { queue.Clear(); forgetCopy.Stop(); waitingCopy = null; Show(null); }
}
