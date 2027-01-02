using System.Windows.Automation;
using Condition = System.Windows.Automation.Condition;
using System.Drawing;
using Rect = System.Windows.Rect;
using Point = System.Drawing.Point;

namespace DynamicNotch;

internal static class PlayerLibrary
{
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("user32.dll")] static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("gdi32.dll")] static extern int IntersectClipRect(nint dc, int left, int top, int right, int bottom);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint window, uint message, nuint wparam, nint lparam);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    internal static string PlayerName(string source)
    {
        if (SpotifyTitles.Desktop(source)) return "Spotify";
        if (source.StartsWith("AppleInc.AppleMusic_",StringComparison.OrdinalIgnoreCase)) return "AppleMusic";
        if (source.StartsWith("Yandex.Music_",StringComparison.OrdinalIgnoreCase)) return "Яндекс Музыка";
        if (source.StartsWith("Chrome.",StringComparison.OrdinalIgnoreCase) && !source.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) return "chrome";
        var name = source.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(source) : Path.GetFileName(source);
        return name.Length is > 0 and <= 72 && name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.')
            ? name : "";
    }

    internal static IEnumerable<nint> Windows(string source)
    {
        var name = PlayerName(source);
        if (name.Length == 0) yield break;
        var processes = Process.GetProcessesByName(name);
        try
        {
            foreach (var process in processes)
            {
                var hwnd = process.MainWindowHandle;
                if (hwnd == 0 || IsIconic(hwnd) || !IsWindowVisible(hwnd) || !IsWindowEnabled(hwnd)) continue;
                GetWindowThreadProcessId(hwnd, out int pid);
                if (process.Id == pid) yield return hwnd;
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    internal sealed record Part(AutomationElement Element, Rect Bounds, string Name, ControlType Type);
    internal static Part[] Footer(AutomationElement root)
    {
        var rect = root.Current.BoundingRectangle;
        var query = new CacheRequest();
        query.Add(AutomationElement.NameProperty);
        query.Add(AutomationElement.ControlTypeProperty);
        query.Add(AutomationElement.BoundingRectangleProperty);
        using (query.Activate())
        {
            return root.FindAll(TreeScope.Children, Condition.TrueCondition)
                .Cast<AutomationElement>().Select(x => new Part(x, x.Cached.BoundingRectangle, x.Cached.Name ?? "", x.Cached.ControlType))
                .Where(x => !x.Bounds.IsEmpty && x.Bounds.Top > rect.Bottom - rect.Height * .2)
                .ToArray();
        }
    }

    // Restrict rendering to a small in-memory tile around the player's icon.
    internal static Bitmap? Tile(nint window, Rect icon)
    {
        var origin = new Point();
        if (!ClientToScreen(window, ref origin)) return null;
        int x = (int)Math.Round(icon.X + icon.Width/2) - origin.X;
        int y = (int)Math.Round(icon.Y + icon.Height/2) - origin.Y;
        if (x < 24 || y < 24 || x > 3000 || y > 3600) return null;
        using var tile = new Bitmap(x+24,y+24);
        using var graphics = Graphics.FromImage(tile);
        var dc = graphics.GetHdc();
        try
        {
            if (IntersectClipRect(dc,x-24,y-24,x+24,y+24) <= 1 || !PrintWindow(window, dc, 3)) return null;
        }
        finally { graphics.ReleaseHdc(dc); }
        return tile.Clone(new Rectangle(x-24,y-24,48,48),tile.PixelFormat);
    }

    internal enum Heart { Unknown, Empty, Full }
    // Sample the outline and inner area separately. A blank GPU surface,
    // an unrelated glyph or a transitional frame is not an invitation to click.
    internal static Heart HeartState(Bitmap tile, double size)
    {
        if (size is < 14 or > 36 || tile.Width != 48 || tile.Height != 48) return Heart.Unknown;
        var bg = tile.GetPixel(24, 24 - (int)(size * .61));
        bool Ink(int x, int y)
        {
            var c = tile.GetPixel(x, y);
            return Math.Max(Math.Abs(c.R-bg.R),Math.Max(Math.Abs(c.G-bg.G),Math.Abs(c.B-bg.B))) > 42;
        }
        bool Near(double x, double y)
        {
            int r = (int)Math.Ceiling(size*.09);
            int cx = 24+(int)Math.Round(x*size), cy = 24+(int)Math.Round(y*size);
            for (int j=cy-r;j<=cy+r;j++) for(int i=cx-r;i<=cx+r;i++)
                if (Ink(i,j)) return true;
            return false;
        }
        if (!Near(-.36,-.06) || !Near(.36,-.06) || !Near(0,.32) ||
            !Near(-.19,-.29) || !Near(.19,-.29) || Near(-.39,.38) || Near(.39,.38))
            return Heart.Unknown;
        int hits=0, total=0, inner=(int)(size*.125);
        for(int y=24-inner;y<=24+inner;y++) for(int x=24-inner;x<=24+inner;x++)
        {
            total++;
            if (Ink(x,y)) hits++;
        }
        return hits < total*.14 ? Heart.Empty : hits > total*.78 ? Heart.Full : Heart.Unknown;
    }

    internal static bool Same(string? a,string? b) => !string.IsNullOrWhiteSpace(a) &&
        string.Equals(a.Trim(),b?.Trim(),StringComparison.OrdinalIgnoreCase);

    internal static Rect LumiIcon(AutomationElement root, TrackKey key)
    {
        var area = root.Current.BoundingRectangle;
        var items = Footer(root);
        for (int i=1;i+3<items.Length;i++)
        {
            var cover = items[i-1]; var title = items[i]; var artist = items[i+1];
            var icon = items[i+2]; var adjacent = items[i+3];
            if (cover.Type != ControlType.Image || title.Type != ControlType.Text || artist.Type != ControlType.Text ||
                icon.Type != ControlType.Image || adjacent.Type != ControlType.Image ||
                !Same(title.Name,key.Title) || !Same(artist.Name,key.Artist)) continue;
            var b=icon.Bounds;
            var unit=b.Width;
            if (unit is < 14 or > 36 || Math.Abs(unit-b.Height)>2 || !area.Contains(b)
                || Math.Abs(cover.Bounds.Width - unit*2.82)>unit*.4
                || Math.Abs(b.Top - adjacent.Bounds.Top)>3 || Math.Abs(adjacent.Bounds.X-b.X-unit*2.24)>unit*.4
                || Math.Abs(title.Bounds.Left-artist.Bounds.Left)>3 || artist.Bounds.Top<title.Bounds.Top
                || Math.Abs(b.Left-title.Bounds.Right-unit*1.3)>unit*.5
                || Math.Abs(area.Bottom-b.Top-unit*3.23)>unit*.55) continue;
            return b;
        }
        return Rect.Empty;
    }

    static Heart Inspect(nint window, Rect bounds)
    {
        using var tile=Tile(window,bounds);
        return tile == null ? Heart.Unknown : HeartState(tile,bounds.Width);
    }

    internal static Heart Lumi(nint window, TrackKey key, bool save, CancellationToken token)
    {
        var root=AutomationElement.FromHandle(window);
        var b=LumiIcon(root,key);
        if (b.IsEmpty) return Heart.Unknown;
        var state=Inspect(window,b);
        if (!save || state != Heart.Empty) return state;
        // LumiRust 1.0.1 exposes this as an image, without InvokePattern.
        // Only address the validated player HWND. Never inject global input,
        // move the pointer or retry a toggle if confirmation is delayed.
        var origin=new Point();
        if (LumiIcon(root,key) != b || Inspect(window,b) != Heart.Empty || !ClientToScreen(window,ref origin) ||
            IsIconic(window) || !IsWindowEnabled(window) || (GetAsyncKeyState(1)&0x8000)!=0) return Heart.Unknown;
        GetWindowThreadProcessId(window,out var pid);
        if (pid != root.Current.ProcessId) return Heart.Unknown;
        int x=(int)(b.X+b.Width/2)-origin.X, y=(int)(b.Y+b.Height/2)-origin.Y;
        if (x<=0 || y<=0 || x>32767 || y>32767) return Heart.Unknown;
        var point=(nint)((y<<16)|x);
        token.ThrowIfCancellationRequested();
        if (!PostMessageW(window,0x200,0,point) || !PostMessageW(window,0x201,1,point)) return Heart.Unknown;
        PostMessageW(window,0x202,0,point);
        foreach (int delay in new[] {180,310,500})
        {
            if (token.WaitHandle.WaitOne(delay) || LumiIcon(root,key)!=b) return Heart.Unknown;
            if (Inspect(window,b)==Heart.Full) return Heart.Full;
        }
        return Heart.Unknown;
    }

    // Explicit, idempotent music-library actions only. Never invoke a bare
    // "Like", a social reaction, a playlist picker or a remove action.
    internal static Heart Label(string? name)
    {
        return name?.Trim().ToLowerInvariant() switch
        {
            "add to liked songs" or "save to liked songs" or "save to your library" or
            "add to favorite songs" or "like this song" or "like this track" or
            "добавить в любимые треки" or "сохранить в любимых треках" or
            "добавить в любимые песни" or "сохранить в медиатеку" or "сохранить в моей медиатеке" or
            "добавить в «мне нравится»" or "добавить трек в коллекцию" or
            "добавить трек в избранное" or "добавить песню в избранное" => Heart.Empty,
            "remove from liked songs" or "remove from your library" or "remove from favorite songs" or
            "удалить из любимых треков" or "убрать из любимых треков" or "удалить из медиатеки" or
            "удалить из «мне нравится»" or "убрать из «мне нравится»" or "удалить трек из коллекции" or
            "удалить трек из избранного" or "убрать трек из избранного" => Heart.Full,
            _ => Heart.Unknown
        };
    }

    internal static Heart NamedButton(AutomationElement root, TrackKey key, CancellationToken token)
    {
        var area = root.Current.BoundingRectangle;
        var query = new CacheRequest();
        query.Add(AutomationElement.NameProperty);
        query.Add(AutomationElement.ControlTypeProperty);
        query.Add(AutomationElement.BoundingRectangleProperty);
        query.Add(AutomationElement.IsOffscreenProperty);
        var filter = new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
            new PropertyCondition(AutomationElement.NameProperty,key.Title),
            new PropertyCondition(AutomationElement.NameProperty,key.Artist));
        Part[] bar;
        using (query.Activate())
        {
            bar = root.FindAll(TreeScope.Descendants,filter).Cast<AutomationElement>()
                .Where(e=>!e.Cached.IsOffscreen)
                .Select(e=>new Part(e,e.Cached.BoundingRectangle,e.Cached.Name ?? "",e.Cached.ControlType))
                .Where(p=>!p.Bounds.IsEmpty && area.Contains(p.Bounds) &&
                    p.Bounds.Top >= area.Bottom-Math.Min(210,area.Height*.35)).ToArray();
        }
        bool Nearby(Part part,Part button) =>
            Math.Abs(part.Bounds.Top-button.Bounds.Top) < Math.Max(55,button.Bounds.Height*2) &&
            Math.Abs(part.Bounds.Left-button.Bounds.Left) < Math.Min(area.Width*.55,700);
        var candidates=bar.Where(p=>p.Type == ControlType.Button && Label(p.Name) != Heart.Unknown &&
            bar.Any(t=>Same(t.Name,key.Title) && Nearby(t,p)) &&
            bar.Any(t=>Same(t.Name,key.Artist) && Nearby(t,p))).ToArray();
        if (candidates.Length != 1) return Heart.Unknown;
        var button = candidates[0].Element;
        var status = Label(button.Current.Name);
        if (status != Heart.Empty) return status;
        if (!button.Current.IsEnabled || button.Current.IsOffscreen ||
            !button.TryGetCurrentPattern(InvokePattern.Pattern,out var command)) return Heart.Unknown;
        if (!bar.Any(t=>Same(t.Name,key.Title) && Nearby(t,candidates[0]) && Same(t.Element.Current.Name,key.Title)) ||
            !bar.Any(t=>Same(t.Name,key.Artist) && Nearby(t,candidates[0]) && Same(t.Element.Current.Name,key.Artist)) ||
            Label(button.Current.Name) != Heart.Empty) return Heart.Unknown;
        token.ThrowIfCancellationRequested();
        ((InvokePattern)command).Invoke();
        foreach (int delay in new[] {150,300,550})
        {
            if (token.WaitHandle.WaitOne(delay)) return Heart.Unknown;
            if (Label(button.Current.Name) == Heart.Full &&
                bar.Any(t=>Same(t.Name,key.Title) && Nearby(t,candidates[0]) && Same(t.Element.Current.Name,key.Title)) &&
                bar.Any(t=>Same(t.Name,key.Artist) && Nearby(t,candidates[0]) && Same(t.Element.Current.Name,key.Artist)))
                return Heart.Full;
        }
        return Heart.Unknown;
    }

    internal static Heart Apply(TrackKey key, bool save, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(key.Artist) || string.IsNullOrWhiteSpace(key.Title)) return Heart.Unknown;
        bool lumi = PlayerName(key.Source).Equals("LumiRust",StringComparison.OrdinalIgnoreCase);
        if (!save && !lumi) return Heart.Unknown;
        var windows = Windows(key.Source).Take(2).ToArray();
        if (windows.Length != 1) return Heart.Unknown;
        token.ThrowIfCancellationRequested();
        return lumi ? Lumi(windows[0],key,save,token)
            : NamedButton(AutomationElement.FromHandle(windows[0]),key,token);
    }
}
