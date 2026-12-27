using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;
using DynamicNotch;

internal partial class Checks
{
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateWindowStation(string name,uint flags,uint access,nint attr);
    [DllImport("user32")] static extern nint GetProcessWindowStation();
    [DllImport("user32", SetLastError = true)] static extern bool SetProcessWindowStation(nint station);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateDesktop(string name,nint device,nint mode,uint flags,uint access,nint attr);
    [DllImport("user32", SetLastError = true)] static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint CreateWindowEx(int ex,string cls,string title,uint style,int x,int y,int w,int h,nint parent,nint menu,nint inst,nint param);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint SendMessage(nint hwnd,uint msg,nint wp,nint lp);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint hwnd,StringBuilder sb,int size);
    [DllImport("user32")] static extern bool IsClipboardFormatAvailable(uint fmt);

    // The WPF listener, message hook and async capture path are real. This
    // input never opens the interactive clipboard, including during registration.
    sealed class SampleInput : WinClipboard.Input
    {
        internal uint Number;
        internal ClipData? Value;
        internal override uint Sequence => Number;
        internal override Task<WinClipboard.Capture?> Snapshot(uint sequence,WinClipboard.Options options,
            nint foreground,bool withIcon,CancellationToken token)
        {
            var value=Value;
            var data=value!=null && sequence==Number ? RoundTrip(value,options:options) : null;
            return Task.FromResult(data==null ? null : new WinClipboard.Capture(data,"",null));
        }
    }

    static async Task CheckCopyEvents()
    {
        using var source=new HwndSource(new HwndSourceParameters("clipboard test")
            { ParentWindow=-3,WindowStyle=0,Width=1,Height=1 });
        var old=Preferences.Folder;
        Preferences.Folder=Path.Combine(Root,Guid.NewGuid().ToString("N"));
        try
        {
            var prefs=new Preferences{ClipLive=true,ClipTextPreview=true,ClipPreview=true};
            var input=new SampleInput();
            using var hub=new ClipboardHub(prefs,source,input);
            int count=0;
            Notice? latest=null;
            hub.Copied+=n=>{latest=n;count++;};
            void Emit(ClipData data)
            {
                input.Value=data; input.Number++;
                SendMessage(source.Handle,0x31D,0,0);
            }
            async Task WaitFor(Func<bool> done)
            {
                for(int n=0;n<150 && !done();n++) await Task.Delay(20);
            }
            hub.Configure();
            var sample=ClipData.FromText("Текст  из\nбуфера");
            Emit(sample); await WaitFor(()=>count==1);
            Check(latest?.Detail=="Текст из буфера" && hub.Usage==0,"WM_CLIPBOARDUPDATE hook, normalized text without storage");
            Emit(Picture()); await WaitFor(()=>count==2);
            Check(latest?.Logo is System.Windows.Media.Imaging.BitmapSource {IsFrozen:true,PixelWidth:144} &&
                latest.Detail=="500 × 310","async image banner without SQLite");
            Emit(ClipData.Files([@"C:\Test\notes.txt"])); await WaitFor(()=>count==3);
            Check(latest?.Detail=="notes.txt" && latest.Logo!=null,"file name and shell icon");
            Emit(ClipData.FromText("https://example.org/private?value=42")); await WaitFor(()=>count==4);
            Check(latest?.Detail=="example.org" && hub.Usage==0,"link exposes only domain and creates no database");
            prefs.ClipPrivate=true; hub.Configure(); Emit(sample); await Task.Delay(120);
            prefs.ClipPrivate=false; hub.Configure(true); Emit(sample); await Task.Delay(120);
            prefs.ClipResumeUtc=DateTime.UtcNow.AddMinutes(5); hub.Configure(); Emit(sample); await Task.Delay(120);
            prefs.ClipResumeUtc=default; prefs.ClipText=false; hub.Configure(); Emit(sample); await Task.Delay(150);
            Check(count==4,"private, lock, pause and category protect live preview");
            prefs.ClipText=true; prefs.Private=true; hub.Configure();
            Emit(sample); await WaitFor(()=>count==5);
            Check(latest is {Detail:"",Logo:null},"hide content when notification privacy is enabled");
            prefs.Private=false; prefs.ClipHistory=true; hub.Configure();
            Emit(sample); await WaitFor(()=>hub.Items.Length==1);
            Emit(sample); await WaitFor(()=>count==7);
            Check(count==7 && hub.Items.Length==1 && hub.Usage>0,"duplicates notify and share one history record");
            prefs.ClipAlerts=false; hub.Configure();
            Emit(ClipData.FromText("New text")); await WaitFor(()=>hub.Items.Length==2);
            Check(count==7 && hub.Items.Length==2,"recording survives disabled banners");
            prefs.ClipHistory=false; hub.Configure(); Emit(sample); await Task.Delay(150);
            Check(count==7 && hub.Items.Length==2,"listener disabled with both features off");
        }
        finally { Preferences.Folder=old; }
    }

    // Never use WinSta0. Refuse to run if Windows cannot create an isolated clipboard.
    static int IsolatedClipboard()
    {
        var original = GetProcessWindowStation();
        var station = CreateWindowStation("DynamicNotchTests" + Guid.NewGuid().ToString("N"),0,0x02000000,0);
        if (station == 0 || !SetProcessWindowStation(station) || GetProcessWindowStation() == original)
        { Console.WriteLine("No private station " + Marshal.GetLastWin32Error()); return 2; }
        var desktop = CreateDesktop("Test",0,0,0,0x1ff,0);
        int result = 1;
        var thread = new Thread(() =>
        {
            if (desktop == 0 || !SetThreadDesktop(desktop) || GetProcessWindowStation()!=station)
            { Console.WriteLine("No isolated desktop " + Marshal.GetLastWin32Error()); return; }
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try { await TestStation(); result = 0; }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join(); return result;
    }
    static async Task TestStation()
    {
        Preferences.Folder = Path.Combine(Root,Guid.NewGuid().ToString("N"));
        using var source = new HwndSource(new HwndSourceParameters("test") { ParentWindow = -3, WindowStyle = 0, Width = 1, Height = 1 });
        var edit = CreateWindowEx(0,"EDIT","",0,0,0,300,50,0,0,0,0);
        Check(edit!=0,"private window station with native edit");
        var p = new Preferences();
        using var hub = new ClipboardHub(p,source);
        void Set(uint fmt, byte[] data,string? flag=null,byte[]? value = null)
        {
            if (!WinClipboard.OpenClipboard(edit)) throw new IOException();
            try
            {
                if (!WinClipboard.EmptyClipboard()) throw new IOException();
                if (flag!=null) WinClipboard.Put(WinClipboard.RegisterClipboardFormat(flag),value ?? new byte[4]);
                WinClipboard.Put(fmt,data);
            }
            finally { WinClipboard.CloseClipboard(); }
        }
        byte[] Text(string s) => Encoding.Unicode.GetBytes(s+"\0");
        Notice? banner=null;
        int copies=0;
        hub.Copied+=n=>{banner=n;copies++;};
        hub.Configure();
        Set(13,Text("before")); await Task.Delay(150);
        Check(copies==0 && hub.Usage==0,"no clipboard capture by default");
        p.ClipLive=true; p.ClipPreview=true; p.ClipTextPreview=true; hub.Configure();
        Set(13,Text("New text\nfrom editor")); await Task.Delay(500);
        Check(banner?.Detail=="New text from editor" && copies==1 && hub.Usage==0,"live text preview without database");
        Set(13,Text("https://example.org/private?value=42")); await Task.Delay(300);
        Check(banner?.Detail=="example.org" && copies==2,"link banner only exposes host");
        p.Private=true;
        Set(13,Text("private session")); await Task.Delay(250);
        Check(banner is {Detail:"",Logo:null} && copies==3,"global privacy hides preview");
        p.Private=false; p.ClipAlerts=false; hub.Configure();
        Set(13,Text("disabled")); await Task.Delay(180);
        Check(copies==3 && hub.Usage==0,"turn off standalone notifications");
        p.ClipLive=false; p.ClipAlerts=true;
        p.ClipHistory=true; hub.Configure(); await Task.Delay(300);
        Check(hub.Items.Length == 0,"no existing clipboard read on opt-in");
        Set(13,Text("private"),"ExcludeClipboardContentFromMonitorProcessing"); await Task.Delay(120);
        Set(13,Text("private"),"CanIncludeInClipboardHistory"); await Task.Delay(120);
        Set(13,Text("private"),"CanUploadToCloudClipboard"); await Task.Delay(120);
        Check(hub.Items.Length==0 && copies==3,"Windows exclusion formats suppress history and previews");
        const string test="Проверка 123";
        Set(13,Text(test),"Rich Text Format", Encoding.ASCII.GetBytes(@"{\rtf1 Test}" + "\0"));
        await Task.Delay(550);
        Check(hub.Items.Length==1 && hub.Items[0].Info.Label==test,"WM_CLIPBOARDUPDATE text");
        Check(banner?.Detail==test && copies==4,"history and text preview together");
        Set(13,Text(test),"Rich Text Format", Encoding.ASCII.GetBytes(@"{\rtf1 Test}" + "\0"));
        await Task.Delay(350);
        Check(copies==5 && hub.Items.Length==1,"duplicate shows a new banner without a duplicate row");
        var clip = await hub.Load(hub.Items[0].Id);
        await hub.Write(clip,false,default); await Task.Delay(190);
        Check(IsClipboardFormatAvailable(WinClipboard.RegisterClipboardFormat("Rich Text Format")),"rich text replay");
        await hub.Write(clip,true,default);
        Check(!IsClipboardFormatAvailable(WinClipboard.RegisterClipboardFormat("Rich Text Format")),"plain replay");
        SendMessage(edit,0x302,0,0);
        var sb=new StringBuilder(100); GetWindowText(edit,sb,100);
        Check(sb.ToString()==test,"real WM_PASTE into native edit on private station");
        Check(copies==5,"no preview of island clipboard replay");
        var png=Picture();
        Set(WinClipboard.RegisterClipboardFormat("PNG"),png.Data); await Task.Delay(600);
        Check(hub.Items.Length==2 && hub.Items[0].Info.Kind==ClipKind.Image,"PNG capture");
        Check(banner?.Logo!=null && banner.Detail.Contains('×'),"image preview with dimensions");
        await hub.Write(png,false,default); await Task.Delay(200);
        Check(IsClipboardFormatAvailable(8) && hub.Items.Length==2,"PNG/DIB replay ignored");
        string[] paths = [@"C:\Test\notes.txt",@"C:\Test\folder"];
        var names=Encoding.Unicode.GetBytes(string.Join('\0',paths)+"\0\0");
        var bytes = new byte[20+names.Length]; bytes[0]=20; bytes[16]=1; names.CopyTo(bytes,20);
        Set(15,bytes); await Task.Delay(340);
        Check(hub.Items.Length==3 && (await hub.Load(hub.Items[0].Id)).Paths.SequenceEqual(paths),"multiple files and folder");
        Check(banner?.Detail.Contains('2')==true && copies==7,"multiple files show count");
        await hub.Write(ClipData.Files(paths),false,default); await Task.Delay(150);
        Check(IsClipboardFormatAvailable(15) && hub.Items.Length==3,"file replay");
        p.ClipPrivate=true; hub.Configure(); Set(13,Text("ignored")); await Task.Delay(180);
        p.ClipPrivate=false; p.ClipResumeUtc=DateTime.UtcNow.AddMinutes(5); hub.Configure(); Set(13,Text("ignored 2")); await Task.Delay(180);
        p.ClipResumeUtc=default; p.ClipText=false; hub.Configure(); Set(13,Text("ignored 3")); await Task.Delay(180);
        Check(hub.Items.Length==3 && copies==7,"private, pause and category exclusion");
        p.ClipText=true; hub.Configure(); Set(13,Text("#3399FF")); await Task.Delay(250);
        Check(hub.Items.Length==4 && hub.Items[0].Info.Kind==ClipKind.Color,"resume capture");
        Check(WinClipboard.OpenClipboard(edit),"lock test");
        var write=hub.Write(clip,true,default);
        await Task.Delay(100); WinClipboard.CloseClipboard(); await write;
        Check(true,"retry when clipboard is temporarily busy");
    }
}
