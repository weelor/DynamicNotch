using System.Windows.Interop;
using Windows.Media.Ocr;
using Windows.Graphics.Imaging;
using Windows.Globalization;
using Drawing = System.Drawing;
using Area = System.Drawing.Rectangle;

namespace DynamicNotch;

internal static class ScreenReader
{
    internal static string[] Installed() => OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToArray();
    internal static string[] Choose(IEnumerable<string> installed, int mode)
    {
        var all = installed.ToArray();
        var wanted = mode switch { 1 => new[] { "ru" }, 2 => ["en"], _ => ["ru","en"] };
        return wanted.Select(lang => all.FirstOrDefault(l => l.Split('-')[0].Equals(lang,StringComparison.OrdinalIgnoreCase)))
            .OfType<string>().ToArray();
    }
    internal static async Task<string> Recognize(byte[] png, int language, CancellationToken token)
    {
        var tags = Choose(Installed(),language);
        if (tags.Length == 0) throw new TranslationException(T("Установите компонент OCR нужного языка в Windows.","Install the required OCR language in Windows."));
        using var buffer = new MemoryStream(png);
        using var input = buffer.AsRandomAccessStream();
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(input);
        double factor = Math.Min(1, OcrEngine.MaxImageDimension / (double)Math.Max(decoder.PixelWidth,decoder.PixelHeight));
        var scale = new BitmapTransform { ScaledWidth = Math.Max(1,(uint)(decoder.PixelWidth*factor)), ScaledHeight = Math.Max(1,(uint)(decoder.PixelHeight*factor)) };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,scale,
            ExifOrientationMode.IgnoreExifOrientation,ColorManagementMode.DoNotColorManage);
        string best = "";
        int score = 0;
        foreach (var tag in tags)
        {
            token.ThrowIfCancellationRequested();
            var engine = OcrEngine.TryCreateFromLanguage(new Language(tag));
            if (engine == null) continue;
            var result = await engine.RecognizeAsync(bitmap);
            var text = string.Join(Environment.NewLine,result.Lines.Select(l=>l.Text)).Trim();
            // The English model can expand Cyrillic into longer groups of Latin lookalikes.
            // Prefer a coherent Cyrillic result, including bilingual lines.
            int cyrillic = text.Count(c => c is >= 'А' and <= 'я' or 'ё' or 'Ё');
            if (tag.StartsWith("ru") && cyrillic > 0 && cyrillic * 6 >= text.Count(char.IsLetter)) return text;
            int value = text.Count(char.IsLetterOrDigit) * 2 + cyrillic +
                (tag.StartsWith("en") ? text.Count(char.IsAsciiLetter) : 0);
            if (value > score) { best = text; score = value; }
        }
        token.ThrowIfCancellationRequested();
        return best;
    }
    [DllImport("dwmapi")] static extern int DwmFlush();
    public static byte[] Capture(Area bounds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ClipData.Validate(bounds.Width,bounds.Height);
        DwmFlush();
        using var bitmap = new Drawing.Bitmap(bounds.Width,bounds.Height,Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(bounds.Location,Drawing.Point.Empty,bounds.Size,Drawing.CopyPixelOperation.SourceCopy);
        using var stream = new MemoryStream();
        bitmap.Save(stream,Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }
}

// One temporary input surface per display, one drag in physical desktop pixels.
internal sealed class SelectionSession
{
    readonly List<Shade> windows = [];
    readonly TaskCompletionSource<Area?> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Drawing.Point? anchor;
    internal static Area Bounds(Drawing.Point a, Drawing.Point b) => Area.FromLTRB(
        Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Max(a.X,b.X),Math.Max(a.Y,b.Y));
    internal async Task<Area?> Select(CancellationToken token)
    {
        using var cancel = token.Register(() => Post(() => Finish(null)));
        try
        {
            foreach (var screen in Forms.Screen.AllScreens)
            {
                var shade = new Shade(this,screen);
                windows.Add(shade); shade.Show(); shade.Place();
            }
            var active = windows.FirstOrDefault(w=>w.Screen.Bounds.Contains(Forms.Cursor.Position)) ?? windows.First();
            active.Activate(); active.Focus();
            return await done.Task;
        }
        finally { foreach (var w in windows) w.Close(); windows.Clear(); }
    }
    void Finish(Area? region)
    {
        if (!done.TrySetResult(region)) return;
        anchor = null;
        foreach (var w in windows) { w.ReleaseMouseCapture(); w.Hide(); }
    }
    sealed class Shade : Window
    {
        internal readonly Forms.Screen Screen;
        readonly SelectionSession session;
        readonly System.Windows.Shapes.Path dim = new() { Fill = new SolidColorBrush(Color.FromArgb(78,0,0,0)) };
        readonly System.Windows.Shapes.Rectangle border = new() { Stroke = Brushes.White, StrokeThickness = 1.4, Visibility = Visibility.Collapsed };
        readonly Border hint;
        internal Shade(SelectionSession owner, Forms.Screen screen)
        {
            session = owner; Screen = screen;
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
            Topmost = true; AllowsTransparency = true; ShowInTaskbar = false;
            ShowActivated = false; Background = Brushes.Transparent; Cursor = Cursors.Cross;
            var bounds = screen.Bounds; double dpi = Native.Scale(screen);
            Left = bounds.X/dpi; Top = bounds.Y/dpi; Width = bounds.Width/dpi; Height = bounds.Height/dpi;
            var canvas = new Canvas { ClipToBounds = true };
            hint = new Border { Background = Brushes.Black, CornerRadius = new(18), Padding = new(17,9,17,9),
                Child = new TextBlock { Foreground=Brushes.White, FontSize=13, Text=T("Выделите область     ·     Esc для отмены","Drag to select     ·     Esc to cancel") } };
            canvas.Children.Add(dim); canvas.Children.Add(border); canvas.Children.Add(hint); Content = canvas;
            SizeChanged += (_,_) => Draw(default);
            PreviewKeyDown += (_,e) => { if (e.Key == Key.Escape) session.Finish(null); };
            MouseRightButtonDown += (_,_) => session.Finish(null);
            MouseLeftButtonDown += (_,_) =>
            {
                session.anchor = Forms.Cursor.Position;
                if (!CaptureMouse()) session.Finish(null);
            };
            MouseMove += (_,_) =>
            {
                if (session.anchor is not { } a) return;
                var area = Bounds(a,Forms.Cursor.Position);
                foreach (var w in session.windows) w.Draw(area);
            };
            MouseLeftButtonUp += (_,_) =>
            {
                if (session.anchor is not { } a) return;
                var area = Bounds(a,Forms.Cursor.Position);
                session.Finish(area.Width >= 4 && area.Height >= 4 ? area : null);
            };
            LostMouseCapture += (_,_) => { if (session.anchor.HasValue) session.Finish(null); };
            Deactivated += (_,_) => Dispatcher.InvokeAsync(() =>
            {
                if (!session.windows.Any(w=>w.IsActive)) session.Finish(null);
            },DispatcherPriority.Background);
        }
        internal void Place()
        {
            var b = Screen.Bounds;
            Native.SetWindowPos(new WindowInteropHelper(this).Handle,-1,b.X,b.Y,b.Width,b.Height,0x10);
            Draw(default);
        }
        void Draw(Area region)
        {
            var b = Screen.Bounds;
            double sx = ActualWidth/b.Width, sy = ActualHeight/b.Height;
            var all = new RectangleGeometry(new Rect(0,0,ActualWidth,ActualHeight));
            if (region.IsEmpty)
            {
                dim.Data = all;
                Canvas.SetLeft(hint,Math.Max(12,ActualWidth/2-127)); Canvas.SetTop(hint,25); return;
            }
            hint.Visibility = Visibility.Collapsed;
            Rect selection = new((region.X-b.X)*sx,(region.Y-b.Y)*sy,region.Width*sx,region.Height*sy);
            dim.Data = new CombinedGeometry(GeometryCombineMode.Exclude,all,new RectangleGeometry(selection));
            border.Width = selection.Width; border.Height = selection.Height;
            Canvas.SetLeft(border,selection.X); Canvas.SetTop(border,selection.Y); border.Visibility = Visibility.Visible;
        }
    }
}
