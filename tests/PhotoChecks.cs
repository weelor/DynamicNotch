using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DynamicNotch;

internal partial class Checks
{
    static byte[] Photo(string phrase,int font,byte paper,byte ink)
    {
        var visual = new DrawingVisual();
        Brush Gray(byte c) => new SolidColorBrush(Color.FromRgb(c,c,c));
        using (var dc=visual.RenderOpen())
        {
            dc.DrawRectangle(Gray(paper),null,new Rect(0,0,380,44));
            dc.DrawText(new FormattedText(phrase,System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,new Typeface("Segoe UI"),font,Gray(ink),1),new Point(8,10));
        }
        var pixels=new RenderTargetBitmap(380,44,96,96,PixelFormats.Pbgra32);
        pixels.Render(visual);
        return ClipData.Encode(pixels,true);
    }

    static async Task CheckPhotoOcr(App app)
    {
        Console.WriteLine("OCR packs " + string.Join(", ",ScreenReader.Installed()));
        var samples = new (string phrase,int size,byte paper,byte ink)[]
        {
            ("Распознавание текста на фотографии",11,34,214),
            ("Dynamic Notch on Windows",10,248,62),
            ("Проверка текста на фотографии",13,132,180),
            ("Text on a photograph",12,68,31),
            ("Текст на снимке",9,28,119),
            ("Notch",9,237,32),
            ("",12,32,220)
        };
        int failures=0;
        foreach (var s in samples)
        {
            string value=await Task.Run(()=>ScreenReader.Recognize(Photo(s.phrase,s.size,s.paper,s.ink),0,default));
            bool good = value.Equals(s.phrase,StringComparison.OrdinalIgnoreCase);
            Console.WriteLine($"font {s.size}, contrast {Math.Abs(s.ink-s.paper)}, match={good}: {value}");
            if(!good) failures++;
        }
        var fixture = new Window
        {
            Width=490,Height=118,Topmost=true,ShowInTaskbar=false,ShowActivated=false,
            WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,AllowsTransparency=true,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=Brushes.Black,
            Content=new Image { Source=ClipData.Decode(Card("Dynamic Notch")) }
        };
        try
        {
            fixture.Show();
            await Task.Delay(300);
            var a=fixture.PointToScreen(new(2,2));
            var b=fixture.PointToScreen(new(fixture.ActualWidth-2,fixture.ActualHeight-2));
            var rect=System.Drawing.Rectangle.FromLTRB((int)a.X,(int)a.Y,(int)b.X,(int)b.Y);
            var handle=new WindowInteropHelper(fixture).Handle;
            bool Covered() => new[]{rect.Left,rect.Right-1,rect.Left+rect.Width/2}.All(x=>
                new[]{rect.Top,rect.Bottom-1,rect.Top+rect.Height/2}.All(y=>WindowFromPoint(new(){X=x,Y=y})==handle));
            for(int i=0;i<20 && !Covered();i++) await Task.Delay(60);
            Check(Covered(),"test photo covers capture");
            var reference = ClipData.Decode(await Task.Run(()=>ScreenReader.Capture(rect,default)));
            using var timeout = new CancellationTokenSource(5000);
            var selection = new SelectionSession();
            var pending = selection.Select(timeout.Token);
            await Task.Delay(350);
            selection.Finish(rect);
            var capture = await pending;
            Check(capture?.Bounds == rect,"physical selection returned after closing shade");
            var png = capture!.Value.Pixels;
            var crop=ClipData.Decode(png);
            Check(crop.PixelWidth==rect.Width && crop.PixelHeight==rect.Height,"capture limited to selected pixels");
            var pixel = new byte[4];
            var sample=new Int32Rect(rect.Width*3/4,rect.Height/2,1,1);
            reference.CopyPixels(sample,pixel,4,0);
            int before=pixel[0];
            crop.CopyPixels(sample,pixel,4,0);
            Check(pixel[0]==before && before>240,$"undimmed photo background ({before} -> {pixel[0]})");
            var result=await Task.Run(()=>ScreenReader.Recognize(png,0,default));
            Check(result.Contains("Notch",StringComparison.OrdinalIgnoreCase),"layered photo viewer");
            var host=app.Screens.First();
            app.P.OcrCopy=false;
            host.OpenTool(ToolKind.Ocr,image:png,activate:false);
            for(int i=0;i<60 && host.Tool?.Loading.Visibility==Visibility.Visible;i++) await Task.Delay(80);
            Check(host.Tool?.Status.Text==DynamicNotch.Texts.T("Распознано локально","Recognized locally"),"island shows OCR result");
            host.CloseBoard(false,true);
        }
        finally { fixture.Close(); }
        Check(failures==0,"small compressed text, dark and light backgrounds, blank");
    }
}
