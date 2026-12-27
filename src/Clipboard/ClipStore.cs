using System.Security.Cryptography;
using System.Text.Json;

namespace DynamicNotch;

internal record ClipPolicy(int Count, int MB, int Days)
{
    internal static ClipPolicy From(Preferences p) => new(p.ClipLimit, p.ClipMB, p.ClipDays);
}

// All access is serialized off the dispatcher. Only small summaries stay in memory.
// Body, rich text, thumbnail and searchable metadata are protected before SQLite sees them.
internal sealed class ClipStore
{
    readonly string file = Path.Combine(Preferences.Folder, "clipboard.sqlite");
    readonly SemaphoreSlim gate = new(1,1);
    Dictionary<long, ClipItem>? index;
    long next;
    internal long Usage => File.Exists(file) ? new FileInfo(file).Length : 0;
    internal record Result(ClipItem[] Rows, long Usage, ClipItem? Added = null, int Skipped = 0);
    static byte[] Seal(byte[] bytes) => ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
    static byte[] Unseal(byte[] bytes) => ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
    async Task<T> Work<T>(Func<Sql, T> action, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                Directory.CreateDirectory(Preferences.Folder);
                using var db = new Sql(file);
                db.Run("PRAGMA secure_delete=ON");
                if (index == null)
                {
                    db.Run("PRAGMA auto_vacuum=FULL");
                    db.Run("CREATE TABLE IF NOT EXISTS clips(id INTEGER PRIMARY KEY,stamp INTEGER,pin INTEGER,star INTEGER,info BLOB,body BLOB,rtf BLOB,thumb BLOB)");
                    Dictionary<long, ClipItem> loaded = [];
                    db.Read("SELECT id,stamp,pin,star,info,length(info)+length(body)+coalesce(length(rtf),0)+coalesce(length(thumb),0) FROM clips", row =>
                    {
                        var id = row.Number(0);
                        var meta = JsonSerializer.Deserialize<ClipInfo>(Unseal(row.Blob(4))) ?? throw new InvalidDataException();
                        loaded[id] = new(id, new(row.Number(1), DateTimeKind.Utc), row.Number(2) != 0, row.Number(3) != 0, row.Number(5), meta);
                        next = Math.Max(next, id);
                    });
                    index = loaded;
                }
                return action(db);
            }, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
    static ClipData Body(Sql db, ClipItem item)
    {
        ClipData? data = null;
        db.Read("SELECT body,rtf,length(rtf) FROM clips WHERE id=?", r =>
            data = new(item.Info.Kind, Unseal(r.Blob(0)), r.Number(2) > 0 ? Unseal(r.Blob(1)) : null), item.Id);
        return data ?? throw new InvalidOperationException();
    }
    public Task<ClipData> Load(long id) => Work(db => Body(db, index![id]));
    public Task<BitmapSource?> Thumbnail(long id, CancellationToken token) => Work(db =>
    {
        BitmapSource? image = null;
        db.Read("SELECT thumb FROM clips WHERE id=? AND thumb IS NOT NULL", r => image = ClipData.Decode(Unseal(r.Blob(0))), id);
        return image;
    }, token);
    public Task<HashSet<long>> Search(string query, CancellationToken token) => Work(db =>
    {
        HashSet<long> ids = [];
        bool Has(string s) => s.Contains(query, StringComparison.OrdinalIgnoreCase);
        foreach (var item in index!.Values)
        {
            token.ThrowIfCancellationRequested();
            var m = item.Info;
            if (Has(m.Label) || Has(m.Extra) || Has(m.Source) ||
                m.Kind != ClipKind.Image && (m.Kind == ClipKind.Files || m.Count >= 250 || m.Count != m.Label.Length) && Has(Body(db, item).Text))
                ids.Add(item.Id);
        }
        return ids;
    }, token);

    static void Remove(Sql db, Dictionary<long,ClipItem> items, long id)
    {
        db.Run("DELETE FROM clips WHERE id=?", id); items.Remove(id);
    }
    static void Trim(Sql db, Dictionary<long,ClipItem> items, ClipPolicy policy)
    {
        var cutoff = policy.Days == 0 ? DateTime.MinValue : DateTime.UtcNow.AddDays(-policy.Days);
        long limit = policy.MB * 1048576L;
        var ordered = items.Values.Where(i => !i.Pin).OrderBy(i => i.Utc).ThenBy(i => i.Id).ToArray();
        long bytes = items.Values.Sum(i => i.Bytes);
        foreach (var item in ordered)
        {
            if (item.Utc >= cutoff && items.Count <= policy.Count && bytes <= limit)
            {
                long pages = 0, free = 0, size = 0;
                db.Read("PRAGMA page_count", r => pages = r.Number(0));
                db.Read("PRAGMA freelist_count", r => free = r.Number(0));
                db.Read("PRAGMA page_size", r => size = r.Number(0));
                if ((pages - free) * size <= limit) break;
            }
            Remove(db, items, item.Id);
            bytes -= item.Bytes;
        }
    }
    Task<Result> Update(ClipPolicy policy, Func<Sql, Dictionary<long,ClipItem>, long>? update = null, CancellationToken token = default)
        => Work(db =>
    {
        var items = new Dictionary<long,ClipItem>(index!);
        db.Run("BEGIN IMMEDIATE");
        long id = update?.Invoke(db, items) ?? 0;
        Trim(db, items, policy);
        token.ThrowIfCancellationRequested();
        // Reject oversize writes without evicting the existing history.
        if (id > 0 && !items.ContainsKey(id)) { db.Run("ROLLBACK"); items = index!; id = -1; }
        else { db.Run("COMMIT"); index = items; }
        return new Result(items.Values.OrderByDescending(i => i.Pin).ThenByDescending(i => i.Utc).ThenByDescending(i => i.Id).ToArray(),
            Usage, id > 0 ? items[id] : null, id < 0 ? 1 : 0);
    }, token);
    public Task<Result> Refresh(ClipPolicy policy) => Update(policy);
    public Task<Result> Delete(ClipPolicy p, long[]? ids = null, bool pins = false) => Update(p, (db, rows) =>
    {
        foreach (var id in ids ?? rows.Values.Where(x => pins || !x.Pin).Select(x => x.Id).ToArray()) Remove(db, rows, id);
        return 0;
    });
    public Task<Result> Flag(ClipPolicy p, long id, bool pin) => Update(p, (db, rows) =>
    {
        if (rows.TryGetValue(id, out var item))
        {
            var changed = pin ? item with { Pin = !item.Pin } : item with { Star = !item.Star };
            db.Run("UPDATE clips SET pin=?, star=? WHERE id=?", changed.Pin, changed.Star, id);
            rows[id] = changed;
        }
        return 0;
    });
    long Insert(Sql db, Dictionary<long,ClipItem> rows, ClipData data, ClipInfo meta, DateTime utc, bool pinned, long edit, BitmapSource? preview = null)
    {
        var old = rows.Values.FirstOrDefault(x => x.Info.Key == meta.Key);
        ClipItem? edited = edit == 0 ? null : rows[edit];
        bool pin = pinned || old?.Pin == true || edited?.Pin == true;
        bool star = old?.Star == true || edited?.Star == true;
        if (edited != null && old?.Id != edit) Remove(db, rows, edit);
        long id = old?.Id ?? edited?.Id ?? ++next;
        if (old != null && old.Utc >= utc && edit == 0)
        {
            db.Run("UPDATE clips SET pin=? WHERE id=?", pin, id); rows[id] = old with { Pin = pin }; return id;
        }
        byte[] info = Seal(JsonSerializer.SerializeToUtf8Bytes(meta));
        var body = Seal(data.Data);
        byte[]? rich = data.Rtf == null ? null : Seal(data.Rtf);
        byte[]? thumb = data.Kind == ClipKind.Image ? Seal(ClipData.Encode(preview ?? ClipData.Decode(data.Data, 144))) : null;
        db.Run("INSERT OR REPLACE INTO clips(id,stamp,pin,star,info,body) VALUES(?,?,?,?,?,?)", id, utc.Ticks, pin, star, info, body);
        if (rich != null) db.Run("UPDATE clips SET rtf=? WHERE id=?", rich, id);
        if (thumb != null) db.Run("UPDATE clips SET thumb=? WHERE id=?", thumb, id);
        long bytes = info.Length + body.Length + (rich?.Length ?? 0) + (thumb?.Length ?? 0);
        rows[id] = new(id, utc, pin, star, bytes, meta);
        return id;
    }
    public Task<Result> Save(ClipPolicy p, ClipData data, string source = "", byte[]? icon = null, long edit = 0,
        CancellationToken token = default, DateTime? timestamp = null, ClipInfo? info = null, BitmapSource? preview = null) =>
        Update(p, (db, rows) =>
        {
            if (data.Data.Length > p.MB * 1048576L) return -1;
            return Insert(db, rows, data, info ?? data.Describe(source, icon), timestamp ?? DateTime.UtcNow, false, edit, preview);
        }, token);

    // Called only after a file picker AND a separate user confirmation.
    public async Task<Result> Import(ClipPolicy policy, string path, CancellationToken token)
    {
        int skipped = 0;
        var result = await Update(policy, (db, rows) =>
        {
            using var old = new Sql(path, true);
            string folder = Path.Combine(Path.GetDirectoryName(path)!, "images");
            old.Read("SELECT kind,content,image_path,pinned,created_at FROM items ORDER BY pinned DESC, created_at DESC, id DESC", r =>
            {
                token.ThrowIfCancellationRequested();
                bool pinned = r.Number(3) != 0;
                if (!DateTime.TryParse(r.Text(4), out var stamp) || !pinned && policy.Days > 0 && stamp.ToUniversalTime() < DateTime.UtcNow.AddDays(-policy.Days))
                { skipped++; return; }
                ClipData data;
                ClipInfo info;
                try
                {
                    switch (r.Text(0))
                    {
                        case "text": data = ClipData.FromText(r.Text(1)); break;
                        case "files": data = ClipData.Files(r.Text(1).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
                        case "image":
                            var name = Path.GetFileName(r.Text(2));
                            if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^clip_[\w.-]+\.png$")) throw new InvalidDataException();
                            var fileInfo = new FileInfo(Path.Combine(folder, name));
                            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 ||
                                (fileInfo.Attributes & FileAttributes.ReparsePoint) != 0 || fileInfo.Length > ClipData.MaxImage) throw new InvalidDataException();
                            data = new(ClipKind.Image, File.ReadAllBytes(fileInfo.FullName));
                            _ = ClipData.Decode(data.Data, 16);
                            break;
                        default: skipped++; return;
                    }
                    info = data.Describe();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { skipped++; return; }
                if (rows.Count >= policy.Count && !rows.Values.Any(i => i.Info.Key == info.Key) ||
                    rows.Values.Sum(x => x.Bytes) + data.Data.Length + 65536 > policy.MB * 1048576L)
                { skipped++; return; }
                Insert(db, rows, data, info, stamp.ToUniversalTime(), pinned, 0);
            });
            return 0;
        }, token);
        return result with { Skipped = skipped };
    }
}
