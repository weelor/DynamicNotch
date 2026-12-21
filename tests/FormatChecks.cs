using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using DynamicNotch;

internal partial class Checks
{
    [DllImport("kernel32")] static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32")] static extern nint GlobalFree(nint memory);
    [DllImport("kernel32")] static extern nint GlobalLock(nint memory);
    [DllImport("kernel32")] static extern bool GlobalUnlock(nint memory);

    // Use real HGLOBAL and DROPFILES buffers, never the interactive user's clipboard.
    static ClipData? RoundTrip(ClipData input, bool plain = false, string? marker = null, uint? restrict = null,
        WinClipboard.Options? options = null)
    {
        var formats = WinClipboard.Formats(input, plain);
        if (marker != null) formats.Add((WinClipboard.RegisterClipboardFormat(marker),new byte[4]));
        var handles = new Dictionary<uint,nint>();
        try
        {
            foreach (var (format, bytes) in formats)
            {
                if (restrict.HasValue && restrict != format) continue;
                var h = handles[format] = GlobalAlloc(0x42,(nuint)bytes.Length);
                var ptr = GlobalLock(h);
                Marshal.Copy(bytes,0,ptr,bytes.Length);
                GlobalUnlock(h);
            }
            var reader = new WinClipboard.Reader(handles.ContainsKey, key => handles[key]);
            return reader.Snapshot(options ?? new(true,true,true,""))?.Decode();
        }
        finally { foreach (var h in handles.Values) GlobalFree(h); }
    }
    static void CheckFormats()
    {
        var text = ClipData.FromText("Текст\r\n123",Encoding.ASCII.GetBytes(@"{\rtf1 Test}" + "\0"));
        var result = RoundTrip(text)!;
        Check(result.Text == text.Text && result.Rtf != null && result.Rtf.AsSpan().StartsWith(text.Rtf),"Unicode and rich text replay");
        Check(RoundTrip(text,true) is {Rtf:null},"Shift+Enter omits rich text");
        var link = ClipData.FromText("https://example.org/doc?q=4");
        Check(RoundTrip(link)!.Kind==ClipKind.Link && RoundTrip(ClipData.FromText("#73a8fc"))!.Kind==ClipKind.Color,"native link and color formats");
        string[] paths = [@"C:\Test\Письмо.txt",@"C:\Test\Notes"];
        Check(RoundTrip(ClipData.Files(paths))!.Paths.SequenceEqual(paths),"native multiple files and folder via DragQueryFile");
        var image = Picture();
        Check(RoundTrip(image)!.Data.AsSpan().StartsWith(image.Data),"native PNG replay");
        var dib = RoundTrip(image,restrict:8)!;
        Check(ClipData.Dimensions(dib.Data) == (500,310),"native screenshot DIB roundtrip");
        foreach (var marker in new[] {"CanIncludeInClipboardHistory","CanUploadToCloudClipboard","ExcludeClipboardContentFromMonitorProcessing","DynamicNotch.Replay","Clipboard Viewer Ignore"})
            Check(RoundTrip(text,marker:marker) == null, "skip " + marker);
        var off = new WinClipboard.Options(false,false,false,"");
        Check(RoundTrip(text,options:off)==null && RoundTrip(image,options:off)==null && RoundTrip(ClipData.Files(paths),options:off)==null,"per-type switches");
    }
}
