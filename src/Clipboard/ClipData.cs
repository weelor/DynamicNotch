using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Windows.Media.Ocr;

namespace DynamicNotch;

internal enum ClipKind { Text, Link, Color, Code, Image, Files }
internal record ClipInfo(string Key, ClipKind Kind, string Label, string Extra, int Count, string Source, byte[]? Icon);
internal record ClipItem(long Id, DateTime Utc, bool Pin, bool Star, long Bytes, ClipInfo Info)
{
    internal string Group => Pin ? T("Закреплённые", "Pinned") : (DateTime.Today - Utc.ToLocalTime().Date).Days switch
    {
        <= 0 => T("Сегодня", "Today"), 1 => T("Вчера", "Yesterday"), _ => T("Ранее", "Earlier")
    };
    public bool Matches(int filter) => filter switch
    {
        1 => Info.Kind is ClipKind.Text or ClipKind.Color or ClipKind.Code, 2 => Info.Kind == ClipKind.Image,
        3 => Info.Kind == ClipKind.Files, 4 => Info.Kind == ClipKind.Link, 5 => Star, _ => true
    };
}

internal record ClipData(ClipKind Kind, byte[] Data, byte[]? Rtf = null)
{
    internal const int MaxText = 8 * 1024 * 1024, MaxImage = 64 * 1024 * 1024;
    internal string Text => Encoding.UTF8.GetString(Data);
    internal string[] Paths => Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    internal static ClipData FromText(string text, byte[]? rtf = null)
    {
        if (text.Length is 0 or > MaxText || text.Contains('\0')) throw new InvalidDataException();
        var value = text.Trim();
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > MaxText) throw new InvalidDataException();
        var kind = Link(value) ? ClipKind.Link : Hex(value) != "" ? ClipKind.Color :
            Language(value) != "" ? ClipKind.Code : ClipKind.Text;
        return new(kind, bytes, rtf);
    }
    internal static ClipData Files(string[] paths)
    {
        if (paths.Length is 0 or > 4096 || paths.Any(p => !Path.IsPathFullyQualified(p) || p.IndexOfAny(['\n','\r','\0']) >= 0))
            throw new InvalidDataException();
        return new(ClipKind.Files, Encoding.UTF8.GetBytes(string.Join('\n', paths)));
    }
    internal static bool Link(string text) => text.Length <= 16384 && !text.Any(char.IsWhiteSpace)
        && Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Length != 0;
    internal static string CleanLink(string text)
    {
        var url = text.Trim();
        int q = url.IndexOf('?'), end = url.IndexOf('#');
        if (q < 0 || end >= 0 && end < q) return url;
        var query = url[(q + 1)..(end < 0 ? url.Length : end)];
        var keep = query.Split('&').Where(pair =>
        {
            var name = Uri.UnescapeDataString(pair.Split('=', 2)[0]).ToLowerInvariant();
            return !name.StartsWith("utm_", StringComparison.Ordinal) && name is not
                ("gclid" or "dclid" or "fbclid" or "msclkid" or "yclid" or "mc_cid" or "mc_eid" or "igshid" or "_ga" or "gbraid" or "wbraid");
        });
        var result = string.Join('&', keep);
        return url[..q] + (result.Length == 0 ? "" : "?" + result) + (end < 0 ? "" : url[end..]);
    }
    internal static string Hex(string text)
    {
        if (text.Length > 50) return "";
        text = text.Trim();
        if (Regex.IsMatch(text, @"^#(?:[\da-fA-F]{3}|[\da-fA-F]{6})$", RegexOptions.ECMAScript))
            return (text.Length == 4 ? "#" + string.Concat(text.Skip(1).Select(c => $"{c}{c}")) : text).ToUpperInvariant();
        var m = Regex.Match(text, @"^rgb\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})\s*\)$", RegexOptions.IgnoreCase);
        return m.Success && byte.TryParse(m.Groups[1].Value, out var r) && byte.TryParse(m.Groups[2].Value, out var g)
            && byte.TryParse(m.Groups[3].Value, out var b) ? $"#{r:X2}{g:X2}{b:X2}" : "";
    }
    internal static string Rgb(string hex)
    {
        var b = Convert.FromHexString(hex[1..]);
        return $"rgb({b[0]}, {b[1]}, {b[2]})";
    }
    internal static string Language(string value)
    {
        string start = value[..Math.Min(value.Length, 4096)];
        bool Has(string pattern) => Regex.IsMatch(start, pattern, RegexOptions.Multiline | RegexOptions.CultureInvariant);
        if (Has(@"^(?:using System|namespace \w+|(?:public |private |internal )?(?:static |sealed )*(?:void |class |record |async Task)|Console\.)")) return "C#";
        if (Has(@"^(?:def |from \w+ import |import \w+\s*$|async def |print\()")) return "Python";
        if (Has(@"^(?:interface \w+|type \w+ *=|(?:let|const) \w+ *:)")) return "TypeScript";
        if (Has(@"^(?:const |let |var |function |(?:export |async )+function |console\.|import .* from )")) return "JavaScript";
        if (Has(@"(?i)^<(?:!doctype |html|div|body|span|section|script|style|head|p)[ >]")) return "HTML";
        if (Has(@"^(?:\{|\[)\s*""[^""]+""\s*:")) return "JSON";
        if (Has(@"(?i)^(?:select .+ from |insert into |update .+ set |create table |delete from )")) return "SQL";
        if (Has(@"^(?:#include |int main\(|std::)")) return "C++";
        if (Has(@"^(?:package [\w.]+;|import java\.|public static void main\()")) return "Java";
        if (Has(@"^(?:fn \w+\(|use std::|let mut )")) return "Rust";
        if (Has(@"^(?:package main|func \w+\()")) return "Go";
        if (Has(@"^(?:#!.*/(?:ba)?sh|export \w+=)")) return "Shell";
        if (Has(@"(?i)^(?:\$\w+ *=|Get-\w+|Write-Host )")) return "PowerShell";
        if (Has(@"^[.#]?[\w-]+ *\{\s*[\w-]+\s*:")) return "CSS";
        return "";
    }
    internal static int Words(string text)
    {
        int count = 0; bool space = true;
        foreach (char c in text) { bool next = char.IsWhiteSpace(c); if (space && !next) count++; space = next; }
        return count;
    }
    internal ClipInfo Describe(string source = "", byte[]? icon = null)
    {
        string label, extra = ""; int count;
        var key = Kind + Convert.ToHexString(SHA256.HashData(Data));
        if (Kind == ClipKind.Image)
        {
            var (w, h) = Dimensions(Data);
            label = $"{w} × {h}"; count = 1;
        }
        else if (Kind == ClipKind.Files)
        {
            var paths = Paths; count = paths.Length;
            label = string.Join("  ·  ", paths.Take(4).Select(p => Path.GetFileName(p) is { Length: > 0 } n ? n : p));
            extra = Path.GetExtension(paths[0]);
        }
        else
        {
            var text = Text;
            count = text.EnumerateRunes().Count();
            label = Regex.Replace(text[..Math.Min(256, text.Length)], @"\s+", " ").Trim();
            extra = Kind switch
            {
                ClipKind.Code => Language(text.Trim()), ClipKind.Color => Hex(text),
                ClipKind.Link => new Uri(text.Trim()).IdnHost, _ => ""
            };
        }
        return new(key, Kind, label[..Math.Min(label.Length, 256)], extra[..Math.Min(extra.Length, 200)], count, source, icon);
    }
    internal static string TypeName(ClipInfo info) => info.Kind switch
    {
        ClipKind.Image => T("Изображение", "Image"), ClipKind.Link => T("Ссылка", "Link"),
        ClipKind.Color => T("Цвет", "Color"), ClipKind.Code => info.Extra,
        ClipKind.Files => info.Count > 1 ? T("Файлы", "Files") : T("Файл", "File"), _ => T("Текст", "Text")
    };
    internal static (int width, int height) Dimensions(byte[] png)
    {
        if (png.Length is < 24 or > MaxImage || !png.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}))
            throw new InvalidDataException();
        int w = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), h = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        Validate(w, h);
        return (w, h);
    }
    internal static void Validate(int w, int h)
    {
        if (w is <= 0 or > 32768 || h is <= 0 or > 32768 || (long)w * h > 36_000_000) throw new InvalidDataException();
    }
    internal static BitmapSource Decode(byte[] png, int edge = 0)
    {
        var (w,h) = Dimensions(png);
        using var stream = new MemoryStream(png);
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream; image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (edge > 0 && Math.Max(w,h) > edge)
        {
            if (w >= h) image.DecodePixelWidth = edge; else image.DecodePixelHeight = edge;
        }
        image.EndInit(); image.Freeze(); return image;
    }
    internal static byte[] Encode(BitmapSource image, bool jpeg = false)
    {
        BitmapEncoder enc = jpeg ? new JpegBitmapEncoder { QualityLevel = 94 } : new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream(); enc.Save(stream);
        if (stream.Length > MaxImage) throw new InvalidDataException();
        return stream.ToArray();
    }
    internal async Task<string?> Ocr()
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine == null) return null;
        using var ms = new MemoryStream(Data);
        using var stream = ms.AsRandomAccessStream();
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
        var factor = Math.Min(1, OcrEngine.MaxImageDimension / (double)Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var scale = new Windows.Graphics.Imaging.BitmapTransform {
            ScaledWidth = Math.Max(1, (uint)(factor * decoder.PixelWidth)), ScaledHeight = Math.Max(1, (uint)(factor * decoder.PixelHeight)) };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
            Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, scale,
            Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
        return string.Join(Environment.NewLine, (await engine.RecognizeAsync(bitmap)).Lines.Select(l => l.Text));
    }
}
