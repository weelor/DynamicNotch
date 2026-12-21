namespace DynamicNotch;

// Windows 11 ships SQLite. Use fixed statements with bound parameters only.
internal sealed class Sql : IDisposable
{
    const string Lib = "winsqlite3.dll";
    [DllImport(Lib)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string name, out nint db, int flags, nint vfs);
    [DllImport(Lib)] static extern int sqlite3_close_v2(nint db);
    [DllImport(Lib)] static extern int sqlite3_busy_timeout(nint db, int ms);
    [DllImport(Lib)] static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int n, out nint stmt, nint tail);
    [DllImport(Lib)] static extern int sqlite3_bind_int64(nint stmt, int i, long v);
    [DllImport(Lib)] static extern int sqlite3_bind_blob(nint stmt, int i, byte[] bytes, int n, nint destructor);
    [DllImport(Lib)] static extern int sqlite3_step(nint stmt);
    [DllImport(Lib)] static extern long sqlite3_column_int64(nint stmt, int i);
    [DllImport(Lib)] static extern int sqlite3_column_bytes(nint stmt, int i);
    [DllImport(Lib)] static extern nint sqlite3_column_text(nint stmt, int i);
    [DllImport(Lib)] static extern nint sqlite3_column_blob(nint stmt, int i);
    [DllImport(Lib)] static extern int sqlite3_finalize(nint stmt);
    nint db;
    public Sql(string file, bool readOnly = false)
    {
        try
        {
            Check(sqlite3_open_v2(file, out db, readOnly ? 1 : 6, 0));
            Check(sqlite3_busy_timeout(db, 1000));
            Run("PRAGMA trusted_schema=OFF");
            if (readOnly) Run("PRAGMA query_only=ON");
        }
        catch { Dispose(); throw; }
    }
    static void Check(int rc) { if (rc != 0) throw new IOException($"SQLite {rc}"); }
    public void Run(string sql, params object[] args) => Read(sql, _ => { }, args);
    public void Read(string sql, Action<Row> visit, params object[] args)
    {
        Check(sqlite3_prepare_v2(db, sql, -1, out var s, 0));
        try
        {
            for (int i = 0; i < args.Length; i++)
                Check(args[i] is byte[] b ? sqlite3_bind_blob(s, i + 1, b, b.Length, -1)
                    : sqlite3_bind_int64(s, i + 1, Convert.ToInt64(args[i])));
            int step;
            while ((step = sqlite3_step(s)) == 100) visit(new Row(s));
            if (step != 101) Check(step);
        }
        finally { sqlite3_finalize(s); }
    }
    internal readonly struct Row(nint stmt)
    {
        internal long Number(int i) => sqlite3_column_int64(stmt, i);
        internal string Text(int i)
        {
            var ptr = sqlite3_column_text(stmt, i);
            if (ptr == 0) return "";
            int size = sqlite3_column_bytes(stmt, i);
            if (size > 8 * 1024 * 1024) throw new InvalidDataException();
            return Marshal.PtrToStringUTF8(ptr, size) ?? "";
        }
        internal byte[] Blob(int i)
        {
            var ptr = sqlite3_column_blob(stmt, i);
            int size = sqlite3_column_bytes(stmt, i);
            if (size <= 0 || size > 80 * 1024 * 1024) throw new InvalidDataException();
            var b = new byte[size]; Marshal.Copy(ptr, b, 0, size); return b;
        }
    }
    public void Dispose() { if (db != 0) sqlite3_close_v2(db); db = 0; }
}
