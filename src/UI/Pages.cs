using Windows.ApplicationModel;
using System.Windows.Automation;
namespace DynamicNotch;

internal sealed partial class Settings
{
    void General()
    {
        Preview(); Group();
        if (Launch.Packaged) PackagedStartup();
        else Switch(T("Запускать при входе в Windows", "Launch at sign-in"), Launch.Auto, v => Launch.Auto = v);
        Switch(T("Мини-панель при наведении", "Compact preview on hover"), P.Hover, v => P.Hover = v);
        Switch(T("Показывать поверх игр и видео", "Show over games and videos"), !P.HideFull, v => P.HideFull = !v,
            T("Если островок не виден, выберите в игре «Окно без рамки».", "If the island is hidden, try borderless windowed mode in the game."));
        Group();
        var monitors = Forms.Screen.AllScreens;
        string[] labels = [T("Основной", "Primary"), T("Все мониторы", "All displays"), .. monitors.Select((s, i) => $"{i + 1}   ·   {s.Bounds.Width} × {s.Bounds.Height}")];
        int idx = P.Monitor == "*" ? 1 : P.Monitor == "" ? 0 : Array.FindIndex(monitors, s => s.DeviceName == P.Monitor) + 2;
        if (idx == 1 && P.Monitor != "*") idx = 0;
        Choice(T("Монитор", "Display"), labels, idx, v => { P.Monitor = v == 0 ? "" : v == 1 ? "*" : monitors[v - 2].DeviceName; app.Changed(monitors: true); });
        Choice(T("Язык интерфейса", "Language"), ["Русский", "English"], English ? 1 : 0, v => { P.EnglishUI = v == 1; English = P.EnglishUI; Page(page); });
        Note(T("Щёлкните правой кнопкой по островку или значку в трее, чтобы открыть меню.", "Right-click the island or tray icon to open the menu."));
    }
    async void PackagedStartup()
    {
        var box = new CheckBox { IsEnabled = false };
        Row(T("Запускать при входе в Windows", "Launch at sign-in"), box);
        try
        {
            var task = await StartupTask.GetAsync("DynamicNotchStartup");
            void Status()
            {
                box.IsChecked = task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
                box.IsEnabled = task.State is StartupTaskState.Enabled or StartupTaskState.Disabled;
                box.ToolTip = task.State.ToString();
            }
            Status();
            box.Click += async (_, _) =>
            {
                try { if (box.IsChecked == true) await task.RequestEnableAsync(); else task.Disable(); }
                catch (Exception e) { Issue(e); }
                Status();
            };
        }
        catch (Exception e) { Issue(e); }
    }
    void Appearance()
    {
        Group();
        Choice(T("Форма", "Shape"), ["Notch", "Island"], P.Island ? 1 : 0, i => P.Island = i == 1);
        Range(T("Ширина", "Width"), 140, 380, 2, P.Width, v => P.Width = v);
        Range(T("Высота", "Height"), 28, 64, 1, P.Height, v => P.Height = v);
        Range(T("Скругление", "Radius"), 6, 36, 1, P.Radius, v => P.Radius = v);
        Range(T("Отступ сверху", "Top margin"), 0, 100, 1, P.Gap, v => P.Gap = v);
        Range(T("Непрозрачность", "Opacity"), 45, 100, 1, P.Alpha * 100, v => P.Alpha = v * .01, "%");
        var palette = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (string hex in new[] { "#000000", "#1B1B20", "#122236", "#2A1D3D", "#12312D", "#371B27" })
        {
            var b = Click("", () => { P.Tint = hex; app.Changed(); Page(page); });
            b.ToolTip = hex; b.Width = b.Height = 26; b.Margin = new(3); b.Padding = new(0); b.Background = Paint(hex);
            if (P.Tint == hex) b.Content = new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = Brushes.White };
            Add(palette, b);
        }
        var pick = Click(Glyph("plus", Dark, 16), () =>
        {
            using var dialog = new Forms.ColorDialog { FullOpen = true, Color = System.Drawing.ColorTranslator.FromHtml(P.Tint) };
            if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
            var color = dialog.Color;
            P.Tint = $"#{color.R:X2}{color.G:X2}{color.B:X2}"; app.Changed(); Page(page);
        });
        pick.Padding = new(6); pick.Margin = new(6, 0, 0, 0); Add(palette, pick);
        Row(T("Цвет", "Color"), palette);
        Group();
        Choice(T("В режиме ожидания", "While idle"), [T("Часы", "Clock"), T("Пустая форма", "Empty shape"), T("Тонкая полоска", "Thin handle")], P.Idle, v => P.Idle = v);
        Note(T("Размеры заданы в единицах Windows с учётом масштаба. У Island есть базовый отступ 10.", "Sizes follow Windows display scaling. Island includes a 10-unit margin."));
    }
    void Motion()
    {
        Group();
        Switch(T("Плавные переходы", "Animate transitions"), P.Motion, v => P.Motion = v);
        Range(T("Скорость", "Speed"), .4, 2.2, .05, P.Speed, v => P.Speed = v, "×");
        Range(T("Упругость", "Bounce"), 0, 100, 1, P.Bounce * 100, v => P.Bounce = v * .01, "%");
        Group();
        Row(T("Проверить движение", "Try motion"), Click(T("Развернуть / свернуть", "Toggle island"), () => app.Key(1), true));
        Note(T("Анимация синхронизируется с кадрами WPF. Частоту обновления экрана задаёт Windows.", "Motion follows WPF rendering. Set display refresh rate in Windows."));
    }
    void MusicPage()
    {
        Group();
        Switch(T("Системный плеер", "System media player"), P.Media, v => P.Media = v, "GSMTC");
        var reload = Click(T("Обновить", "Refresh"), () => { app.Music.ReadMeta(); RefreshCoverStatus(); });
        var status = Row(T("Обложка трека", "Track artwork"), reload, "…")!;
        refreshStatus = () =>
        {
            reload.IsEnabled = app.Music.CanRefresh;
            status.Text = app.Music.CoverStatus switch
            {
                CoverState.Ready => T("Получена от Windows", "Received from Windows"),
                CoverState.Cached => T("Из памяти для этого трека", "Cached for this track"),
                CoverState.Waiting => T("Ждём обложку от плеера…", "Waiting for artwork…"),
                CoverState.Syncing => T("Название из Spotify · ждём обложку", "Title from Spotify · awaiting artwork"),
                CoverState.BrowserIcon => T("Браузер передал только свой значок", "The browser supplied its own icon"),
                CoverState.Missing => T("Обложка недоступна", "No artwork available"),
                _ => T("Нет активного трека", "No active track")
            };
        };
        refreshStatus();
        Switch(T("Фон из обложки", "Artwork backdrop"), P.CoverGlow, v => P.CoverGlow = v);
        Switch(T("Громкость колёсиком мыши", "Mouse wheel volume"), P.Wheel, v => P.Wheel = v);
        Switch(T("Добавлять также в плеер", "Also save in player"), P.SaveInPlayer, v => P.SaveInPlayer = v);
        Note(T("Сердце сохраняет название и исполнителя в чёлке. Если кнопка плеера доступна, трек добавится и туда. Удаление из чёлки не затрагивает плеер.",
            "The heart saves the title and artist locally. When available, it also uses the player’s save button. Removing a local entry leaves the player’s library intact."));
        Group(T("Визуализатор", "Visualizer"));
        Switch(T("Анализ звука", "Analyze playback"), P.Spectrum, v => P.Spectrum = v, "WASAPI Loopback");
        Choice(T("Стиль", "Style"), [T("Волна", "Wave"), T("Точки", "Dots"), T("Спектр", "Spectrum")], P.Style, i => P.Style = i);
        Note(T("Обрабатывается общий звук устройства вывода. Программа не записывает звук на диск. Доступность перемотки зависит от плеера.", "The visualizer analyzes the output mix locally. No audio is saved. Seeking depends on the player."));
    }
    void Notifications()
    {
        Group();
        var openWindows = Click(T("Открыть", "Open"), () => Launch.Open("ms-settings:notifications"));
        var delivery = Row(T("Уведомления Windows", "Windows notifications"), openWindows, "…")!;
        var b = Click(P.Toasts ? T("Отключить", "Turn off") : T("Разрешить", "Allow"), () => { }, !P.Toasts);
        b.Click += async (_, _) =>
        {
            b.IsEnabled = false;
            if (P.Toasts) { P.Toasts = false; app.Feed.Dispose(); }
            else P.Toasts = await app.Feed.Start(true);
            app.Changed(privacy: true); if (page == 4) Page(page);
        };
        var listener = Row(T("Показывать на островке", "Show on island"), b, "…")!;
        refreshStatus = () =>
        {
            var setting = Notices.WindowsSetting();
            bool blocked = setting is Windows.UI.Notifications.NotificationSetting.DisabledForUser
                or Windows.UI.Notifications.NotificationSetting.DisabledByGroupPolicy;
            delivery.Text = Notices.DeliveryStatus(setting);
            delivery.Foreground = blocked ? Paint("#A34908") : Grey;
            openWindows.Background = blocked ? Blue : Paint("#EAEBF0");
            openWindows.Foreground = blocked ? Brushes.White : Dark;
            listener.Text = app.Feed.Status;
            if (P.Toasts && app.Banners.LastShown is DateTime last)
                listener.Text += "\n" + T("Показ в ", "Shown at ") + last.ToString("HH:mm:ss")
                    + (app.Banners.LastDelayMs is int ms ? $" · {ms} " + T("мс", "ms") : "");
            b.ToolTip = listener.Text;
        };
        refreshStatus();
        Row(T("Разрешение на чтение", "Notification access"), Click(T("Открыть", "Open"), () => Launch.Open("ms-settings:privacy-notifications")));
        Switch(T("Скрывать текст и отправителя", "Hide sender and message"), P.Private, v => { P.Private = v; app.Banners.Clear(); });
        Range(T("Время показа", "Display time"), 2, 30, 1, P.Seconds, v => P.Seconds = (int)v, T(" с", " s"));
        Note(T("Островок видит только уведомления центра Windows. В Telegram Desktop выберите системные уведомления. Доступ охватывает все приложения, текст не записывается на диск.", "The island reads Windows Notification Center only. Choose native notifications in Telegram Desktop. Access covers all apps. Text is never saved to disk."));
        if (!Launch.Packaged) Note(T("Если Windows откажет в доступе, используйте MSIX. При недоступности событий программа проверяет список раз в 2 секунды.", "If Windows denies access, install the MSIX. If events are unavailable, the list is checked every two seconds."));
        Group(T("Исключённые приложения", "Blocked apps"));
        var field = new TextBox { Text = P.Blocked, BorderThickness = new(0), Background = Brushes.Transparent, Padding = new(0, 12, 0, 12), FontSize = 14, TextWrapping = TextWrapping.Wrap, MaxLength = 1500 };
        AutomationProperties.SetName(field, T("Исключённые приложения", "Blocked apps"));
        field.TextChanged += (_, _) => { P.Blocked = field.Text; app.Changed(privacy: true); };
        Add(group, field);
        Note(T("Укажите названия через запятую. Подходит и часть имени приложения или его идентификатора.", "Enter comma-separated names. Partial app names and IDs also match."));
        Group();
        Switch(T("Системные события", "System events"), P.SystemEvents, v => P.SystemEvents = v, T("Звук, яркость, устройства и питание", "Audio, brightness, devices and power"));
    }
    void Widgets()
    {
        Group();
        Switch(T("Таймер и секундомер", "Timer and stopwatch"), P.Clocks, v => P.Clocks = v, T("Отключение сбрасывает оба счётчика", "Turning off resets both counters"));
        Switch(T("Системные показатели", "System usage"), P.Stats, v => P.Stats = v, "CPU  ·  GPU  ·  RAM");
        Switch(T("Активность микрофона", "Microphone activity"), P.Mic, v => P.Mic = v, T("Оранжевая точка при активном сеансе", "An orange dot indicates an active session"));
        Switch(T("Полка для файлов", "File shelf"), P.Files, v => P.Files = v);
        Note(T("Перетащите файл на островок, а затем из вкладки с папкой в Проводник. До 32 ссылок хранятся в памяти до выхода. Удаление ссылки не затрагивает оригинал.", "Drop a file onto the island and drag it from the folder tab into Explorer. Up to 32 references are kept in memory until exit. Removing a reference keeps the original."));
    }
    void Shortcuts()
    {
        Group();
        void Hot(string title, string current, Action<string> setter)
        {
            var b = Click(current == "" ? T("Нет", "Off") : current, () => { });
            b.MinWidth = 145;
            b.Click += (_, _) => { b.Content = T("Нажмите клавиши", "Press shortcut"); b.Focus(); };
            b.LostKeyboardFocus += (_, _) => b.Content = current == "" ? T("Нет", "Off") : current;
            b.PreviewKeyDown += (_, e) =>
            {
                Key key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key is Key.Tab or Key.Escape) return;
                e.Handled = true;
                if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
                if (key is Key.Delete or Key.Back) current = "";
                else
                {
                    if (Keyboard.Modifiers == ModifierKeys.None) return;
                    try { current = new KeyGestureConverter().ConvertToInvariantString(new KeyGesture(key, Keyboard.Modifiers))!; } catch { return; }
                }
                setter(current); app.Changed(keys: true); Page(6);
            };
            Row(title, b);
        }
        Hot(T("Развернуть / свернуть", "Toggle island"), P.ExpandKey, s => P.ExpandKey = s);
        Hot(T("Закрепить / открепить", "Toggle pin"), P.PinKey, s => P.PinKey = s);
        Hot(T("Настройки", "Settings"), P.SettingsKey, s => P.SettingsKey = s);
        Hot(T("Буфер обмена", "Clipboard"), P.ClipKey, s => P.ClipKey = s);
        Hot(T("Переводчик", "Translator"), P.TranslateKey, s => P.TranslateKey = s);
        Hot(T("Текст с экрана", "Screen OCR"), P.OcrKey, s => P.OcrKey = s);
        Hot(T("Перевести область", "Translate region"), P.RegionTranslateKey, s => P.RegionTranslateKey = s);
        Hot("VPN", P.VpnKey, s => P.VpnKey = s);
        if (app.KeyError != "") Note(app.KeyError);
        Note(T("Выберите поле и нажмите сочетание с Ctrl, Alt или Win. Delete отключает комбинацию.", "Click a shortcut and press a combination with Ctrl, Alt or Win. Press Delete to disable it."));
    }
    void PerformancePage()
    {
        Group();
        Switch(T("Экономичный режим", "Power saving"), P.Eco, v => P.Eco = v, T("Визуализатор до 34 кадров/с, показатели раз в 2 секунды", "Visualizer up to 34 fps, metrics every two seconds"));
        Row(T("Уровень отрисовки WPF", "WPF rendering tier"), Text((RenderCapability.Tier >> 16).ToString(), 14, Blue, true));
        using var proc = Process.GetCurrentProcess();
        Row(T("Рабочий набор при открытии", "Working set on opening"), Text($"{proc.WorkingSet64 / 1048576d:0.0} MB", 14, Grey));
        Row("WASAPI", Text(app.Audio.Capturing ? T("Анализ звука", "Analyzing") : T("Ожидание", "Idle"), 14, Grey));
        Note(T("Показатели процессора и памяти обновляются только на открытой вкладке островка. При скрытии на всех экранах анализ звука останавливается.", "System usage is sampled only while its island tab is open. Audio analysis stops when hidden on all displays."));
    }
}
