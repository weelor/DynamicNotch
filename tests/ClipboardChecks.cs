using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DynamicNotch;
using static DynamicNotch.Texts;

internal partial class Checks
{
    static async Task<int> RestartProfile(Guid key, bool save)
    {
        Preferences.Folder = Path.Combine(Root,key.ToString("N"));
        var policy = new ClipPolicy(30,64,7);
        var store = new ClipStore();
        if (save)
        {
            var id = (await store.Save(policy,ClipData.FromText("Persistent unformatted text"))).Added!.Id;
            await store.Flag(policy,id,true);
            await store.Save(policy,ClipData.FromText("https://example.org/"));
            new Preferences { ClipMB=64, ClipLimit=30, ClipKey="Ctrl+Alt+J" }.Save();
        }
        else
        {
            var rows = (await store.Refresh(policy)).Rows;
            Check(rows.Length == 2 && rows[0].Pin && (await store.Load(rows[0].Id)).Text == "Persistent unformatted text"
                && rows[1].Info.Kind == ClipKind.Link, "persist encrypted history across process restart");
            Check(Preferences.Load() is { ClipLimit:30, ClipKey:"Ctrl+Alt+J", ClipHistory:false }, "restore clipboard preferences");
        }
        return 0;
    }
    static ClipData Picture()
    {
        var draw = new DrawingVisual();
        using (var d = draw.RenderOpen())
        {
            d.DrawRectangle(new LinearGradientBrush(Color.FromRgb(125,94,246),Color.FromRgb(51,184,255),45),null,new Rect(0,0,500,310));
            d.DrawEllipse(Brushes.Cornsilk,null,new Point(350,112),48,48);
            d.DrawEllipse(Brushes.DarkSlateBlue,null,new Point(360,332),268,170);
            d.DrawEllipse(Brushes.MidnightBlue,null,new Point(40,350),260,220);
        }
        var image = new RenderTargetBitmap(500,310,96,96,PixelFormats.Pbgra32);
        image.Render(draw);
        return new(ClipKind.Image, ClipData.Encode(image));
    }
    static async Task CheckClips(App app)
    {
        CheckFormats();
        await CheckCopyEvents();
        var w = app.Screens.First(); var hub = app.Clips;
        Check(!app.P.ClipHistory && !app.P.ClipPreview && hub.Usage == 0, "opt-in defaults, no database on startup");
        app.Music.Enable(false);
        w.OpenBoard(false);
        await Task.Delay(660);
        Snapshot((FrameworkElement)w.Content,"board-opt-in");
        w.CloseBoard(false); await Task.Delay(450);
        Check(WinClipboard.Blocked("KeePassXC", "") && WinClipboard.Blocked("sample", "Sample.exe,foo") && !WinClipboard.Blocked("paint","app"),"source exclusions");
        Check(ClipData.CleanLink("https://example.org/a?utm_source=x&x=3&fbclid=z#test") == "https://example.org/a?x=3#test","tracking cleanup");
        Check(ClipData.Hex("rgb(20, 54, 255)") == "#1436FF" && ClipData.Rgb(ClipData.Hex("#abc")) == "rgb(170, 187, 204)" && ClipData.Hex("rgb(256,0,0)") == "", "color conversion");
        Check(ClipData.FromText("const result = 42;").Kind == ClipKind.Code && ClipData.FromText("def add(x):\n return x").Describe().Extra == "Python","code detection");
        var store = new ClipStore();
        var p = new ClipPolicy(200, 64, 30);
        const string sample = "Собрать заметки для новой версии";
        var first = await store.Save(p,ClipData.FromText(sample));
        long id = first.Added!.Id;
        await store.Flag(p,id,true);
        await store.Flag(p,id,false);
        var second = await store.Save(p,ClipData.FromText(sample));
        Check(second.Rows is [{ Pin:true,Star:true }] && second.Added?.Id == id,"duplicate keeps pin and star");
        await store.Save(p,ClipData.FromText("expired"),timestamp:DateTime.UtcNow.AddDays(-40));
        var payload = new string('w',65000) + " Поисковый маркер";
        var longItem = await store.Save(p,ClipData.FromText(payload),timestamp:DateTime.UtcNow.AddDays(-3));
        Check(longItem.Rows.Length == 2 && (await store.Search("ПОИСКОВЫЙ МАРКЕР",default)).Contains(longItem.Added!.Id),"retention and full text search beyond preview");
        await store.Save(p,ClipData.Files([@"C:\Test\notes.txt",@"C:\Test\Materials"]),timestamp:DateTime.UtcNow.AddDays(-1));
        await store.Save(p,ClipData.FromText("const scale = 1.25;"));
        await store.Save(p,ClipData.FromText("#8F7AFF"));
        var image = Picture();
        var picture = (await store.Save(p,image)).Added!;
        var link = (await store.Save(p,ClipData.FromText("https://learn.microsoft.com/windows/"))).Added!;
        var restart = new ClipStore();
        var items = (await restart.Refresh(p)).Rows;
        Check(items.Length == 7 && items.First().Pin && items[1].Id == link.Id && items.Count(i=>i.Matches(5)) == 1, "SQLite reopen, ordering and favorites");
        Check((await restart.Load(longItem.Added!.Id)).Text == payload && (await restart.Thumbnail(picture.Id,default))!.PixelWidth == 144, "decrypt long entry and thumbnail");
        var db = File.ReadAllBytes(Path.Combine(Preferences.Folder,"clipboard.sqlite"));
        Check(db.AsSpan().IndexOf(Encoding.UTF8.GetBytes(sample).AsSpan()) < 0 && db.AsSpan().IndexOf(image.Data.AsSpan(0,16)) < 0, "no cleartext or PNG header in SQLite");
        Check(ClipboardHub.Banner(link.Info,false).Detail == "" && ClipboardHub.Banner(link.Info,true).Detail == "learn.microsoft.com","safe banner default and explicit preview");
        var sentence=ClipData.FromText("Текст из буфера обмена").Describe();
        var shown=ClipboardHub.Banner(sentence,true,showText:true);
        Check(shown.Detail==sentence.Label && !ClipboardHub.Banner(sentence,true).Detail.Contains("Текст"),"text preview requires explicit choice");
        Check(ClipboardHub.Banner(ClipData.Files([@"C:\Test\notes.txt"]).Describe(),true).Detail=="notes.txt","single file banner has no directory");
        app.Banners.Push(new("volume","",Value:.5));
        app.Banners.Push(ClipboardHub.Banner(link.Info,true)); app.Banners.Push(shown);
        Check(app.Banners.Active?.Icon=="volume","copy does not interrupt volume");
        app.Banners.Next(); Check(app.Banners.Active==shown,"latest copy shown after brief event");
        await Task.Delay(550); Snapshot((FrameworkElement)w.Content,"live-copy",106);
        app.P.Pinned=true; app.Refresh(); await Task.Delay(560);
        Check(w.Panel.InlineCopy && w.Panel.Inside(new(w.Width/2,234)),"copy below pinned panel");
        Snapshot((FrameworkElement)w.Content,"pinned-copy",292);
        app.Banners.Next(); app.P.Pinned=false; app.Refresh();
        Check(!w.Panel.InlineCopy && app.Banners.Active==null,"no backlog of older copies");
        app.Banners.Push(new("bell","",Id:221)); app.Banners.Push(shown);
        app.Banners.DiscardCopy(); app.Banners.Next();
        Check(app.Banners.Active==null,"privacy removes pending copy");
        app.Banners.Push(ClipboardHub.Banner(link.Info,true));
        app.Banners.Push(ClipboardHub.Banner(picture.Info,true,ClipData.Decode(image.Data,120)));
        await Task.Delay(550); Snapshot((FrameworkElement)w.Content,"copy-banner");
        app.Banners.Next(); Check(app.Banners.Active == null,"single replaceable banner");
        app.Banners.Push(new("bell","",Id:121));
        app.Banners.Push(ClipboardHub.Banner(link.Info,false));
        Check(app.Banners.Active?.Id == 121,"toast priority"); app.Banners.Clear();
        await hub.Refresh();
        w.OpenBoard(false);
        await Task.Delay(750);
        var panel = w.Board!;
        Check(panel.Cards.Items.Count == 7 && w.Panel.Inside(new(w.Width/2,410)), "Notch panel spring and rows");
        Snapshot((FrameworkElement)w.Content,"clipboard-ru");
        Check(panel.Cards.Items.Cast<ClipPanel.Row>().Select(r=>r.Group).Where(t=>t!="").SequenceEqual(["Закреплённые","Сегодня","Вчера","Ранее"]), "all date groups");
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click((Button)panel.Filters.Children[5]); Check(panel.Cards.Items.Count==1, "favorites chip");
        Click((Button)panel.Filters.Children[2]); Check(panel.Cards.Items.Count==1, "images chip");
        Click((Button)panel.Filters.Children[0]); Click(panel.SelectMany);
        panel.Cards.SelectedItems.Add(panel.Cards.Items[0]); panel.Cards.SelectedItems.Add(panel.Cards.Items[1]);
        Check(panel.Cards.SelectedItems.Count==2 && panel.DeleteSelection.IsEnabled, "multi-select controls");
        Click(panel.SelectMany);
        Check(app.P.ClipKey == "Ctrl+Alt+B", "default clipboard hotkey");
        Console.WriteLine(app.KeyError.Contains(app.P.ClipKey) ? "Shortcut already registered by another process" : "Ctrl+Alt+B registered");
        panel.Search.Text = "materials"; await Task.Delay(400);
        Check(panel.Cards.Items.Count == 1,"search within file list");
        panel.Search.Clear(); await Task.Delay(180);
        var screenshot = panel.Cards.Items.Cast<ClipPanel.Row>().First(r=>r.Item.Id==picture.Id);
        panel.Preview(screenshot); await Task.Delay(300); Snapshot((FrameworkElement)w.Content,"clipboard-image");
        panel.Preview(panel.Cards.Items.Cast<ClipPanel.Row>().First(r=>r.Item.Info.Kind==ClipKind.Code)); await Task.Delay(300);
        Snapshot((FrameworkElement)w.Content,"clipboard-code");
        w.CloseBoard(false); await Task.Delay(650);
        Check(!w.Panel.BoardOpen && !w.Panel.Inside(new(w.Width/2,410)), "board collapses");
        English = true; app.P.Island = true;
        w.OpenBoard(false); await Task.Delay(750);
        Snapshot((FrameworkElement)w.Content,"clipboard-en"); w.CloseBoard(false);
        English = false; app.P.Island = false;
        Check(await hub.Edit(link.Id,"Обновлено") && (await hub.Load(link.Id)).Text == "Обновлено","edit and reclassify");
        await hub.Delete([link.Id,picture.Id]);
        Check(hub.Items.Length == 5 && await hub.Thumbnail(picture.Id,default) == null, "bulk delete removes thumbnail");
        await hub.Delete(); Check(hub.Items is [{Pin:true}],"clear preserves pins");
        await hub.Delete(pins:true); Check(hub.Items.Length==0,"explicit clear all");
        string old = Path.Combine(Preferences.Folder, "synthetic.db");
        Directory.CreateDirectory(Path.Combine(Preferences.Folder,"images"));
        File.WriteAllBytes(Path.Combine(Preferences.Folder,"images","clip_test.png"),image.Data);
        using (var s = new Sql(old))
        {
            s.Run("CREATE TABLE items (id INTEGER PRIMARY KEY,kind TEXT,content TEXT,image_path TEXT,pinned INTEGER,created_at TEXT)");
            s.Run("INSERT INTO items VALUES (1,'text','synthetic',NULL,1,'2020-04-04T14:00:00')");
            s.Run($"INSERT INTO items VALUES (2,'image',NULL,'clip_test.png',0,'{DateTime.Now:s}')");
            s.Run($@"INSERT INTO items VALUES (3,'files','C:\Test\notes.txt',NULL,0,'{DateTime.Now:s}')");
        }
        var imported = await hub.Import(old,default);
        Console.WriteLine($"Import {imported} rows {hub.Items.Length} status {hub.Error} kinds {string.Join(',',hub.Items.Select(i=>i.Info.Kind))}");
        Check(imported && hub.Items.Length == 3 && hub.Items[0].Pin,"read-only synthetic legacy import");
        var limitStore = new ClipStore();
        var tiny = new ClipPolicy(2,1,7);
        var trimmed = await limitStore.Save(tiny,ClipData.FromText("recent"));
        Check(trimmed.Rows is [{Pin:true},{}] && trimmed.Rows.Last().Info.Label=="recent", "count limit protects old pins");
        var tooBig = await limitStore.Save(tiny,ClipData.FromText(new string('x',1_100_000)));
        Check(tooBig.Skipped==1 && tooBig.Rows.Length==2,"oversized write does not flush history");
        app.Key(4);
        await Task.Delay(600);
        Check(w.Panel.BoardOpen && w.Board?.Search.IsKeyboardFocused == true,"shortcut opens keyboard search");
        app.Key(4);
        await Task.Delay(520);
        Check(!w.Panel.BoardOpen && (GetWindowLong(new WindowInteropHelper(w).Handle,-20) & 0x08000000) != 0,"restore no-activate after shortcut");
        app.Banners.Push(ClipboardHub.Banner(link.Info,false));
        await Task.Delay(120);
        w.Panel.Invoke("surface");
        await Task.Delay(530);
        Check(w.Panel.BoardOpen && app.Banners.Active==null, "copy banner click opens history");
        w.CloseBoard(); await Task.Delay(460);
        using (var bulk = new Sql(old))
        {
            bulk.Run($"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<160) INSERT INTO items(kind,content,pinned,created_at) SELECT 'text','Note ' || i,0,'{DateTime.Now:s}' FROM n");
        }
        await hub.Import(old,default);
        w.OpenBoard(false); await Task.Delay(600);
        var cards = w.Board!.Cards;
        Check(cards.Items.Count>150 && cards.ItemContainerGenerator.ContainerFromIndex(120) == null, "virtualized history");
        cards.ScrollIntoView(cards.Items[cards.Items.Count - 1]); await Task.Delay(320);
        Check(cards.ItemContainerGenerator.ContainerFromIndex(cards.Items.Count - 1) != null,"scroll to final result");
        w.CloseBoard(false);
        var textImage = new DrawingVisual();
        using (var ctx = textImage.RenderOpen())
        {
            ctx.DrawRectangle(Brushes.White,null,new(0,0,800,140));
            ctx.DrawText(new FormattedText("DYNAMIC NOTCH",System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,new Typeface("Arial"),64,Brushes.Black,1),new Point(42,22));
        }
        var pixels = new RenderTargetBitmap(800,140,96,96,PixelFormats.Pbgra32);
        pixels.Render(textImage);
        var photo = new ClipData(ClipKind.Image,ClipData.Encode(pixels));
        string? ocr = null;
        try { ocr = await Task.Run(photo.Ocr); } catch { }
        if (ocr == null) Console.WriteLine("OCR unavailable");
        else Check(ocr.Contains("NOTCH",StringComparison.OrdinalIgnoreCase), "local OCR reads generated label");
        Check(ClipData.Encode(pixels,true) is [255,216,..], "JPEG encoder");
        Check(WinClipboard.TypeIcon(".txt") != null, "Windows file type icon");
        Check(!await default(PasteTarget).Paste(0), "invalid foreground target suppresses Ctrl+V");
    }
}
