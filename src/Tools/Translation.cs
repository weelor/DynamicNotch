using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DynamicNotch;

internal static class Languages
{
    internal static readonly string[] Codes = ["ru","en","uk","de","fr","es","it","pt","pl","tr","ja","zh","ko","ar","nl","cs"];
    internal static string Name(string code) => code switch
    {
        "ru" => T("Русский","Russian"), "en" => T("Английский","English"), "uk" => T("Украинский","Ukrainian"),
        "de" => T("Немецкий","German"), "fr" => T("Французский","French"), "es" => T("Испанский","Spanish"),
        "it" => T("Итальянский","Italian"), "pt" => T("Португальский","Portuguese"), "pl" => T("Польский","Polish"),
        "tr" => T("Турецкий","Turkish"), "ja" => T("Японский","Japanese"), "zh" => T("Китайский","Chinese"),
        "ko" => T("Корейский","Korean"), "ar" => T("Арабский","Arabic"), "nl" => T("Нидерландский","Dutch"),
        "cs" => T("Чешский","Czech"), "" => T("Авто","Auto"), _ => code.ToUpperInvariant()
    };

    // Windows Extended Linguistic Services. The first language in the multi-string is the best match.
    [StructLayout(LayoutKind.Sequential)]
    struct Options
    {
        public nuint Size;
        public nint Category, From, To, Script, OutScript, Type, OutType, Service;
        public uint Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Bag
    {
        public nuint Size;
        public nint Ranges;
        public int Count;
        public nint Service;
        public int ServiceSize;
        public nint Caller;
        public int CallerSize;
        public nint Context;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Range
    {
        public uint Start, End;
        public nint Description;
        public uint Length;
        public nint Data;
        public uint Bytes;
    }
    [DllImport("elscore")] static extern int MappingGetServices(ref Options options, out nint services, out uint count);
    [DllImport("elscore",CharSet=CharSet.Unicode, ExactSpelling=true)] static extern int MappingRecognizeText(nint service, string s, int length, uint index, nint options, ref Bag bag);
    [DllImport("elscore")] static extern int MappingFreePropertyBag(ref Bag bag);
    [DllImport("elscore")] static extern int MappingFreeServices(nint services);

    public static string Detect(string text)
    {
        string sample = text.Trim();
        if (sample.Length > 4096) sample = sample[..4096];
        if (!sample.Any(char.IsLetter)) return "";
        if (sample.Any(c => "їієґЇІЄҐ".Contains(c))) return "uk";
        var guid = Marshal.AllocHGlobal(16);
        try
        {
            Marshal.StructureToPtr(new Guid("CF7E00B1-909B-4D95-A8F4-611F7C377702"), guid, false);
            var options = new Options { Size = (nuint)Marshal.SizeOf<Options>(), Service = guid };
            if (MappingGetServices(ref options, out var services, out var count) == 0)
            {
                try
                {
                    var bag = new Bag { Size = (nuint)Marshal.SizeOf<Bag>() };
                    if (count > 0 && MappingRecognizeText(services,sample,sample.Length,0,0,ref bag) == 0)
                    {
                        try
                        {
                            if (bag.Count > 0 && bag.Ranges != 0)
                            {
                                var range = Marshal.PtrToStructure<Range>(bag.Ranges);
                                var code = range.Bytes >= 4 ? Marshal.PtrToStringUni(range.Data)?.Split('-')[0].ToLowerInvariant() : null;
                                if (code is { Length:2 } && code.All(char.IsAsciiLetter)) return code;
                            }
                        }
                        finally { MappingFreePropertyBag(ref bag); }
                    }
                }
                finally { MappingFreeServices(services); }
            }
        }
        catch (DllNotFoundException) { }
        finally { Marshal.FreeHGlobal(guid); }
        return sample.Any(c => c is >= 'А' and <= 'я' or 'ё' or 'Ё') ? "ru" : "en";
    }
}

internal record Translation(string From, string To, string Original, string Result);
internal class TranslationException(string message) : Exception(message);

internal interface ITranslationProvider
{
    string Name { get; }
    Task<string> Translate(string text, string from, string to, CancellationToken token);
}

internal static class Translations
{
    // Providers never fall back to another server, including on redirects.
    internal static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
    internal static readonly ITranslationProvider[] Providers = [new MyMemory(), new LocalLibre()];
    internal const int Limit = 16000;
    internal static async Task<Translation> Run(string text, string from, string to, ITranslationProvider provider, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new TranslationException(T("Введите текст","Enter text"));
        if (text.Length > Limit) throw new TranslationException(T("Максимум 16 000 символов","Limit of 16,000 characters"));
        if (from == "") from = await Task.Run(() => Languages.Detect(text),token);
        if (from == "") throw new TranslationException(T("Выберите исходный язык","Select the source language"));
        if (from == to) throw new TranslationException(T("Языки совпадают. Выберите другой язык.","Same language. Choose a different target."));
        return new(from,to,text,await provider.Translate(text,from,to,token));
    }
}

internal sealed class MyMemory : ITranslationProvider
{
    public string Name => "MyMemory";
    internal static IEnumerable<string> Split(string text)
    {
        int start = 0;
        while (start < text.Length)
        {
            int end = start, breakAt = -1, size = 0;
            while (end < text.Length)
            {
                var rune = Rune.GetRuneAt(text,end);
                if (size + rune.Utf8SequenceLength > 500) break;
                size += rune.Utf8SequenceLength;
                end += rune.Utf16SequenceLength;
                if (Rune.IsWhiteSpace(rune)) breakAt = end;
            }
            if (end < text.Length && breakAt > start) end = breakAt;
            yield return text[start..end];
            start = end;
        }
    }
    public async Task<string> Translate(string text, string from, string to, CancellationToken token)
    {
        var result = new StringBuilder();
        foreach (var part in Split(text))
        {
            token.ThrowIfCancellationRequested();
            string value = part.Trim();
            if (value.Length == 0) { result.Append(part); continue; }
            var uri = "https://api.mymemory.translated.net/get?mt=1&langpair=" + from + "%7C" + to + "&q=" + Uri.EscapeDataString(value);
            using var response = await Translations.Http.GetAsync(uri,token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw Quota();
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
            var root = json.RootElement;
            if (root.GetProperty("responseStatus").ToString() == "429" ||
                root.TryGetProperty("quotaFinished", out var exhausted) && exhausted.ValueKind == JsonValueKind.True) throw Quota();
            if (root.GetProperty("responseStatus").ToString() != "200")
                throw new TranslationException(T("Провайдер отклонил запрос. Проверьте языки и лимит.","Provider rejected the request. Check languages and quota."));
            string? translated = root.GetProperty("responseData").GetProperty("translatedText").GetString();
            if (string.IsNullOrWhiteSpace(translated)) throw new InvalidDataException();
            int left = part.Length - part.TrimStart().Length;
            result.Append(part[..left]).Append(WebUtility.HtmlDecode(translated)).Append(part[(left + value.Length)..]);
        }
        return result.ToString();
    }
    static TranslationException Quota() => new(T("Исчерпан лимит MyMemory. Повторите позже.","MyMemory quota reached. Try later."));
}

internal sealed class LocalLibre : ITranslationProvider
{
    public string Name => "LibreTranslate · localhost";
    static readonly HttpClient Local = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(40), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
    public async Task<string> Translate(string text, string from, string to, CancellationToken token)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string,string> { ["q"]=text, ["source"]=from, ["target"]=to, ["format"]="text" });
        using var response = await Local.PostAsync("http://127.0.0.1:5000/translate",form,token);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        var result = doc.RootElement.GetProperty("translatedText").GetString();
        return !string.IsNullOrEmpty(result) ? result : throw new InvalidDataException();
    }
}

internal sealed class TranslationHistory
{
    readonly string file = Path.Combine(Preferences.Folder,"translations.dpapi");
    readonly SemaphoreSlim guard = new(1,1);
    public async Task<Translation[]> Read() => await Access(null, false);
    public async Task Add(Translation item) => await Access(item, false);
    public async Task Clear() => await Access(null,true);
    async Task<Translation[]> Access(Translation? item, bool clear)
    {
        await guard.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run<Translation[]>(() =>
            {
                if (clear) { File.Delete(file); File.Delete(file + ".tmp"); return []; }
                var existing = File.Exists(file) ? JsonSerializer.Deserialize<Translation[]>(
                    ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser)) ?? [] : [];
                if (item == null) return existing;
                var entries = existing.Prepend(item).Take(30).ToArray();
                var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(entries),null,DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(Preferences.Folder);
                File.WriteAllBytes(file + ".tmp",bytes); File.Move(file + ".tmp",file,true);
                return entries;
            }).ConfigureAwait(false);
        }
        finally { guard.Release(); }
    }
}
