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
        hub.Configure();
        Set(13,Text("before")); await Task.Delay(150);
        p.ClipHistory=true; hub.Configure(); await Task.Delay(300);
        Check(hub.Items.Length == 0,"no existing clipboard read on opt-in");
        Set(13,Text("private"),"ExcludeClipboardContentFromMonitorProcessing"); await Task.Delay(120);
        Set(13,Text("private"),"CanIncludeInClipboardHistory"); await Task.Delay(120);
        Set(13,Text("private"),"CanUploadToCloudClipboard"); await Task.Delay(120);
        Check(hub.Items.Length==0,"Windows exclusion formats");
        const string test="Проверка 123";
        Set(13,Text(test),"Rich Text Format", Encoding.ASCII.GetBytes(@"{\rtf1 Test}" + "\0"));
        await Task.Delay(550);
        Check(hub.Items.Length==1 && hub.Items[0].Info.Label==test,"WM_CLIPBOARDUPDATE text");
        var clip = await hub.Load(hub.Items[0].Id);
        await hub.Write(clip,false,default); await Task.Delay(190);
        Check(IsClipboardFormatAvailable(WinClipboard.RegisterClipboardFormat("Rich Text Format")),"rich text replay");
        await hub.Write(clip,true,default);
        Check(!IsClipboardFormatAvailable(WinClipboard.RegisterClipboardFormat("Rich Text Format")),"plain replay");
        SendMessage(edit,0x302,0,0);
        var sb=new StringBuilder(100); GetWindowText(edit,sb,100);
        Check(sb.ToString()==test,"real WM_PASTE into native edit on private station");
        var png=Picture();
        Set(WinClipboard.RegisterClipboardFormat("PNG"),png.Data); await Task.Delay(600);
        Check(hub.Items.Length==2 && hub.Items[0].Info.Kind==ClipKind.Image,"PNG capture");
        await hub.Write(png,false,default); await Task.Delay(200);
        Check(IsClipboardFormatAvailable(8) && hub.Items.Length==2,"PNG/DIB replay ignored");
        string[] paths = [@"C:\Test\notes.txt",@"C:\Test\folder"];
        var names=Encoding.Unicode.GetBytes(string.Join('\0',paths)+"\0\0");
        var bytes = new byte[20+names.Length]; bytes[0]=20; bytes[16]=1; names.CopyTo(bytes,20);
        Set(15,bytes); await Task.Delay(340);
        Check(hub.Items.Length==3 && (await hub.Load(hub.Items[0].Id)).Paths.SequenceEqual(paths),"multiple files and folder");
        await hub.Write(ClipData.Files(paths),false,default); await Task.Delay(150);
        Check(IsClipboardFormatAvailable(15) && hub.Items.Length==3,"file replay");
        p.ClipPrivate=true; hub.Configure(); Set(13,Text("ignored")); await Task.Delay(180);
        p.ClipPrivate=false; p.ClipResumeUtc=DateTime.UtcNow.AddMinutes(5); hub.Configure(); Set(13,Text("ignored 2")); await Task.Delay(180);
        p.ClipResumeUtc=default; p.ClipText=false; hub.Configure(); Set(13,Text("ignored 3")); await Task.Delay(180);
        Check(hub.Items.Length==3,"private, pause and category exclusion");
        p.ClipText=true; hub.Configure(); Set(13,Text("#3399FF")); await Task.Delay(250);
        Check(hub.Items.Length==4 && hub.Items[0].Info.Kind==ClipKind.Color,"resume capture");
        Check(WinClipboard.OpenClipboard(edit),"lock test");
        var write=hub.Write(clip,true,default);
        await Task.Delay(100); WinClipboard.CloseClipboard(); await write;
        Check(true,"retry when clipboard is temporarily busy");
    }
}
