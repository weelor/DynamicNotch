using System.Security.Cryptography;
using System.Text.Json;

namespace DynamicNotch;

// A local bookmark is independent of the remote library. Never persist a
// playback history, artwork, executable path, credentials or subscription data.
internal sealed record SavedSong(string Player, string Title, string Artist, bool Confirmed)
{
    internal string Caption => Artist.Length == 0 ? Title : Artist + " — " + Title;
    internal static SavedSong From(TrackKey key, bool confirmed = false)
    {
        var source = PlayerLibrary.PlayerName(key.Source);
        if (source.Length == 0) source = "Windows";
        if (source.Equals("LumiRust",StringComparison.OrdinalIgnoreCase)) source = "Lumi";
        return new(source,key.Title.Trim(),key.Artist.Trim(),confirmed);
    }

    internal bool Matches(SavedSong other) =>
        string.Equals(Player,other.Player,StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Title,other.Title,StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Artist,other.Artist,StringComparison.OrdinalIgnoreCase);
}

internal sealed class SongFile(string folder)
{
    readonly string file = Path.Combine(folder,"favorites.dpapi");

    internal SavedSong[] Read()
    {
        if (!File.Exists(file)) return [];
        var raw = ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<SavedSong[]>(raw) ?? throw new InvalidDataException();
    }

    internal void Write(SavedSong[] songs)
    {
        Directory.CreateDirectory(folder);
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(songs),null,DataProtectionScope.CurrentUser);
        File.WriteAllBytes(file+".tmp",bytes);
        File.Move(file+".tmp",file,true);
    }
}

internal sealed class FavoriteSongs
{
    readonly SongFile storage = new(Preferences.Folder);
    readonly Func<TrackKey, CancellationToken, PlayerLibrary.Heart> submit;
    readonly Timer reset;
    CancellationTokenSource? active;
    bool loaded, failed;
    TrackKey? track;
    SavedSong? current;
    internal SavedSong[] Songs { get; private set; } = [];
    internal SavedSong? Saved { get; private set; }
    internal bool Busy { get; private set; }
    internal string Message { get; private set; } = "";
    internal bool Error => failed;
    internal event Action? Changed;

    internal FavoriteSongs(Func<TrackKey,CancellationToken,PlayerLibrary.Heart>? sender = null)
    {
        submit = sender ?? ((key,token)=>PlayerLibrary.Apply(key,true,token));
        reset = Pulse(2600, () => { Message=""; Changed?.Invoke(); },true);
    }
    internal async Task Load()
    {
        try { Songs = await Task.Run(storage.Read); loaded = true; Index(); }
        catch (Exception e) { Issue(e); failed = true; }
        Changed?.Invoke();
    }
    internal void Select(TrackKey? next)
    {
        if (track == next) return;
        track = next;
        active?.Cancel();
        reset.Stop(); Message="";
        current = next.HasValue ? SavedSong.From(next.Value) : null;
        Index();
    }
    void Index() => Saved = current == null ? null : Songs.FirstOrDefault(x=>x.Matches(current));
    void Report(string text)
    {
        Message = text;
        reset.Restart();
        Changed?.Invoke();
    }

    internal async Task Add(TrackKey expected, bool inPlayer)
    {
        if (Busy || track != expected || current == null || current.Title.Length == 0) return;
        if (!loaded) { Report(T("Список недоступен","List unavailable")); return; }
        var song = current;
        Busy = true;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        active = request;
        reset.Stop(); Message="";
        Changed?.Invoke();
        bool confirmed=false, local=false;
        try
        {
            if (inPlayer)
            {
                var token=request.Token;
                try
                {
                    confirmed = await Task.Run(()=>submit(expected,token),token).WaitAsync(token)
                        == PlayerLibrary.Heart.Full;
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    if (e is not OperationCanceledException) Issue(e);
                }
            }
            var updated = song with { Confirmed = confirmed || Songs.Any(s => s.Confirmed && s.Matches(song)) };
            var next = Songs.Where(x=>!song.Matches(x)).Prepend(updated).ToArray();
            await Task.Run(()=>storage.Write(next));
            Songs=next; Index(); local=true;
        }
        catch (Exception e) { Issue(e); }
        finally
        {
            active=null; Busy=false;
            if (track == expected)
            {
                var result = confirmed
                    ? (local ? T("В плеере и чёлке","In player & notch") : T("Только в плеере","Player only"))
                    : !local ? T("Сбой сохранения","Save failed")
                    : inPlayer ? T("В чёлке · нет ответа","Local · no response") : T("В чёлке","In the notch");
                Report(result);
            }
            else Changed?.Invoke();
        }
    }

    internal async Task Remove(SavedSong item)
    {
        if (Busy || !loaded || !Songs.Contains(item)) return;
        Busy=true;
        Changed?.Invoke();
        try
        {
            var next=Songs.Where(x=>x!=item).ToArray();
            await Task.Run(()=>storage.Write(next));
            Songs=next; Index();
            Report(T("Убрано из чёлки","Removed locally"));
        }
        catch (Exception e) { Issue(e); Report(T("Не удалось удалить","Remove failed")); }
        finally { Busy=false; Changed?.Invoke(); }
    }
    internal void Cancel() { active?.Cancel(); reset.Stop(); }
}
