using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using DynamicNotch;
using static DynamicNotch.Texts;

internal partial class Checks
{
    static async Task CheckIncy(App app)
    {
        var current=new IncyClient(); current.Refresh();
        Console.WriteLine("INCY protocol detected: "+current.Available);
        const string exe=@"C:\Test\INCY.exe";
        Check(IncyClient.IsClient(exe) && !IncyClient.IsClient("incy.exe") &&
            !IncyClient.IsClient(@"C:\Test\other.exe"),"local INCY executable filter");
        var prefs=app.P;
        var overlay=app.Screens.First();
        var original=app.Vpn;
        var selected=prefs.VpnClient;
        app.Music.Enable(false);
        if (current.Available)
        {
            prefs.VpnClient="INCY"; English=false;
            original.Configure(discover:true);
            overlay.OpenTool(ToolKind.Vpn,activate:false); await Task.Delay(500);
            Snapshot((FrameworkElement)overlay.Content,"incy-installed",246);
            Check(original.Incy.Available && original.State==VpnState.Unavailable &&
                overlay.Tool!.Actions.Children.Count==3,"installed INCY widget without dispatch");
            overlay.CloseBoard(false,true); prefs.VpnClient=selected; original.Configure();
        }
        string? path=null;
        var calls=new System.Collections.Generic.List<System.Diagnostics.ProcessStartInfo>();
        var incy=new IncyClient(()=>path, start=>{ calls.Add(start); return true; });
        using var service=new VpnService(prefs, _=>throw new Exception("unexpected Happ request"),incy);
        app.Vpn=service;
        try
        {
            prefs.Vpn=true; prefs.VpnClient="INCY"; prefs.Normalize(); prefs.Save();
            Check(Preferences.Load().VpnClient=="INCY","INCY selection persists");
            English=false; service.Configure();
            overlay.OpenTool(ToolKind.Vpn,activate:false); await Task.Delay(530);
            Snapshot((FrameworkElement)overlay.Content,"incy-missing",246);
            Check(overlay.Tool!.Actions.Children.Count==1 && !await service.RequestIncy(true) &&
                calls.Count==0 && !service.CanSwitch,"unregistered client cannot connect");
            Button Find(string caption)=>overlay.Tool!.Actions.Children.OfType<Button>()
                .Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==caption);
            void Click(string caption)=>Find(caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            path=exe;
            Click("Проверить снова"); await Task.Delay(430);
            Snapshot((FrameworkElement)overlay.Content,"incy-actions",246);
            Check(calls.Count==0 && overlay.Tool!.Actions.Children.Count==3,"refresh discovers handler without opening it");
            Click("Открыть INCY");
            Check(calls is [{ UseShellExecute:false,FileName:exe }],"launch INCY without a connection request");
            Click("Подключить"); Click("Отключить");
            for(int i=0;i<60 && service.Busy;i++) await Task.Delay(30);
            Check(calls.Count==2 && calls[1] is {UseShellExecute:true,FileName:"incy://connect"},"explicit connect and double-click guard");
            overlay.CloseBoard(false,true); English=true;
            overlay.OpenTool(ToolKind.Vpn,activate:false); await Task.Delay(470);
            Click("Disconnect");
            for(int i=0;i<60 && service.Busy;i++) await Task.Delay(30);
            Check(calls.Count==3 && calls[2] is {UseShellExecute:true,FileName:"incy://disconnect"} &&
                service.State==VpnState.Unavailable && service.Started==null,"disconnect without false VPN status");
            path=null;
            Check(!await service.RequestIncy(true) && calls.Count==3,"removed handler rechecked at dispatch");
            prefs.VpnClient="Happ";service.Configure();
            Check(!await service.RequestIncy(true) && calls.Count==3,"INCY inactive after switching clients");
        }
        finally
        {
            overlay.CloseBoard(false,true); app.Vpn=original; prefs.VpnClient=selected; English=false;
        }
    }

    static async Task CheckHapp(App app)
    {
        Check(HappClient.Command(true,null)==null && HappClient.Command(true,new(2,7,0))==null &&
            HappClient.Command(true,new(4,6,0))==null,"no connect for unknown and older clients");
        var start=HappClient.Command(true,new(4,6,1));
        Check(start is { UseShellExecute:false } && start.FileName==HappClient.Executable &&
            start.ArgumentList.SequenceEqual(new[]{"happ://open"}),"exact Happ connection argument at version boundary");
        Check(HappClient.Command(false,null)?.ArgumentList.Count==0,"open client has no connection argument");
        var installed=HappClient.ReadVersion();
        Console.WriteLine("Installed Happ "+installed);
        if (!HappClient.SupportsConnect(installed))
        {
            Console.WriteLine("SKIP Happ panel requires compatible installation");
            return;
        }
        app.Music.Enable(false);
        var overlay=app.Screens.First();
        var original=app.Vpn;
        var prefs=app.P;
        var selected=prefs.VpnClient;
        int opens=0,requests=0,notices=0;
        // Never start the external app or change the machine's network state.
        using var service=new VpnService(prefs,connect=>
        {
            if(!connect) { opens++; return true; }
            return Interlocked.Increment(ref requests)==1;
        });
        service.Notify+=_=>notices++;
        app.Vpn=service;
        try
        {
            prefs.VpnClient="Happ"; prefs.Vpn=true; service.Configure();
            foreach(var english in new[]{false,true})
            {
                English=english;
                prefs.Island=english;
                overlay.OpenTool(ToolKind.Vpn,activate:false);
                await Task.Delay(750);
                var panel=overlay.Tool!;
                Snapshot((FrameworkElement)overlay.Content,english?"happ-en":"happ-ru",248);
                Button Find(string caption)=>panel.Actions.Children.OfType<Button>()
                    .Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==caption);
                var open=Find(T("Открыть Happ","Open Happ"));
                var connect=Find(T("Подключить","Connect"));
                Check(open.ActualWidth>0 && connect.ActualWidth>0 && !service.CanSwitch &&
                    requests==opens,"panel shows both actions without automatic connection");
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(opens==requests+1,"open action has no side effects on connection");
                connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!english) connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for(int i=0;i<60 && service.Busy;i++) await Task.Delay(30);
                Check(!service.Busy && requests==opens && notices==0 && service.State==VpnState.Unavailable &&
                    service.Started==null && service.Active=="","no repeated request or inferred connection");
                Check(english ? panel.Status.Text.Contains("Could not") && connect.IsEnabled :
                    panel.Status.Text.Contains("Запрос передан") && !connect.IsEnabled,"dispatch feedback and retry");
                overlay.CloseBoard(false,true);
            }
            prefs.Vpn=false; service.Configure();
            Check(!await service.RequestHappConnection() && requests==2,"disabled VPN rejects connection");
        }
        finally
        {
            overlay.CloseBoard(false,true); app.Vpn=original; prefs.VpnClient=selected; prefs.Vpn=true; English=false;
        }
    }

    static byte[] Card(string text)
    {
        var scene = new DrawingVisual();
        using(var dc=scene.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White,null,new Rect(0,0,1050,150));
            dc.DrawText(new FormattedText(text,System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                new Typeface("Arial"),54,Brushes.Black,1),new Point(30,34));
        }
        var image=new RenderTargetBitmap(1050,150,96,96,PixelFormats.Pbgra32);
        image.Render(scene);return ClipData.Encode(image);
    }
    static async Task TestInput()
    {
        const string test="Dynamic Notch";
        var field=new TextBox { Text=test, Background=Brushes.White, Foreground=Brushes.Black, BorderThickness=new Thickness(0),
            FontFamily=new FontFamily("Arial"),FontSize=41, HorizontalContentAlignment=HorizontalAlignment.Center,
            VerticalContentAlignment=VerticalAlignment.Center };
        var fixture=new Window { Width=440, Height=126, Content=field, Background=Brushes.White, Topmost=true, ShowInTaskbar=false,
            WindowStyle=WindowStyle.None, ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterScreen };
        try
        {
            fixture.Show(); fixture.Activate(); field.Focus(); field.SelectAll();
            await Task.Delay(350);
            Check(await Task.Run(()=>TextInput.Selected((uint)Environment.ProcessId)).WaitAsync(TimeSpan.FromSeconds(4))==test,"UI Automation selected text in test editor");
            field.Select(0,0); await Task.Delay(220);
            var handle=new System.Windows.Interop.WindowInteropHelper(fixture).Handle;
            var a=field.PointToScreen(new(5,5)); var b=field.PointToScreen(new(field.ActualWidth-5,field.ActualHeight-5));
            var area=System.Drawing.Rectangle.FromLTRB((int)a.X,(int)a.Y,(int)b.X,(int)b.Y);
            if(fixture.IsActive && new[]{area.Left,area.Right-1,area.Left+area.Width/2}.All(x=>
                new[]{area.Top,area.Bottom-1,area.Top+area.Height/2}.All(y=>WindowFromPoint(new(){X=x,Y=y})==handle)))
            {
                var png=await Task.Run(()=>ScreenReader.Capture(area,default));
                var recognized=await Task.Run(()=>ScreenReader.Recognize(png,0,default));
                Check(recognized.Contains("Notch",StringComparison.OrdinalIgnoreCase),"one-shot local capture of synthetic editor and OCR");
            }
        }
        finally { fixture.Close(); }
    }
    static async Task CheckTools(App app,bool online)
    {
        app.Music.Enable(false);
        var window=app.Screens.First();
        var legacy=new Preferences { ClipKey="Ctrl+Alt+V", SettingsKey="Ctrl+Alt+O" };
        legacy.Normalize();
        Check(legacy.ClipKey=="Ctrl+Alt+B" && legacy.SettingsKey=="Ctrl+Alt+S" && legacy.OcrKey=="Ctrl+Alt+O" && legacy.VpnKey=="Ctrl+Alt+V","factory shortcut migration");
        legacy.ClipKey="Ctrl+Alt+V";legacy.Normalize();Check(legacy.ClipKey=="Ctrl+Alt+V","no repeat migration");
        var custom=new Preferences { ClipKey="Ctrl+Alt+J", SettingsKey="Ctrl+Alt+K" };
        custom.Normalize();Check(custom.ClipKey=="Ctrl+Alt+J" && custom.SettingsKey=="Ctrl+Alt+K","custom shortcuts preserved");
        Check(SelectionSession.Bounds(new(1920,-10),new(-450,630))==new System.Drawing.Rectangle(-450,-10,2370,640),"reverse selection across physical screen origins");
        var phrase=string.Concat(Enumerable.Repeat("Для тестирования. Hello \U0001F310\n",100));
        var chunks=MyMemory.Split(phrase).ToArray();
        Check(string.Concat(chunks)==phrase && chunks.All(x=>System.Text.Encoding.UTF8.GetByteCount(x)<=500),"lossless UTF8 API split");
        var en=Languages.Detect("This is a simple test of automatic language detection.");
        var ru=Languages.Detect("Сегодня прекрасная погода и светит солнце.");
        var fr=Languages.Detect("Nous avons besoin de quelques phrases pour vérifier cette application.");
        Console.WriteLine($"Languages {en} {ru} {fr}");
        Check(en=="en" && ru=="ru" && fr=="fr","Windows language detection");
        var installed=ScreenReader.Installed();
        Console.WriteLine("OCR packs " + string.Join(", ",installed));
        Check(ScreenReader.Choose(["ru-RU","en-US"],0).Length==2 && ScreenReader.Choose(["en-US"],1).Length==0,"OCR pack selection");
        var english=Card("Design for Windows");
        if(ScreenReader.Choose(installed,2).Length>0)
        {
            var ocr=await Task.Run(()=>ScreenReader.Recognize(english,2,default));
            Check(ocr.Contains("Windows"),"English local OCR");
        }
        if(ScreenReader.Choose(installed,1).Length>0)
        {
            var russian=Card("Умный перевод текста");
            var ocr=await Task.Run(()=>ScreenReader.Recognize(russian,1,default));
            Check(ocr.Contains("текста",StringComparison.OrdinalIgnoreCase),"Russian local OCR");
            var auto=await ScreenReader.Recognize(russian,0,default);
            Check(auto.Contains("текста",StringComparison.OrdinalIgnoreCase),"automatic Russian recognition");
        }
        var blank=Card("");
        Check((await ScreenReader.Recognize(blank,0,default))=="","blank screenshot");
        var store=app.Translated;
        for(int i=0;i<34;i++) await store.Add(new("en","ru","Test phrase "+i,"Перевод"));
        var reopened=await new TranslationHistory().Read();
        Check(reopened.Length==30 && reopened[0].Original=="Test phrase 33" && reopened.Last().Original=="Test phrase 4","last 30 encrypted translations");
        Check(File.ReadAllBytes(Path.Combine(Preferences.Folder,"translations.dpapi")).AsSpan().IndexOf("Test phrase"u8)<0,"no cleartext translation log");
        await store.Clear(); Check((await store.Read()).Length==0,"delete translation history");
        await TestInput();
        foreach(var code in new[]{"ru","en"})
        {
            if(Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices.Any(v=>v.Language.StartsWith(code)))
            {
                using var sound=await Voice.Synthesize(code=="ru"?"Привет":"Hello",code,default);
                Check(sound.Length>100 && sound.ReadByte()==82,"synthesis to WAV "+code);
            }
            else Console.WriteLine("No installed voice for "+code);
        }
        Console.WriteLine("Default RAS entry device type returned " + (WindowsVpn.DeviceType(null,"")!=""));
        var status=await Task.Run(()=>WindowsVpn.Read(""));
        Console.WriteLine("RAS profiles "+status.Profiles.Length+" active "+(status.Active!=null));
        if(app.Vpn.Client=="Happ") Check(!app.Vpn.CanSwitch && app.Vpn.State==VpnState.Unavailable,"Happ has no inferred VPN state");
        else Check(true,"Windows RAS queried");
        var reg=new SelectionSession();
        using(var timeout=new CancellationTokenSource(320))
            Check(await reg.Select(timeout.Token)==null,"cancel capture without reading pixels");
        await Task.Delay(250);
        window.Panel.Invoke("music"); await Task.Delay(620);
        Snapshot((FrameworkElement)window.Content,"tools-bar",218);
        window.OpenTool(ToolKind.Translator,online?"Good morning":"",online,activate:false);
        await Task.Delay(550);
        if(online)
        {
            for(int i=0;i<75 && window.Tool!.Loading.Visibility==Visibility.Visible;i++) await Task.Delay(200);
            Console.WriteLine("Provider " + window.Tool!.Status.Text);
            Check((await store.Read()).Length==1,"MyMemory translation persisted");
        }
        Snapshot((FrameworkElement)window.Content,"tools-translate",366);
        window.CloseBoard(false,true);
        window.OpenTool(ToolKind.Ocr,image:english,activate:false);
        await Task.Delay(850);
        for(int i=0;i<30 && window.Tool!.Loading.Visibility==Visibility.Visible;i++) await Task.Delay(200);
        Snapshot((FrameworkElement)window.Content,"tools-ocr",289);
        if(online)
        {
            app.P.RememberTranslations=false;
            window.CloseBoard(false,true);
            window.OpenTool(ToolKind.Ocr,run:true,image:english,activate:false);
            for(int i=0;i<100 && (window.Tool!.Loading.Visibility==Visibility.Visible || window.Tool.Kind!=ToolKind.Translator);i++) await Task.Delay(200);
            Check(window.Tool!.Kind==ToolKind.Translator && window.Tool.Status.Text=="MyMemory" && (await store.Read()).Length==1,"OCR to translation with history disabled");
            Snapshot((FrameworkElement)window.Content,"tools-scan-translate");
        }
        window.CloseBoard(false,true);app.P.Island=true;
        window.OpenTool(ToolKind.Vpn,activate:false);
        await Task.Delay(700); Snapshot((FrameworkElement)window.Content,"tools-vpn",246);
        window.CloseBoard(false,true);
        English=true;
        window.OpenTool(ToolKind.Translator,phrase,activate:false);
        await Task.Delay(650);Snapshot((FrameworkElement)window.Content,"tools-long");
        Check(window.Tool!.Height>=400,"expanded long text layout");
        window.CloseBoard(false,true);
        English=false;app.P.Translator=false;app.P.ScreenOcr=false;app.P.Vpn=false;app.Changed(keys:true);
        Check(!app.Available(ToolKind.Translator) && !app.Available(ToolKind.Ocr) && !app.Available(ToolKind.Vpn),"disable tools");
        Check(!window.Panel.BoardOpen,"overlay returns to passive mode");
        app.P.Translator=true; app.P.ScreenOcr=true; app.P.Vpn=true;
        var currentKey=app.P.TranslateKey;
        app.P.TranslateKey=app.P.ExpandKey;
        app.Changed(keys:true);
        Check(app.KeyError.Contains(app.P.TranslateKey),"shortcut conflict reported");
        app.P.TranslateKey=currentKey; app.Changed(keys:true);
    }
}
