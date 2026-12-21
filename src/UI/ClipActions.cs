using System.Text.RegularExpressions;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;

namespace DynamicNotch;

internal sealed partial class ClipPanel
{
    void Menu(Row row, FrameworkElement target)
    {
        if (!multi) Cards.SelectedItem = row;
        else if (!Cards.SelectedItems.Contains(row)) Cards.SelectedItems.Add(row);
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.MousePoint, Style = (Style)FindResource("Menu") };
        void Add(string name, Action run)
        {
            var button = new MenuItem { Header = name };
            button.Click += (_, _) => run(); menu.Items.Add(button);
        }
        var item = row.Item;
        var kind = item.Info.Kind;
        Add(row.ViewTip, () => Preview(row));
        Add(kind == ClipKind.Link ? T("Копировать адрес","Copy address") : T("Копировать","Copy"), () => Replay(row));
        Add(T("Вставить","Paste"), () => Replay(row, true));
        if (kind == ClipKind.Files)
        {
            Add(T("Копировать пути","Copy paths"), () => Replay(row, change: s => s.Replace("\n", Environment.NewLine)));
            Add(T("Открыть расположение","Show in folder"), () => Location(row));
        }
        else if (kind == ClipKind.Image)
        {
            Add(T("Сохранить как…","Save as…"), () => Export(row));
            Add(T("Распознать текст","Recognize text"), () => Preview(row, ocr:true));
        }
        else
        {
            Add(T("Вставить без форматирования","Paste as plain text"), () => Replay(row,true,true));
            if (kind == ClipKind.Link)
            {
                Add(T("Открыть в браузере","Open in browser"), () => OpenLink(row));
                Add(T("Копировать без меток","Copy clean URL"), () => Replay(row, change:ClipData.CleanLink));
            }
            if (kind == ClipKind.Color)
            {
                Add(T("Копировать HEX","Copy HEX"), () => Replay(row, change:ClipData.Hex));
                Add(T("Копировать RGB","Copy RGB"), () => Replay(row, change:s => ClipData.Rgb(ClipData.Hex(s))));
            }
            Add(T("Изменить текст…","Edit text…"), () => Preview(row,true));
        }
        Add(row.PinTip, () => _ = hub.Flag(item.Id,true));
        Add(item.Star ? T("Убрать из избранного","Remove from favorites") : T("В избранное","Add to favorites"), () => _ = hub.Flag(item.Id,false));
        Add(T("Удалить","Delete"), DeleteItems);
        MenuOpen = true;
        menu.Closed += (_, _) => MenuOpen = false;
        menu.IsOpen = true;
    }
    async void OpenLink(Row row)
    {
        try
        {
            var url = (await hub.Load(row.Item.Id)).Text.Trim();
            if (!life.IsCancellationRequested && ClipData.Link(url)) Launch.Open(new Uri(url).AbsoluteUri);
        }
        catch { Report(T("Ссылка недоступна","URL unavailable")); }
    }
    async void Location(Row row, string? path = null)
    {
        try
        {
            path ??= (await hub.Load(row.Item.Id)).Paths[0];
            if (!WinClipboard.Local(path) || path.Contains('"') || !await Task.Run(() => Path.Exists(path)) || life.IsCancellationRequested)
                throw new IOException();
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"))
                { UseShellExecute = false, Arguments = "/select,\"" + Path.GetFullPath(path) + "\"" });
        }
        catch { Report(T("Локальный объект недоступен","Local item unavailable")); }
    }
    async void Export(Row row)
    {
        host.DialogOpen = true;
        try
        {
            var picker = new Microsoft.Win32.SaveFileDialog { Filter = "PNG|*.png|JPEG|*.jpg;*.jpeg", FileName = "Image", AddExtension = true };
            if (picker.ShowDialog(host) != true) return;
            var data = await hub.Load(row.Item.Id);
            var bytes = picker.FilterIndex == 1 ? data.Data : await Task.Run(() => ClipData.Encode(ClipData.Decode(data.Data),true));
            await File.WriteAllBytesAsync(picker.FileName, bytes);
            Report(T("Изображение сохранено","Image saved"));
        }
        catch { Report(T("Ошибка сохранения","Save failed")); }
        finally { host.DialogOpen = false; }
    }
    static Button ActionButton(string name, Action run, bool accent = false)
    {
        var b = new Button { Content = name, Padding = new(10,6,10,6), Margin = new(0,0,6,0),
            Background = Paint(accent ? "#237BF6" : "#28282D"), Foreground = Brushes.White, FontSize = 12.5 };
        b.Click += (_, _) => run(); return b;
    }
    internal async void Preview(Row row, bool edit = false, bool ocr = false)
    {
        if (multi) ToggleMulti();
        int version = ++detailVersion;
        bool Alive() => version == detailVersion && !life.IsCancellationRequested;
        detail = row;
        Heading.Text = ClipData.TypeName(row.Item.Info);
        SelectMany.Visibility = Clear.Visibility = History.Visibility = Visibility.Collapsed;
        Details.Visibility = Visibility.Visible; Details.Children.Clear();
        var body = new DockPanel();
        var buttons = new WrapPanel { Margin = new(0,10,0,0) };
        DockPanel.SetDock(buttons,Dock.Bottom); body.Children.Add(buttons);
        var box = new Border { CornerRadius = new(13), Background = Paint("#19191D"), Padding = new(12) };
        body.Children.Add(box); Details.Children.Add(body);
        void Action(string title, Action run, bool bright = false) => buttons.Children.Add(ActionButton(title, run, bright));
        box.Child = new TextBlock { Text = T("Загрузка…","Loading…") };
        try
        {
            var data = await hub.Load(row.Item.Id);
            if (!Alive()) return;
            Footer();
            if (data.Kind == ClipKind.Image && !ocr)
            {
                var source = await Task.Run(() => ClipData.Decode(data.Data));
                if (!Alive()) return;
                var image = new Image { Source = source, Stretch = Stretch.Uniform };
                var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = image };
                box.Child = scroll;
                double zoom = 0;
                void Zoom(double factor)
                {
                    if (zoom == 0) zoom = Math.Min(scroll.ActualWidth / source.PixelWidth, scroll.ActualHeight / source.PixelHeight);
                    zoom = Math.Clamp(zoom * factor, .01, 8);
                    image.Width = source.PixelWidth * zoom; image.Height = source.PixelHeight * zoom;
                    scroll.HorizontalScrollBarVisibility = scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
                }
                Point? drag = null;
                image.Cursor = Cursors.Hand;
                image.MouseLeftButtonDown += (_,e) => { drag = e.GetPosition(scroll); image.CaptureMouse(); };
                image.MouseLeftButtonUp += (_,_) => { drag = null; image.ReleaseMouseCapture(); };
                image.MouseMove += (_,e) =>
                {
                    if (drag == null || !image.IsMouseCaptured) return;
                    var pt = e.GetPosition(scroll); var delta = pt - drag.Value;
                    scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - delta.X); scroll.ScrollToVerticalOffset(scroll.VerticalOffset - delta.Y); drag = pt;
                };
                image.PreviewMouseWheel += (_,e) => { Zoom(e.Delta > 0 ? 1.25 : .8); e.Handled = true; };
                Action("−", () => Zoom(.75)); Action("+", () => Zoom(1.33));
                Action("OCR", () => Preview(row,ocr:true));
                Action(T("Сохранить…","Save as…"), () => Export(row));
                Action(T("Копировать","Copy"), () => Replay(row), true);
                Report(row.Item.Info.Label + "   ·   " + T("Колесо для масштаба, перетащите для сдвига","Wheel to zoom, drag to pan"));
                return;
            }
            if (data.Kind == ClipKind.Files)
            {
                var list = new StackPanel();
                var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                box.Child = scroll;
                Action(T("Проверить снова","Check again"), () => Preview(row));
                Action(T("Копировать пути","Copy paths"), () => Replay(row, change:s => s.Replace("\n",Environment.NewLine)));
                Action(T("Копировать","Copy"), () => Replay(row),true);
                var paths = data.Paths;
                for (int i = 0; i < paths.Length; i += 32)
                {
                    var batch = await Task.Run(() => paths.Skip(i).Take(32).Select(path => (path, info:FileDetails(path))).ToArray());
                    if (!Alive()) return;
                    foreach (var (path, info) in batch)
                    {
                        var button = ActionButton("", () => Location(row,path));
                        button.Margin = new(0,0,3,7); button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                        var line = new StackPanel();
                        line.Children.Add(new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White });
                        line.Children.Add(new TextBlock { Text = info, Foreground = Paint("#B8BBC7"), FontSize = 12 });
                        button.Content = line; list.Children.Add(button);
                    }
                }
                return;
            }
            string text;
            if (ocr)
            {
                box.Child = new TextBlock { Text = T("Распознавание на устройстве…","Recognizing on device…") };
                string? result;
                try { result = await Task.Run(data.Ocr); } catch { result = null; }
                if (!Alive()) return;
                if (string.IsNullOrWhiteSpace(result))
                {
                    box.Child = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = result == null
                        ? T("OCR Windows недоступен. Проверьте языки распознавания в Windows или используйте MSIX.", "Windows OCR unavailable. Check installed recognition languages or try MSIX.")
                        : T("Текст не найден","No text detected") };
                    Action(T("К изображению","Back to image"), () => Preview(row)); return;
                }
                Heading.Text = "OCR"; text = result; edit = true;
            }
            else text = data.Text;
            if (text.Length > 80000 && !edit)
            {
                int offset = 0;
                var reader = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 14,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new(row.Font) };
                box.Child = reader;
                var page = new TextBlock { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new(0,0,8,0) };
                const int chunk = 16000;
                int Boundary(int n) => n > 0 && n < text.Length && char.IsLowSurrogate(text[n]) ? n - 1 : Math.Min(n,text.Length);
                void ShowPage(int n)
                {
                    offset = Math.Clamp(n, 0, (text.Length - 1) / chunk);
                    reader.Text = text[Boundary(offset * chunk)..Boundary((offset + 1) * chunk)];
                    reader.ScrollToHome();
                    page.Text = $"{offset + 1} / {(text.Length + chunk - 1) / chunk}";
                }
                ShowPage(0);
                Action("‹", () => ShowPage(offset - 1)); buttons.Children.Add(page); Action("›", () => ShowPage(offset + 1));
                Action(T("Изменить","Edit"), () => Preview(row,true));
                Action(T("Копировать","Copy"), () => Replay(row),true);
                var words = await Task.Run(() => ClipData.Words(text));
                if (Alive()) Report(T($"Символов — {row.Item.Info.Count:N0}     Слов — {words:N0}", $"{row.Item.Info.Count:N0} characters     {words:N0} words"));
                return;
            }
            var editor = new TextBox { Text = text, IsReadOnly = !edit, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 14, UndoLimit = 12,
                FontFamily = new(row.Font), MaxLength = ClipData.MaxText };
            box.Child = !edit && data.Kind == ClipKind.Code && text.Length <= 32000 ? Highlight(text) : editor;
            if (data.Kind == ClipKind.Color && !edit)
            {
                var swatch = new Border { Height = 110, CornerRadius = new(9), Background = Paint(row.Item.Info.Extra), Margin = new(0,0,0,10) };
                box.Child = null;
                var color = new StackPanel(); color.Children.Add(swatch);
                color.Children.Add(new TextBlock { Text = row.Title, FontSize = 16 }); box.Child = color;
                Action("HEX", () => Replay(row, change:ClipData.Hex));
                Action("RGB", () => Replay(row, change:s => ClipData.Rgb(ClipData.Hex(s))));
            }
            void Stats()
            {
                string value = editor.Text;
                Hint.Text = T($"Символов — {value.EnumerateRunes().Count():N0}     Слов — {ClipData.Words(value):N0}",
                    $"{value.EnumerateRunes().Count():N0} characters     {ClipData.Words(value):N0} words");
            }
            message.Stop(); Stats();
            if (edit)
            {
                var update = Pulse(200, Stats, true);
                editor.TextChanged += (_,_) => update.Restart();
                editor.Unloaded += (_,_) => update.Stop();
                editor.Focus();
                Action("AA", () => editor.Text = editor.Text.ToUpper());
                Action("aa", () => editor.Text = editor.Text.ToLower());
                Action(T("Сжать пробелы","Trim spaces"), () => editor.Text = Regex.Replace(editor.Text.Trim(), @"\s+", " "));
                Action(T("Копировать","Copy"), () =>
                {
                    var value = editor.Text;
                    Replay(row, change:_ => value);
                });
                if (!ocr) Action(T("Сохранить","Save"), async () =>
                {
                    try { if (await hub.Edit(row.Item.Id, editor.Text) && Alive()) BackOrClose(); else Report(hub.Error); }
                    catch { Report(T("Проверьте длину текста","Check text length")); }
                },true);
            }
            else
            {
                if (data.Kind == ClipKind.Link)
                {
                    Action(T("Открыть","Open"), () => OpenLink(row));
                    Action(T("Без меток","Clean URL"), () => Replay(row,change:ClipData.CleanLink));
                }
                Action(T("Изменить","Edit"), () => Preview(row,true));
                Action(T("Копировать","Copy"), () => Replay(row),true);
            }
        }
        catch { if (Alive()) Report(T("Предпросмотр недоступен","Preview unavailable")); }
    }
    internal static string FileDetails(string path)
    {
        try
        {
            if (!WinClipboard.Local(path)) return T("Сетевой путь не проверяется", "Network path not checked");
            if (Directory.Exists(path)) return T("Папка  ·  доступна","Folder  ·  available");
            var file = new FileInfo(path);
            if (file.Exists) return (file.Extension.Length > 0 ? file.Extension[1..].ToUpperInvariant() : T("Файл","File"))
                + $"   ·   {file.Length:N0}" + T(" байт  ·  доступен", " bytes  ·  available");
        }
        catch { }
        return T("Недоступно","Unavailable");
    }
    static UIElement Highlight(string text)
    {
        var block = new TextBlock { FontFamily = new("Cascadia Mono, Consolas"), TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        int offset = 0;
        const string pattern = @"(//[^\n]*|#[^\n]*)|(""[^""\n]*""|'[^'\n]*')|(\b\d+(\.\d+)?\b)|\b(class|using|static|namespace|public|private|import|from|def|print|return|var|void|new|const|function|let|if|else|for|while|async|await|true|false|null|int|string|select|where|fn|func|type|export|interface)\b";
        foreach (Match m in Regex.Matches(text,pattern,RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            if (offset < m.Index) block.Inlines.Add(new Run(text[offset..m.Index]));
            block.Inlines.Add(new Run(m.Value) { Foreground = Paint(m.Groups[1].Success ? "#8996AC" : m.Groups[2].Success ? "#89D7AC" : m.Groups[3].Success ? "#FFBD83" : "#B9A1FF") });
            offset = m.Index + m.Length;
        }
        block.Inlines.Add(new Run(text[offset..]));
        return new ScrollViewer { Content = block, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}
