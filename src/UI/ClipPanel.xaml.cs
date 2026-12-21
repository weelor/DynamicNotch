using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;

namespace DynamicNotch;

internal sealed partial class ClipPanel : UserControl
{
    internal sealed record Row(ClipItem Item, string Group)
    {
        ClipInfo M => Item.Info;
        public Visibility HasGroup => Visible(Group != "");
        public Visibility HasSource => Visible(M.Icon != null);
        public BitmapSource? SourceIcon => M.Icon == null ? null : ClipData.Decode(M.Icon);
        public string Title => M.Label.Length == 0 ? T("Пробельные символы", "Whitespace") : M.Kind == ClipKind.Image ? T("Изображение", "Image") + "   " + M.Label :
            M.Kind == ClipKind.Color ? M.Extra + "   " + ClipData.Rgb(M.Extra) : M.Label;
        public string Detail
        {
            get
            {
                string kind = M.Kind switch
                {
                    ClipKind.Link => M.Extra, ClipKind.Files when M.Count > 1 => M.Count + T(" объектов", " items"),
                    ClipKind.Files when M.Extra != "" => M.Extra.ToUpperInvariant().TrimStart('.'),
                    ClipKind.Image => "PNG", _ => ClipData.TypeName(M)
                };
                var date = Item.Utc.ToLocalTime();
                return kind + "   ·   " + date.ToString(date.Date == DateTime.Today ? "HH:mm" : "dd.MM   HH:mm");
            }
        }
        public string Marks => (Item.Pin ? "\uE718  " : "") + (Item.Star ? "\uE735" : "");
        public string Font => M.Kind == ClipKind.Code ? "Cascadia Mono, Consolas" : "Segoe UI Variable Text";
        public string Tile => M.Kind switch { ClipKind.Link => "#153454", ClipKind.Files => "#493821", ClipKind.Color => M.Extra,
            ClipKind.Code => "#372B50", ClipKind.Image => "#1B4034", _ => "#2A2C34" };
        public string Ink => M.Kind switch { ClipKind.Link => "#7BB8FF", ClipKind.Files => "#FFCE71",
            ClipKind.Image => "#78E6B5", ClipKind.Code => "#C5A3FF", _ => "#D4D8E9" };
        public string Glyph => M.Kind switch { ClipKind.Link => "\uE71B", ClipKind.Files => "\uE8B7", ClipKind.Color => "",
            ClipKind.Image => "\uEB9F", ClipKind.Code => "\uE943", _ => "\uE8A5" };
        public string ViewTip => T("Просмотр", "Preview");
        public string PinTip => Item.Pin ? T("Открепить", "Unpin") : T("Закрепить", "Pin");
        public string MoreTip => T("Действия", "Actions");
    }
    readonly App app;
    readonly Overlay host;
    readonly ClipboardHub hub;
    readonly CancellationTokenSource life = new();
    readonly Timer message;
    CancellationTokenSource? search, writing;
    int category, detailVersion;
    bool multi;
    Row? detail, clicked;
    internal bool MenuOpen { get; private set; }
    static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    static Brush Paint(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    internal ClipPanel(App owner, Overlay window)
    {
        app = owner; host = window; hub = app.Clips;
        message = Pulse(2000, Footer, true);
        InitializeComponent();
        DataObject.AddCopyingHandler(this, (_, e) =>
        {
            if (!e.IsDragDrop)
                e.DataObject.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream([1]));
        });
        Heading.Text = T("Буфер обмена","Clipboard");
        Back.ToolTip = T("Назад · Esc","Back · Esc");
        Options.ToolTip = T("Настройки","Settings");
        SelectMany.ToolTip = T("Выбрать несколько","Select multiple");
        Clear.ToolTip = T("Очистить историю","Clear history");
        Placeholder.Text = T("Поиск по истории","Search history") + "    Ctrl+F";
        Enable.Content = T("Включить историю","Enable history");
        string[] labels = [T("Все","All"),T("Текст","Text"),T("Изображения","Images"),T("Файлы","Files"),T("Ссылки","Links"),T("Избранное","Favorites")];
        for (int i = 0; i < labels.Length; i++)
        {
            int k = i;
            var button = new Button { Content = labels[i], FontSize = 12.5, Padding = new(10,5,10,5),
                Margin = new(1,0,1,0), Focusable = false };
            button.Click += (_, _) => Filter(k);
            Filters.Children.Add(button);
        }
        if (app.P.Motion)
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(205 / app.P.Speed)) { DecelerationRatio = .65 });
        hub.Changed += Reload;
        Filter(0);
        if (!app.P.ClipHistory && hub.Usage > 0) _ = hub.Refresh();
    }
    internal void Detach()
    {
        hub.Changed -= Reload;
        life.Cancel(); search?.Cancel(); writing?.Cancel(); message.Stop();
    }
    internal void FocusSearch() { Search.Focus(); Keyboard.Focus(Search); Search.SelectAll(); }
    void Filter(int index)
    {
        category = index;
        for (int i = 0; i < Filters.Children.Count; i++)
        {
            var b = (Button)Filters.Children[i];
            b.Background = i == category ? Brushes.White : Paint("#19191D");
            b.Foreground = i == category ? Brushes.Black : Paint("#CACAD2");
        }
        Reload();
    }
    void Footer()
    {
        if (message.IsEnabled) return;
        Hint.Text = hub.Error != "" ? hub.Error : detail != null ? T("Esc   Закрыть","Esc   Close")
            : multi ? T("Выбрано — ", "Selected — ") + Cards.SelectedItems.Count
            : app.P.ClipPrivate || !app.P.ClipHistory || hub.Paused ? hub.Status
            : T("Клик — копировать     Двойной клик или Enter — вставить", "Click to copy     Double-click or Enter to paste");
    }
    void Report(string text)
    {
        if (life.IsCancellationRequested) return;
        Hint.Text = text; message.Restart();
    }
    async void Reload()
    {
        search?.Cancel(); search?.Dispose(); search = new();
        var token = search.Token;
        try
        {
            var query = Search.Text.Trim();
            Placeholder.Visibility = Visible(Search.Text == "");
            ResetSearch.Visibility = Visible(Search.Text != "");
            HashSet<long>? hits = null;
            if (query != "")
            {
                await Task.Delay(75, token);
                hits = await hub.Search(query, token);
            }
            token.ThrowIfCancellationRequested();
            string last = "";
            var rows = new List<Row>();
            foreach (var item in hub.Items)
            {
                if (!item.Matches(category) || hits != null && !hits.Contains(item.Id)) continue;
                string group = item.Group;
                rows.Add(new(item, group == last ? "" : group)); last = group;
            }
            Counter.Text = rows.Count == hub.Items.Length ? $"{rows.Count}" : $"{rows.Count} / {hub.Items.Length}";
            var selection = Cards.SelectedItems.Cast<Row>().Select(r => r.Item.Id).ToHashSet();
            Cards.ItemsSource = rows;
            foreach (var r in rows.Where(r => selection.Contains(r.Item.Id))) Cards.SelectedItems.Add(r);
            if (!multi && Cards.SelectedIndex < 0 && rows.Count > 0) Cards.SelectedIndex = 0;
            if (rows.Count > 0 && query.Length > 0) Cards.ScrollIntoView(rows[0]);
            Empty.Visibility = Visible(rows.Count == 0);
            bool start = !app.P.ClipHistory && hub.Items.Length == 0;
            EmptyTitle.Text = start ? T("История выключена","History is off")
                : hub.Items.Length == 0 ? T("Здесь пока пусто","No items yet") : T("Ничего не найдено","No matches");
            EmptyHint.Text = start ? T("После включения новые копии будут сохраняться на этом компьютере под защитой Windows.",
                "Once enabled, new copies will be saved on this computer with Windows data protection.")
                : hub.Items.Length == 0 ? T("Скопируйте текст, файл или изображение.","Copy text, a file or an image.")
                : T("Измените запрос или выберите другую категорию.","Change the search or choose a different category.");
            Enable.Visibility = Visible(start);
            Footer();
        }
        catch (OperationCanceledException) { }
        catch { Report(T("Поиск недоступен","Search unavailable")); }
    }
    void ThumbnailLoaded(object sender, RoutedEventArgs e) => DisplayImage((Image)sender);
    void LoadImage(object sender, DependencyPropertyChangedEventArgs e) => DisplayImage((Image)sender);
    async void DisplayImage(Image image)
    {
        if (ReferenceEquals(image.Tag, image.DataContext)) return;
        image.Tag = image.DataContext;
        image.Source = null;
        if (image.DataContext is not Row row || row.Item.Info.Kind != ClipKind.Image || life.IsCancellationRequested) return;
        try
        {
            var thumb = await hub.Thumbnail(row.Item.Id, life.Token);
            if (ReferenceEquals(image.DataContext, row)) image.Source = thumb;
        }
        catch { }
    }
    void SearchChanged(object sender, TextChangedEventArgs e) { if (IsInitialized) Reload(); }
    void ResetClick(object sender, RoutedEventArgs e) { Search.Clear(); FocusSearch(); }
    void EnableClick(object sender, RoutedEventArgs e) { app.P.ClipHistory = true; app.Changed(); Reload(); }
    void GoBack(object sender, RoutedEventArgs e) => BackOrClose();
    void BackOrClose()
    {
        if (detail == null) { host.CloseBoard(); return; }
        detailVersion++; detail = null;
        Details.Children.Clear(); Details.Visibility = Visibility.Collapsed; History.Visibility = Visibility.Visible;
        Heading.Text = T("Буфер обмена","Clipboard");
        SelectMany.Visibility = Clear.Visibility = Visibility.Visible;
        Footer(); FocusSearch();
    }
    void SettingsClick(object sender, RoutedEventArgs e)
    {
        host.CloseBoard(false); app.Settings(); app.Options!.Page(8);
    }
    async void ClearClick(object sender, RoutedEventArgs e)
    {
        host.DialogOpen = true;
        try { await Settings.ClearHistory(host, hub); }
        finally { host.DialogOpen = false; }
    }
    void ToggleMulti()
    {
        multi = !multi;
        Cards.UnselectAll();
        SelectMany.Foreground = multi ? Paint("#75BBFF") : Brushes.White;
        DeleteSelection.Visibility = Visible(multi);
        UpdateSelection();
    }
    void SelectClick(object sender, RoutedEventArgs e) => ToggleMulti();
    void UpdateSelection()
    {
        DeleteSelection.Content = T("Удалить", "Delete") + $" ({Cards.SelectedItems.Count})";
        DeleteSelection.IsEnabled = Cards.SelectedItems.Count > 0;
        Footer();
    }
    void SelectionChanged(object sender, SelectionChangedEventArgs e) { if (IsInitialized) UpdateSelection(); }
    void DeleteClick(object sender, RoutedEventArgs e) => DeleteItems();
    async void DeleteItems()
    {
        var rows = Cards.SelectedItems.Cast<Row>().ToArray();
        if (rows.Length == 0) return;
        if (rows.Length > 1 || rows.Any(r => r.Item.Pin))
        {
            host.DialogOpen = true;
            try
            {
                if (MessageBox.Show(host, T($"Удалить выбранные записи ({rows.Length})?", $"Delete selected entries ({rows.Length})?"),
                    "Dynamic Notch", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            }
            finally { host.DialogOpen = false; }
        }
        if (await hub.Delete(rows.Select(r => r.Item.Id).ToArray()) && multi) ToggleMulti();
    }
    void KeyPressed(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (e.Key == Key.Escape) { e.Handled = true; host.CloseBoard(); return; }
        if (detail != null) return;
        if (e.Key == Key.F && ctrl) FocusSearch();
        else if (e.Key == Key.A && ctrl && multi) Cards.SelectAll();
        else if (e.Key is Key.Up or Key.Down && Cards.Items.Count > 0)
        {
            int next = Math.Clamp(Cards.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Cards.Items.Count - 1);
            Cards.SelectedIndex = next; Cards.ScrollIntoView(Cards.SelectedItem);
        }
        else if (e.Key == Key.Delete && (!Search.IsKeyboardFocused || Search.CaretIndex == Search.Text.Length && Search.SelectionLength == 0)) DeleteItems();
        else if (e.Key == Key.Enter && Cards.SelectedItem is Row row && !multi)
            Replay(row, true, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        else return;
        e.Handled = true;
    }
    static Row Current(object sender) => (Row)((FrameworkElement)sender).DataContext;
    static bool OverButton(MouseEventArgs e)
    {
        for (var v = e.OriginalSource as DependencyObject; v is Visual; v = VisualTreeHelper.GetParent(v))
            if (v is Button) return true;
        return false;
    }
    void CardClick(object sender, MouseButtonEventArgs e)
    {
        if (OverButton(e)) return;
        e.Handled = true;
        var row = Current(sender);
        if (multi || Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (!multi) ToggleMulti();
            if (Cards.SelectedItems.Contains(row)) Cards.SelectedItems.Remove(row); else Cards.SelectedItems.Add(row);
            return;
        }
        Cards.SelectedItem = row;
        bool paste = e.ClickCount == 2 && clicked?.Item.Id == row.Item.Id;
        clicked = row;
        Replay(row, paste);
    }
    void CardMenu(object sender, MouseButtonEventArgs e) { e.Handled = true; Menu(Current(sender), (FrameworkElement)sender); }
    void MoreClick(object sender, RoutedEventArgs e) => Menu(Current(sender), (FrameworkElement)sender);
    void PinClick(object sender, RoutedEventArgs e) => _ = hub.Flag(Current(sender).Item.Id, true);
    void PreviewClick(object sender, RoutedEventArgs e) => Preview(Current(sender));
    async void Replay(Row row, bool paste = false, bool plain = false, Func<string,string>? change = null)
    {
        writing?.Cancel(); writing?.Dispose(); writing = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        var token = writing.Token;
        try
        {
            var data = await hub.Load(row.Item.Id);
            if (change != null) data = await Task.Run(() => ClipData.FromText(change(data.Text)), token);
            uint seq = await hub.Write(data, plain, token);
            if (token.IsCancellationRequested) return;
            if (paste) await host.Paste(seq);
            else Report(T("Скопировано в буфер обмена", "Copied to clipboard"));
        }
        catch (OperationCanceledException) { }
        catch { Report(T("Не удалось скопировать. Повторите попытку.", "Couldn't copy. Please retry.")); }
    }
}
