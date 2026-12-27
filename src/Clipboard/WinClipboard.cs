using System.Buffers.Binary;
using System.Text;
using System.Windows.Interop;

namespace DynamicNotch;

internal static class WinClipboard
{
    [DllImport("user32")] internal static extern bool AddClipboardFormatListener(nint hwnd);
    [DllImport("user32")] internal static extern bool RemoveClipboardFormatListener(nint hwnd);
    [DllImport("user32")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] static extern nint GetClipboardOwner();
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32")] static extern bool IsClipboardFormatAvailable(uint fmt);
    [DllImport("user32")] internal static extern bool OpenClipboard(nint owner);
    [DllImport("user32")] internal static extern bool CloseClipboard();
    [DllImport("user32")] internal static extern bool EmptyClipboard();
    [DllImport("user32")] static extern nint GetClipboardData(uint fmt);
    [DllImport("user32")] static extern nint SetClipboardData(uint fmt, nint memory);
    [DllImport("kernel32")] static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32")] static extern nint GlobalFree(nint memory);
    [DllImport("kernel32")] static extern nint GlobalLock(nint memory);
    [DllImport("kernel32")] static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32")] static extern nuint GlobalSize(nint memory);
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern uint DragQueryFile(nint h, uint index, StringBuilder? name, uint size);

    const uint Unicode = 13, Dib = 8, Drop = 15;
    static readonly uint Own = RegisterClipboardFormat("DynamicNotch.Replay"),
        Exclude = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"),
        History = RegisterClipboardFormat("CanIncludeInClipboardHistory"), Cloud = RegisterClipboardFormat("CanUploadToCloudClipboard"),
        Ignore = RegisterClipboardFormat("Clipboard Viewer Ignore"), Password = RegisterClipboardFormat("application/x-kde-passwordManagerHint"),
        Png = RegisterClipboardFormat("PNG"), MimePng = RegisterClipboardFormat("image/png"), Rtf = RegisterClipboardFormat("Rich Text Format");
    internal record Options(bool Text, bool Images, bool Files, string Excluded);
    internal record Capture(ClipData Data, string Source, byte[]? Icon);
    internal class Input
    {
        internal virtual uint Sequence => GetClipboardSequenceNumber();
        internal virtual Task<Capture?> Snapshot(uint sequence, Options options, nint foreground, bool withIcon, CancellationToken token)
            => Read(sequence, options, foreground, token, withIcon:withIcon);
    }
    internal static bool Blocked(string name, string exclusions)
    {
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (name.Length == 0) return false;
        string[] passwordApps = ["1password", "keepass", "bitwarden", "dashlane", "enpass", "lastpass", "nordpass",
            "proton pass", "protonpass", "roboform", "keeper", "passwordsafe", "psafe", "passbolt"];
        return passwordApps.Any(x => name.StartsWith(x, StringComparison.OrdinalIgnoreCase)) ||
            exclusions.Split([',',';','\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase) || x.Equals(name + ".exe", StringComparison.OrdinalIgnoreCase));
    }
    static string ProcessName(nint handle, out int id)
    {
        GetWindowThreadProcessId(handle, out uint pid); id = (int)pid;
        if (pid == 0) return "";
        try { using var proc = Process.GetProcessById(id); return proc.ProcessName; } catch { return ""; }
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellInfo
    {
        public nint Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type;
    }
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern nint SHGetFileInfo(string path, uint attributes, out ShellInfo info, uint size, uint flags);
    [DllImport("user32")] static extern bool DestroyIcon(nint icon);
    internal static BitmapSource? TypeIcon(string extension)
    {
        // SHGFI_USEFILEATTRIBUTES avoids opening a copied file or resolving a network path.
        if (extension.Length is < 2 or > 16 || extension[0] != '.' || !extension.Skip(1).All(char.IsAsciiLetterOrDigit)) return null;
        if (SHGetFileInfo("item" + extension, 0x80, out var info, (uint)Marshal.SizeOf<ShellInfo>(), 0x110) == 0 || info.Icon == 0) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze(); return image;
        }
        finally { DestroyIcon(info.Icon); }
    }
    static byte[]? SourceIcon(string name, int pid)
    {
        if (name == "") return null;
        try
        {
            using var proc = Process.GetProcessById(pid);
            var path = proc.MainModule?.FileName;
            if (path == null || name != proc.ProcessName || !Local(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null) return null;
            return ClipData.Encode(Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(18,18)));
        }
        catch { return null; }
    }
    internal static bool Local(string path) => path.Length >= 3 && char.IsAsciiLetter(path[0]) &&
        path[1] == ':' && path[2] == '\\' && new DriveInfo(path[..3]).DriveType is DriveType.Fixed or DriveType.Removable;
    internal static void Put(uint format, byte[] bytes)
    {
        var mem = GlobalAlloc(0x42, (nuint)bytes.Length);
        if (mem == 0) throw new IOException();
        try
        {
            var ptr = GlobalLock(mem);
            if (ptr == 0) throw new IOException();
            try { Marshal.Copy(bytes, 0, ptr, bytes.Length); } finally { GlobalUnlock(mem); }
            if (SetClipboardData(format, mem) == 0) throw new IOException();
            mem = 0;
        }
        finally { if (mem != 0) GlobalFree(mem); }
    }
    static async Task Open(nint hwnd, CancellationToken token)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (OpenClipboard(hwnd)) return;
            await Task.Delay(10 + attempt * 12, token).ConfigureAwait(false);
        }
        throw new IOException();
    }
    internal static async Task<Capture?> Read(uint sequence, Options opt, nint foreground, CancellationToken token, uint expectedPid = 0, bool withIcon = true)
    {
        var active = ProcessName(foreground, out _);
        if (Blocked(active, opt.Excluded) || sequence != GetClipboardSequenceNumber()) return null;
        string source;
        int pid;
        Raw? raw;
        await Open(0, token).ConfigureAwait(false);
        try
        {
            if (sequence != GetClipboardSequenceNumber()) return null;
            source = ProcessName(GetClipboardOwner(), out pid);
            if (expectedPid != 0 && pid != expectedPid) return null;
            if (Blocked(source, opt.Excluded) || source.Length == 0 && opt.Excluded.Trim().Length != 0) return null;
            token.ThrowIfCancellationRequested();
            raw = new Reader(IsClipboardFormatAvailable, GetClipboardData).Snapshot(opt);
        }
        finally { CloseClipboard(); }
        token.ThrowIfCancellationRequested();
        var data = raw?.Decode();
        return data == null ? null : new(data, source, withIcon && expectedPid == 0 ? SourceIcon(source, pid) : null);
    }

    // Snapshot while the clipboard is locked. Decode and encode pixels after releasing it.
    internal sealed class Reader(Func<uint,bool> has, Func<uint,nint> get)
    {
        byte[] Bytes(uint format, int max)
        {
            var mem = get(format);
            var size = GlobalSize(mem);
            if (mem == 0 || size == 0 || size > (nuint)max) throw new InvalidDataException();
            var ptr = GlobalLock(mem);
            if (ptr == 0) throw new IOException();
            try { byte[] data = new byte[(int)size]; Marshal.Copy(ptr, data, 0, data.Length); return data; }
            finally { GlobalUnlock(mem); }
        }
        bool Denied(uint fmt) => has(fmt) && BitConverter.ToUInt32(Bytes(fmt, 64)) != 1;
        internal Raw? Snapshot(Options opt)
        {
            if (has(Own) || has(Exclude) || has(Ignore) || has(Password) || Denied(History) || Denied(Cloud)) return null;
            byte[]? text = null, rich = null, png = null, dib = null;
            string[]? files = null;
            if (has(Drop))
            {
                if (!opt.Files) return null;
                var h = get(Drop);
                uint count = DragQueryFile(h, uint.MaxValue, null, 0);
                if (count is 0 or > 4096) return null;
                files = new string[count]; int total = 0;
                for (uint i = 0; i < count; i++)
                {
                    uint n = DragQueryFile(h, i, null, 0);
                    if (n is 0 or > 32767 || (total += (int)n) > 2_000_000) return null;
                    var name = new StringBuilder((int)n + 1);
                    if (DragQueryFile(h, i, name, n + 1) != n) return null;
                    files[i] = name.ToString();
                }
            }
            else if (has(Png) || has(MimePng) || has(Dib))
            {
                if (!opt.Images) return null;
                if (has(Png) || has(MimePng))
                    png = Bytes(has(Png) ? Png : MimePng, ClipData.MaxImage);
                else dib = Bytes(Dib, 145_000_000);
            }
            else if (opt.Text && has(Unicode))
            {
                text = Bytes(Unicode, 2 * ClipData.MaxText + 16);
                if (has(Rtf))
                {
                    try { rich = Bytes(Rtf, ClipData.MaxText); } catch (InvalidDataException) { }
                }
            }
            else return null;
            return new(text, rich, png, dib, files);
        }
    }

    internal sealed record Raw(byte[]? Text, byte[]? Rich, byte[]? Png, byte[]? Dib, string[]? Files)
    {
        public ClipData? Decode()
        {
            if (Files != null) return ClipData.Files(Files);
            if (Text != null)
            {
                int length = 0;
                while (length + 1 < Text.Length && (Text[length] != 0 || Text[length + 1] != 0)) length += 2;
                return length == 0 ? null : ClipData.FromText(Encoding.Unicode.GetString(Text, 0, length), Rich);
            }
            var image = Png ?? ConvertDib(Dib!);
            _ = ClipData.Dimensions(image);
            return new(ClipKind.Image, image);
        }
    }
    internal static byte[] ConvertDib(byte[] dib)
    {
        int header = BitConverter.ToInt32(dib), w = BitConverter.ToInt32(dib,4), h = Math.Abs(BitConverter.ToInt32(dib,8));
        ClipData.Validate(w,h);
        int bpp = BitConverter.ToUInt16(dib,14), compression = BitConverter.ToInt32(dib,16);
        int palette = BitConverter.ToInt32(dib,32);
        if (header is not (40 or 52 or 56 or 108 or 124) || bpp is not (1 or 4 or 8 or 16 or 24 or 32)
            || compression is not (0 or 3) || palette is < 0 or > 65536) throw new InvalidDataException();
        if (palette == 0 && bpp <= 8) palette = 1 << bpp;
        int offset = header + 4 * palette + (compression == 3 && header == 40 ? 12 : 0);
        if (offset + ((w * bpp + 31) / 32 * 4L) * h > dib.Length) throw new InvalidDataException();
        using var buffer = new MemoryStream(14 + dib.Length);
        using var writer = new BinaryWriter(buffer);
        writer.Write((ushort)0x4D42); writer.Write(14 + dib.Length); writer.Write(0); writer.Write(14 + offset); writer.Write(dib);
        buffer.Position = 0;
        var image = new BmpBitmapDecoder(buffer, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        return ClipData.Encode(image.Frames[0]);
    }
    internal static List<(uint format, byte[] bytes)> Formats(ClipData data, bool plain)
    {
        List<(uint format, byte[] bytes)> payload = [];
        if (data.Kind == ClipKind.Image)
        {
            var image = ClipData.Decode(data.Data);
            int w = image.PixelWidth, h = image.PixelHeight;
            var bytes = new byte[40 + w * h * 4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, 40);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), w);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), -h);
            bytes[12] = 1; bytes[14] = 32;
            new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0).CopyPixels(Int32Rect.Empty, bytes, w * 4, 40);
            payload.Add((Png, data.Data)); payload.Add((Dib, bytes));
        }
        else if (data.Kind == ClipKind.Files)
        {
            var names = Encoding.Unicode.GetBytes(string.Join('\0', data.Paths) + "\0\0");
            var bytes = new byte[20 + names.Length]; bytes[0] = 20; bytes[16] = 1; names.CopyTo(bytes, 20);
            payload.Add((Drop, bytes));
        }
        else
        {
            payload.Add((Unicode, Encoding.Unicode.GetBytes(data.Text + "\0")));
            if (!plain && data.Rtf != null) payload.Add((Rtf, data.Rtf));
        }
        return payload;
    }
    internal static async Task<uint> Write(nint hwnd, ClipData data, bool plain, CancellationToken token)
    {
        var payload = Formats(data,plain);
        await Open(hwnd, token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!EmptyClipboard()) throw new IOException();
            Put(Own, [1]); Put(Cloud, new byte[4]);
            foreach (var (format, bytes) in payload) Put(format, bytes);
            return GetClipboardSequenceNumber();
        }
        finally { CloseClipboard(); }
    }
}
