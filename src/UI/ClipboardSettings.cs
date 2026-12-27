namespace DynamicNotch;

internal sealed partial class Settings
{
    internal static async Task ClearHistory(Window parent, ClipboardHub hub)
    {
        var dialog = new Window
        {
            Owner = parent, WindowStartupLocation = WindowStartupLocation.CenterOwner, WindowStyle = WindowStyle.None,
            Background = Brushes.Transparent, AllowsTransparency = true, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Width = 395, SizeToContent = SizeToContent.Height, FontFamily = new("Segoe UI Variable Text")
        };
        bool dark = parent is Overlay;
        var ink = dark ? Brushes.White : Dark;
        var content = new StackPanel();
        dialog.Content = new Border
        {
            Background = dark ? Paint("#222226") : Brushes.White, BorderThickness = new(1),
            BorderBrush = dark ? Paint("#46464C") : Paint("#D8D8DE"), CornerRadius = new(19),
            Padding = new(22), Child = content
        };
        Add(content, Text(T("Очистить историю?", "Clear history?"), 19, ink, true));
        var note = Text(T("Удалённые записи нельзя восстановить. Исходные файлы и системный буфер сохранятся.",
            "Deleted entries cannot be recovered. Original files and the current clipboard will be kept."), 13, dark ? Paint("#C2C2C9") : Grey);
        note.Margin = new(0,8,0,17); Add(content, note);
        var row = Columns(0, false);
        var include = new CheckBox { IsChecked = false };
        Add(row, Text(T("Удалить и закреплённые", "Also delete pinned items"),14,ink));
        Add(row, include, 1); Add(content, row);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0,21,0,0) };
        var cancel = Click(T("Отмена","Cancel"), () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        var clear = Click(T("Очистить","Clear"), () => dialog.DialogResult = true);
        clear.Background = Paint("#D43742"); clear.Foreground = Brushes.White; clear.Margin = new(9,0,0,0);
        Add(buttons, cancel); Add(buttons, clear); Add(content, buttons);
        if (dialog.ShowDialog() == true) await hub.Delete(pins:include.IsChecked == true);
    }
    void ClipboardPage()
    {
        var hub = app.Clips;
        Group();
        Switch(T("Сохранять историю", "Save clipboard history"), P.ClipHistory, v => P.ClipHistory = v,
            T("Только новые копирования на этом компьютере", "Only new copies on this PC"));
        Switch(T("Приватный режим", "Private mode"), P.ClipPrivate, v => P.ClipPrivate = v,
            T("Останавливает запись и уведомления", "Stops recording and copy banners"));
        var pause = Click(T("Пауза", "Pause"), () => { });
        var status = Row(T("Запись", "Recording"), pause, "…")!;
        pause.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = pause, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, Style = (Style)FindResource("Menu") };
            foreach (var m in new[] { 0, 5, 15, 30, 60 })
            {
                var item = new MenuItem { Header = m == 0 ? T("Возобновить", "Resume") : m + T(" минут", " minutes") };
                item.Click += (_, _) => { P.ClipResumeUtc = m == 0 ? default : DateTime.UtcNow.AddMinutes(m); app.Clips.Configure(force:true); app.Changed(); };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };
        Row(T("Горячая клавиша", "Shortcut"), Click(P.ClipKey == "" ? T("Настроить", "Set shortcut") : P.ClipKey, () => Page(6)));
        Note(T("Содержимое защищено Windows DPAPI. При выключении записи сохранённая история остаётся доступной. Для удаления используйте очистку.",
            "Windows DPAPI protects saved data. Turning off recording keeps existing history accessible. Use Clear to remove it."));
        Group(T("На острове", "On the island"));
        Switch(T("Уведомления при копировании", "Copy banners"), P.ClipAlerts, v => P.ClipAlerts = v);
        Choice(T("Предпросмотр","Preview"),
            [T("Только тип","Type only"), T("Подробности","Details"), T("С текстом","Include text")],
            !P.ClipPreview ? 0 : P.ClipTextPreview ? 2 : 1,
            i=>{ P.ClipPreview=i>0; P.ClipTextPreview=i==2; });
        Switch(T("Показывать без истории","Show without history"), P.ClipLive, v=>P.ClipLive=v,
            T("Обрабатывать новые копирования, даже если запись выключена", "Process new copies even when recording is off"));
        Range(T("Время показа", "Duration"), 1, 5, .25, P.ClipSeconds, v => P.ClipSeconds = v, T(" с", " s"));
        Note(T("Подробности показывают миниатюру, домен, цвет, имя файла или длину текста. Режим «С текстом» также показывает начало текста и кода на экране.",
            "Details show thumbnails, domains, colors, file names or text length. Include text also displays the beginning of copied text and code on screen."));
        Group(T("Содержимое", "Content"));
        Switch(T("Текст, ссылки, цвета и код", "Text, links, colors and code"), P.ClipText, v => P.ClipText = v);
        Switch(T("Изображения и снимки экрана", "Images and screenshots"), P.ClipImages, v => P.ClipImages = v);
        Switch(T("Файлы и папки", "Files and folders"), P.ClipFiles, v => P.ClipFiles = v, T("Сохраняются только пути", "Only paths are kept"));
        Group(T("Исключённые приложения", "Excluded applications"));
        var field = new TextBox { Text = P.ClipExcluded, MaxLength = 2000, TextWrapping = TextWrapping.Wrap, Padding = new(0,12,0,12), BorderThickness = new(0), FontSize = 14 };
        field.TextChanged += (_, _) => { P.ClipExcluded = field.Text; app.Changed(); };
        Add(group,field);
        Note(T("Имена процессов через запятую, например chrome.exe, Telegram.exe. Метки защиты Windows и известные менеджеры паролей учитываются автоматически.",
            "Comma-separated processes such as chrome.exe, Telegram.exe. Windows privacy flags and known password managers are always respected."));
        Group(T("Хранение", "Storage"));
        int[] days = [1,7,30,0];
        Choice(T("Срок хранения", "Keep for"), [T("1 день","1 day"),T("7 дней","7 days"),T("30 дней","30 days"),T("Бессрочно","Forever")],
            Array.IndexOf(days, P.ClipDays), i => P.ClipDays = days[i]);
        Range(T("Лимит записей","Item limit"), 10, 1000, 10, P.ClipLimit, v => P.ClipLimit = (int)v);
        Range(T("Место на диске","Disk limit"), 16, 2048, 16, P.ClipMB, v => P.ClipMB = (int)v, T(" МБ"," MB"));
        var usage = Row(T("Занято на диске","On disk"), Click(T("Очистить…","Clear…"), async () => await ClearHistory(this,hub)), "…")!;
        Note(T("При уменьшении лимитов удаляются самые старые записи. Закреплённые защищены, даже если превышают лимит.",
            "Reducing limits removes the oldest entries. Pinned items are protected even above the limit."));
        Group("smart-clipboard");
        var import = Click(T("Выбрать файл…","Choose file…"), () => { });
        var progress = Row(T("Импорт истории","Import history"), import, T("Выберите data\\history.db старого приложения", "Select data\\history.db from the old app"))!;
        import.Click += async (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFileDialog { Filter = "SQLite|*.db", FileName = "history.db", CheckFileExists = true };
            if (picker.ShowDialog(this) != true) return;
            if (!WinClipboard.Local(picker.FileName)) { progress.Text = T("Выберите локальный файл","Choose a local file"); return; }
            if (MessageBox.Show(this, T("Прочитать выбранную базу и соседнюю папку images? История будет объединена с текущей в пределах лимитов. Исходники останутся без изменений.",
                "Read the selected database and adjacent images folder? Items will be merged within current limits. Originals will remain unchanged."),
                "smart-clipboard", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            import.IsEnabled = false;
            progress.Text = T("Импорт…","Importing…");
            using var cancel = new CancellationTokenSource();
            void ClosingImport(object? s, EventArgs e) => cancel.Cancel();
            Closed += ClosingImport;
            bool ok = await hub.Import(picker.FileName, cancel.Token);
            Closed -= ClosingImport;
            progress.Text = ok ? T("Импорт завершён","Import complete") : hub.Error;
            import.IsEnabled = true;
        };
        refreshStatus = () =>
        {
            status.Text = hub.Status;
            pause.IsEnabled = (P.ClipHistory || P.ClipLive && P.ClipAlerts || hub.Paused) && !P.ClipPrivate;
            usage.Text = $"{hub.Usage / 1048576d:0.00} " + T("МБ","MB") + (hub.Error == "" ? "" : "\n" + hub.Error);
        };
        refreshStatus();
    }
}
