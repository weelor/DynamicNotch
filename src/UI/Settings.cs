using System.Windows.Shell;
using System.Windows.Media.Animation;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using Windows.ApplicationModel;
using DrawPath = System.Windows.Shapes.Path;

namespace DynamicNotch;

internal sealed partial class Settings : Window
{
    readonly App app;
    Preferences P => app.P;
    readonly StackPanel navigation = new(), body = new();
    readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    StackPanel group = null!;
    int page;
    Action? refreshStatus;
    internal void RefreshNotificationStatus() { if (page == 4) refreshStatus?.Invoke(); }
    internal void RefreshCoverStatus() { if (page == 3) refreshStatus?.Invoke(); }
    static Brush Paint(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    static Brush Grey => Paint("#717580");
    static Brush Dark => Paint("#202128");
    static Brush Blue => Paint("#1478FA");
    static TextBlock Text(string text, double size = 14, Brush? color = null, bool strong = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = color ?? Dark,
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap
    };
    static Button Click(object label, Action callback, bool bright = false)
    {
        var b = new Button { Content = label, VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (bright) { b.Background = Blue; b.Foreground = Brushes.White; }
        b.Click += (_, _) => callback();
        return b;
    }
    static void Add(Panel to, UIElement widget, int column = 0)
    {
        Grid.SetColumn(widget, column); to.Children.Add(widget);
    }
    static Grid Columns(double size, bool left = true)
    {
        Grid g = new();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = left ? new(size) : new(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = left ? new(1, GridUnitType.Star) : size == 0 ? GridLength.Auto : new(size) });
        return g;
    }
    internal static Viewbox Glyph(string id, Brush ink, double size)
    {
        Canvas canvas = new() { Width = 24, Height = 24 };
        canvas.Children.Add(new DrawPath { Data = Symbols.Shape(id), Stroke = ink, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round });
        return new() { Child = canvas, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
    }
    internal Settings(App owner)
    {
        app = owner;
        Title = "Dynamic Notch";
        Width = Math.Min(824, SystemParameters.WorkArea.Width - 24); Height = Math.Min(626, SystemParameters.WorkArea.Height - 28);
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanMinimize;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new(0), GlassFrameThickness = new(0), UseAeroCaptionButtons = false });
        WindowStartupLocation = WindowStartupLocation.CenterScreen; Background = Paint("#F6F6F9");
        FontFamily = new("Segoe UI Variable Text"); UseLayoutRounding = true;
        var layout = Columns(231); layout.Background = Background;
        Content = layout;
        var side = new Border { Background = Paint("#EAEAF0"), BorderBrush = Paint("#DBDCE3"), BorderThickness = new(0, 0, 1, 0), Padding = new(14, 22, 14, 20) };
        var navDock = new DockPanel(); side.Child = navDock;
        Add(layout, side);
        var brand = Columns(50); brand.Margin = new(8, 3, 0, 29);
        Add(brand, new Image { Source = new BitmapImage(new Uri("pack://application:,,,/DynamicNotch;component/Assets/Logo.png")), Height = 44, Width = 44 });
        var identity = new StackPanel { Margin = new(8, 1, 0, 0) };
        Add(identity, Text("Dynamic Notch", 16, Dark, true));
        Add(identity, Text($"Windows 11   ·   {typeof(App).Assembly.GetName().Version?.ToString(3)}", 12, Grey));
        Add(brand, identity, 1);
        DockPanel.SetDock(brand, Dock.Top); Add(navDock, brand);
        var stamp = Text(Launch.Packaged ? "MSIX   /   x64" : "Portable   /   x64", 12, Grey);
        stamp.Margin = new(12, 0, 0, 0); DockPanel.SetDock(stamp, Dock.Bottom); Add(navDock, stamp);
        Add(navDock, new ScrollViewer { Content = navigation, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var container = new DockPanel(); Add(layout, container, 1);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 10, 13, 0) };
        foreach (var name in new[] { "minus", "x" })
        {
            var b = Click(Glyph(name, Dark, 16), () => { if (name == "x") Close(); else WindowState = WindowState.Minimized; });
            b.Padding = new(10, 6, 10, 6); b.Background = Brushes.Transparent; Add(bar, b);
        }
        DockPanel.SetDock(bar, Dock.Top); Add(container, bar);
        scroll.Content = body; Add(container, scroll); body.Margin = new(29, 0, 29, 24);
        MouseLeftButtonDown += (_, e) => { if (e.GetPosition(this).Y < 78 && e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Activated += (_, _) => refreshStatus?.Invoke();
        void RefreshClipboard() { if (page == 8) refreshStatus?.Invoke(); }
        void RefreshVpn() { if (page == 11) Page(11); }
        app.Vpn.Changed += RefreshVpn;
        Closed += (_,_)=>app.Vpn.Changed -= RefreshVpn;
        app.Clips.Changed += RefreshClipboard;
        Closed += (_, _) => app.Clips.Changed -= RefreshClipboard;
        Page(0);
    }
    internal void Page(int selected)
    {
        refreshStatus = null;
        page = selected;
        string[] labels = [T("Основные", "General"), T("Внешний вид", "Appearance"), T("Анимации", "Motion"), T("Музыка", "Music"), T("Уведомления", "Notifications"), T("Виджеты", "Widgets"), T("Горячие клавиши", "Shortcuts"), T("Производительность", "Performance"), T("Буфер обмена", "Clipboard"), T("Переводчик","Translator"), T("Текст с экрана","Screen OCR"), "VPN"];
        string[] icons = ["settings", "island", "motion", "music", "bell", "widgets", "keys", "stats", "clipboard", "languages", "scan", "shield"];
        string[] colors = ["#878C98", "#278AFA", "#805AE8", "#FD4664", "#F48C24", "#31B792", "#616673", "#328CFB", "#6259DA", "#297EF1", "#9955E6", "#1BA576"];
        navigation.Children.Clear(); body.Children.Clear();
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            var line = Columns(32);
            Add(line, new Border { CornerRadius = new(6), Background = Paint(colors[i]), Width = 24, Height = 24, Child = Glyph(icons[i], Brushes.White, 17), HorizontalAlignment = HorizontalAlignment.Left });
            var label = Text(labels[i], 13.5, i == page ? Brushes.White : Dark, i == page);
            label.TextWrapping = TextWrapping.NoWrap; Add(line, label, 1);
            var b = Click(line, () => Page(index));
            b.Padding = new(8, 5, 8, 5); b.Margin = new(0, 1, 0, 1); b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Background = i == page ? Blue : Brushes.Transparent;
            AutomationProperties.SetName(b, labels[i]); Add(navigation, b);
        }
        var heading = Text(labels[page], 26, Dark, true); heading.Margin = new(0, 0, 0, 17);
        Add(body, heading);
        switch (page)
        {
            case 0: General(); break;
            case 1: Appearance(); break;
            case 2: Motion(); break;
            case 3: MusicPage(); break;
            case 4: Notifications(); break;
            case 5: Widgets(); break;
            case 6: Shortcuts(); break;
            case 7: PerformancePage(); break;
            case 8: ClipboardPage(); break;
            case 9: TranslatePage(); break;
            case 10: OcrPage(); break;
            case 11: VpnPage(); break;
        }
        ((FrameworkElement)navigation.Children[page]).BringIntoView();
        scroll.ScrollToTop();
        if (P.Motion) body.BeginAnimation(OpacityProperty, new DoubleAnimation(.25, 1, TimeSpan.FromMilliseconds(165)) { DecelerationRatio = .8 });
    }
    void Group(string title = "")
    {
        if (title != "")
        {
            var t = Text(title, 13, Dark, true); t.Margin = new(3, 5, 0, 8); Add(body, t);
        }
        group = new();
        Add(body, new Border { CornerRadius = new(14), BorderThickness = new(1), BorderBrush = Paint("#E6E6EB"), Background = Brushes.White, Padding = new(16, 2, 16, 2), Margin = new(0, 0, 0, 14), Child = group });
    }
    void Note(string line)
    {
        var t = Text(line, 12.5, Grey); t.Margin = new(4, -3, 4, 14); t.LineHeight = 18; Add(body, t);
    }
    TextBlock? Row(string title, FrameworkElement field, string description = "")
    {
        if (group.Children.Count > 0) Add(group, new Border { Height = 1, Background = Paint("#EEEEF2") });
        var line = Columns(0, false);
        line.MinHeight = 48;
        field.VerticalAlignment = VerticalAlignment.Center;
        var label = new StackPanel { Margin = new(0, 10, 14, 10), VerticalAlignment = VerticalAlignment.Center };
        Add(label, Text(title, 14));
        TextBlock? detail = null;
        if (description != "") { detail = Text(description, 12, Grey); detail.Margin = new(0, 2, 0, 0); Add(label, detail); }
        Add(line, label); Add(line, field, 1); Add(group, line); AutomationProperties.SetName(field, title);
        return detail;
    }
    CheckBox Switch(string label, bool value, Action<bool> update, string description = "")
    {
        var box = new CheckBox { IsChecked = value };
        box.Click += (_, _) => { update(box.IsChecked == true); app.Changed(); };
        Row(label, box, description); return box;
    }
    void Choice(string label, string[] items, int selected, Action<int> change)
    {
        var b = Click("", () => { });
        void ShowLabel()
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            var txt = Text(items[selected], 13); txt.Margin = new(0, 0, 9, 0);
            txt.MaxWidth = 215; txt.TextWrapping = TextWrapping.NoWrap; txt.TextTrimming = TextTrimming.CharacterEllipsis;
            Add(panel, txt); Add(panel, Glyph("chevron", Grey, 13)); b.Content = panel;
        }
        ShowLabel();
        b.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = b, Placement = PlacementMode.Bottom, Style = (Style)FindResource("Menu") };
            for (int i = 0; i < items.Length; i++)
            {
                int k = i; var item = new MenuItem { Header = items[i], IsChecked = i == selected };
                item.Click += (_, _) => { selected = k; ShowLabel(); change(k); app.Changed(); };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };
        Row(label, b);
    }
    void Range(string label, double min, double max, double step, double current, Action<double> change, string suffix = "")
    {
        var line = Columns(156);
        var slider = new Slider { Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Value = current };
        AutomationProperties.SetName(slider, label);
        Add(line, slider);
        var value = Text("", 13, Grey); value.TextAlignment = TextAlignment.Right; value.Width = 70;
        void Sync() => value.Text = $"{slider.Value:0.##}{suffix}";
        Sync(); Add(line, value, 1);
        slider.ValueChanged += (_, _) => { Sync(); change(slider.Value); app.Changed(); };
        Row(label, line);
    }
    void Preview()
    {
        var box = new Grid { Height = 119, ClipToBounds = true };
        var shape = new Border { Background = new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#93CAFF"), (Color)ColorConverter.ConvertFromString("#6760E4"), 45), CornerRadius = new(14), Child = box, Margin = new(0, 0, 0, 17) };
        box.SizeChanged += (_, _) => box.Clip = new RectangleGeometry(new(0, 0, box.ActualWidth, box.ActualHeight), 14, 14);
        var art = new Viewbox { Stretch = Stretch.Fill };
        var canvas = new Canvas { Width = 520, Height = 119 }; art.Child = canvas;
        void Curve(string d, string c1, string c2) => Add(canvas, new DrawPath { Data = Geometry.Parse(d), Fill = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(c1), (Color)ColorConverter.ConvertFromString(c2), 28) });
        Curve("M0,80 C140,181 232,12 520,-19 V130 H0Z", "#6574FB", "#B9AEFF");
        Curve("M0,110 C188,-56 213,154 520,12 V130 H0Z", "#2B44B3", "#91E0FF");
        Curve("M0,60 C155,69 190,168 520,43 V130 H0Z", "#A5DCFF", "#4139B2");
        Curve("M0,86 C228,176 316,30 520,87 V130 H0Z", "#3073EB", "#6A4EE0");
        Add(box, art);
        var pill = new Border { Height = 31, Width = 176, Background = Brushes.Black, CornerRadius = P.Island ? new(18) : new(0, 0, 16, 16), Margin = new(0, P.Island ? 10 : 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        var now = Text(DateTime.Now.ToString("HH:mm"), 13, Brushes.White, true); now.HorizontalAlignment = HorizontalAlignment.Center;
        pill.Child = now; Add(box, pill);
        var style = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 0, 0, 13) };
        foreach (var name in new[] { "Notch", "Island" })
        {
            bool chosen = (name == "Island") == P.Island;
            var button = Click(name, () => { P.Island = name == "Island"; app.Changed(); Page(page); });
            button.Width = 91; button.Padding = new(10, 6, 10, 6); button.Margin = new(2);
            button.Background = chosen ? Brushes.White : Paint("#48101C48"); button.Foreground = chosen ? Dark : Brushes.White;
            Add(style, button);
        }
        Add(box, style); Add(body, shape);
    }
}

