using System.Windows.Interop;
using Windows.Media.Ocr;
using Windows.Graphics.Imaging;
using Windows.Globalization;
using Drawing = System.Drawing;
using Area = System.Drawing.Rectangle;
using Decoder = Windows.Graphics.Imaging.BitmapDecoder;
using System.Runtime.InteropServices.WindowsRuntime;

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
        var decoder = await Decoder.CreateAsync(input).AsTask(token);
        // Prefer a larger, normalized crop for small captions. Keep a second
        // pass with the original colors for photos with complex backgrounds.
        bool small = decoder.PixelHeight <= 180 || decoder.PixelWidth <= 780;
        foreach (bool enhance in new[] { small, !small })
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var bitmap = await Prepare(decoder,enhance,token);
                if (bitmap == null) continue;
                var text = await Read(bitmap,tags,token);
                if (text.Length != 0) return text;
            }
            catch (Exception e) when (enhance && e is ArgumentException or COMException or NotSupportedException)
            {
                // Some codecs and OCR versions only accept the original BGRA image.
                token.ThrowIfCancellationRequested();
            }
        }
        return "";
    }

    static async Task<SoftwareBitmap?> Prepare(Decoder decoder,bool enhance,CancellationToken token)
    {
        int pad = enhance ? 12 : 0;
        double width = decoder.PixelWidth, height = decoder.PixelHeight;
        double max = (OcrEngine.MaxImageDimension - 2*pad) / Math.Max(width,height);
        double factor = Math.Min(max,enhance ? Math.Min(height < 80 ? 4 : 2,Math.Sqrt(5_000_000/(width*height))) : 1);
        int w = Math.Max(1,(int)(width*factor)), h = Math.Max(1,(int)(height*factor));
        var scale = new BitmapTransform { ScaledWidth=(uint)w, ScaledHeight=(uint)h,
            InterpolationMode=BitmapInterpolationMode.Cubic };
        if (!enhance)
            return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,scale,
                ExifOrientationMode.IgnoreExifOrientation,ColorManagementMode.DoNotColorManage).AsTask(token);

        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,scale,
            ExifOrientationMode.IgnoreExifOrientation,ColorManagementMode.DoNotColorManage).AsTask(token);
        var bgra = pixels.DetachPixelData();
        if (bgra.Length!=w*h*4) return null;
        var gray = new byte[w*h];
        var histogram = new int[256];
        for(int i=0;i<gray.Length;i++)
        {
            int p=i*4;
            gray[i]=(byte)((29*bgra[p]+150*bgra[p+1]+77*bgra[p+2])>>8);
            histogram[gray[i]]++;
        }
        int Percentile(int rank)
        {
            int i=0;
            while (i<255 && (rank-=histogram[i])>=0) i++;
            return i;
        }
        // Clip isolated compression artifacts without amplifying flat backgrounds.
        int low=Percentile(gray.Length/500), high=Percentile(gray.Length-1-gray.Length/500);
        if (high-low < 15) return null;
        bool invert=Percentile(gray.Length/2)<(low+high)/2;
        var map=new byte[256];
        for(int i=0;i<256;i++)
        {
            int tone=Math.Clamp((i-low)*255/(high-low),0,255);
            // Thin bright anti-aliased strokes that merge on dim, compressed photos.
            if (invert && high-low < 125) tone=tone*tone/255;
            map[i]=(byte)(invert ? 255-tone : tone);
        }
        int stride=w+2*pad;
        byte[] padded=new byte[stride*(h+2*pad)];
        Array.Fill(padded,(byte)255);
        for(int y=0;y<h;y++)
        {
            token.ThrowIfCancellationRequested();
            for(int x=0;x<w;x++) padded[(y+pad)*stride+x+pad]=map[gray[y*w+x]];
        }
        return SoftwareBitmap.CreateCopyFromBuffer(padded.AsBuffer(),BitmapPixelFormat.Gray8,stride,h+2*pad,BitmapAlphaMode.Ignore);
    }

    static async Task<string> Read(SoftwareBitmap bitmap,string[] tags,CancellationToken token)
    {
        string best = "";
        int score = 0;
        foreach (var tag in tags)
        {
            token.ThrowIfCancellationRequested();
            var engine = OcrEngine.TryCreateFromLanguage(new Language(tag));
            if (engine == null) continue;
            var result = await engine.RecognizeAsync(bitmap).AsTask(token);
            var text = string.Join(Environment.NewLine,result.Lines.Select(l=>l.Text)).Trim();
            // The English model can expand Cyrillic into longer groups of Latin lookalikes.
            // Prefer a coherent Cyrillic result, including bilingual lines.
            int cyrillic = text.Count(c => c is >= 'А' and <= 'я' or 'ё' or 'Ё');
            if (tag.StartsWith("ru") && cyrillic > 0 && cyrillic * 3 >= text.Count(char.IsLetter)) return text;
            int value = text.Count(char.IsLetterOrDigit) * 2 + cyrillic +
                (tag.StartsWith("en") ? text.Count(char.IsAsciiLetter) : 0);
            if (value > score) { best = text; score = value; }
        }
        token.ThrowIfCancellationRequested();
        return best;
    }
    [DllImport("dwmapi")] static extern int DwmFlush();
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window,nint dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint dst,int x,int y,int width,int height,
        nint src,int left,int top,uint operation);

    static void CopyRegion(Drawing.Graphics graphics,Area bounds)
    {
        // Include layered photo viewers. Do not retain pixels outside the user's crop.
        const uint sourceCopy=0x00CC0020, captureBlt=0x40000000;
        var desktop=GetDC(0);
        if (desktop==0) throw new IOException();
        try
        {
            var target=graphics.GetHdc();
            try
            {
                if (!BitBlt(target,0,0,bounds.Width,bounds.Height,desktop,bounds.X,bounds.Y,sourceCopy|captureBlt))
                    throw new IOException();
            }
            finally { graphics.ReleaseHdc(target); }
        }
        finally { ReleaseDC(0,desktop); }
    }

    public static byte[] Capture(Area bounds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ClipData.Validate(bounds.Width,bounds.Height);
        DwmFlush();
        using var bitmap = new Drawing.Bitmap(bounds.Width,bounds.Height,Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
            CopyRegion(graphics,bounds);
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
    internal async Task<(Area Bounds, byte[] Pixels)?> Select(CancellationToken token)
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
            if (await done.Task is not { } region) return null;
            // Clear the dim layer first. Keep focus until the crop is captured:
            // closing a selector can raise a different window above the photo.
            foreach (var w in windows) w.ClearForCapture();
            token.ThrowIfCancellationRequested();
            var pixels = await Task.Run(()=>ScreenReader.Capture(region,token),token);
            return (region,pixels);
        }
        finally { foreach (var w in windows) w.Close(); windows.Clear(); }
    }
    internal void Finish(Area? region)
    {
        if (!done.TrySetResult(region)) return;
        anchor = null;
        foreach (var w in windows) w.ReleaseMouseCapture();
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
        internal void ClearForCapture()
        {
            // WPF can submit an opacity update a frame after DwmFlush. Move
            // the temporary HWND synchronously, without changing activation.
            const uint noSize=1, noZOrder=4, noActivate=16;
            var desktop=Forms.SystemInformation.VirtualScreen;
            if (!Native.SetWindowPos(new WindowInteropHelper(this).Handle,0,desktop.Right+1,desktop.Bottom+1,
                0,0,noSize|noZOrder|noActivate)) Hide();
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
