using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace TabExplorer
{
    // Private disposable database. SQL only contains constants, integers and SHA-256 hex keys.
    // The payload (including a cover's relative filename) is protected for this Windows user.
    sealed class ThumbnailStore : IDisposable
    {
        const string Lib = "winsqlite3.dll";
        [DllImport(Lib, CharSet=CharSet.Unicode, ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_open16(string path, out IntPtr db);
        [DllImport(Lib, ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_close(IntPtr db);
        [DllImport(Lib, CharSet=CharSet.Unicode, ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int bytes, out IntPtr query, IntPtr tail);
        [DllImport(Lib, ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_step(IntPtr query);
        [DllImport(Lib, ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_finalize(IntPtr query);
        [DllImport(Lib)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_reset(IntPtr query);
        [DllImport(Lib)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_clear_bindings(IntPtr query);
        [DllImport(Lib, CharSet=CharSet.Unicode, ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_bind_text16(IntPtr query, int index, string text, int length, IntPtr destroy);
        [DllImport(Lib)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_bind_int64(IntPtr query, int index, long value);
        [DllImport(Lib, ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern long sqlite3_column_int64(IntPtr query, int column);
        [DllImport(Lib, ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_column_bytes(IntPtr query, int column);
        [DllImport(Lib, ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern IntPtr sqlite3_column_blob(IntPtr query, int column);
        [DllImport(Lib, ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_bind_blob(IntPtr query, int index, byte[] payload, int length, IntPtr destroy);

        internal sealed class Error : IOException
        {
            public int Code;
            public Error(int code) : base("SQLite " + code) { Code = code; }
        }
        IntPtr db, lookup, insert;
        ThumbnailCipher cipher;
        long limit, pageSize;
        bool pruning;
        public long FileBytes { get { return Sql("PRAGMA page_count") * pageSize; } }
        public long Used { get { return FileBytes - Sql("PRAGMA freelist_count") * pageSize; } }
        public long Count { get { return Sql("SELECT COUNT(*) FROM thumbs"); } }
        public static long Day { get { return DateTime.UtcNow.Ticks / TimeSpan.TicksPerDay; } }

        static void Check(int code) { if (code != 0) throw new Error(code); }
        long Sql(string text, byte[] payload = null, Action<IntPtr> read = null)
        {
            IntPtr q;
            Check(sqlite3_prepare16_v2(db, text, -1, out q, IntPtr.Zero));
            try
            {
                if (payload != null) Check(sqlite3_bind_blob(q, 1, payload, payload.Length, new IntPtr(-1)));
                long value = 0;
                int code;
                while ((code = sqlite3_step(q)) == 100)
                {
                    value = sqlite3_column_int64(q, 0);
                    if (read != null) read(q);
                }
                if (code != 101) throw new Error(code);
                return value;
            }
            finally { sqlite3_finalize(q); }
        }
        public ThumbnailStore(string file, int mb)
        {
            try
            {
                Check(sqlite3_open16(file, out db));
                Sql("PRAGMA busy_timeout=120");
                Sql("PRAGMA trusted_schema=OFF");
                Sql("PRAGMA auto_vacuum=INCREMENTAL");
                Sql("PRAGMA journal_mode=DELETE");
                Sql("PRAGMA synchronous=NORMAL");
                Sql("PRAGMA cache_size=-2048");
                Sql("CREATE TABLE IF NOT EXISTS thumbs(k TEXT PRIMARY KEY, parent TEXT, stamp INTEGER, bytes INTEGER, used INTEGER, born INTEGER, data BLOB)");
                Sql("CREATE INDEX IF NOT EXISTS last_use ON thumbs(used)");
                Sql("CREATE INDEX IF NOT EXISTS by_parent ON thumbs(parent)");
                Sql("CREATE TABLE IF NOT EXISTS cache_key(id INTEGER PRIMARY KEY, wrapped BLOB NOT NULL)");
                byte[] wrapped = null;
                Sql("SELECT id,wrapped FROM cache_key WHERE id=1", null, q => {
                    int count = sqlite3_column_bytes(q, 1);
                    if (count < 1 || count > 16384) throw new CryptographicException();
                    wrapped = new byte[count];
                    Marshal.Copy(sqlite3_column_blob(q, 1), wrapped, 0, count);
                });
                cipher = new ThumbnailCipher(wrapped, data => Sql("INSERT INTO cache_key VALUES(1,?)", data));
                pageSize = Sql("PRAGMA page_size");
                limit = (long)mb * 1048576;
                Sql("PRAGMA max_page_count=" + (limit / pageSize));
                Check(sqlite3_prepare16_v2(db, "SELECT born,used,data FROM thumbs WHERE k=? AND stamp=? AND bytes=?", -1, out lookup, IntPtr.Zero));
                Check(sqlite3_prepare16_v2(db, "INSERT OR REPLACE INTO thumbs VALUES(?,?,?,?,?5,?5,?6)", -1, out insert, IntPtr.Zero));
            }
            catch { Dispose(); throw; }
        }
        public byte[] Get(string key, long stamp, long bytes, out long born, out long used)
        {
            born = used = 0;
            byte[] buffer;
            try
            {
                Check(sqlite3_bind_text16(lookup,1,key,-1,new IntPtr(-1)));
                Check(sqlite3_bind_int64(lookup,2,stamp));
                Check(sqlite3_bind_int64(lookup,3,bytes));
                int result = sqlite3_step(lookup);
                if (result == 101) return null;
                if (result != 100) throw new Error(result);
                born = sqlite3_column_int64(lookup,0);
                used = sqlite3_column_int64(lookup,1);
                int n = sqlite3_column_bytes(lookup,2);
                if (n < 1 || n > 524288) return null;
                buffer = new byte[n];
                Marshal.Copy(sqlite3_column_blob(lookup,2), buffer, 0, n);
            }
            finally { sqlite3_reset(lookup); sqlite3_clear_bindings(lookup); }
            try { return cipher.Transform(key, stamp, bytes, buffer, false); }
            catch (CryptographicException) { return null; }
        }
        public void Put(string key, string parent, long stamp, long bytes, byte[] data)
        {
            var buffer = cipher.Transform(key, stamp, bytes, data, true);
            try
            {
                Check(sqlite3_bind_text16(insert,1,key,-1,new IntPtr(-1)));
                Check(sqlite3_bind_text16(insert,2,parent,-1,new IntPtr(-1)));
                Check(sqlite3_bind_int64(insert,3,stamp));
                Check(sqlite3_bind_int64(insert,4,bytes));
                Check(sqlite3_bind_int64(insert,5,Day));
                Check(sqlite3_bind_blob(insert,6,buffer,buffer.Length,new IntPtr(-1)));
                int result = sqlite3_step(insert);
                if (result != 101) throw new Error(result);
            }
            finally { sqlite3_reset(insert); sqlite3_clear_bindings(insert); }
        }
        public void Touch(string key) { Sql("UPDATE thumbs SET used=" + Day + " WHERE k='" + key + "'"); }
        public void Remove(string key) { Sql("DELETE FROM thumbs WHERE k='" + key + "'"); }
        public void RemoveFolder(string key) { Sql("DELETE FROM thumbs WHERE k='" + key + "' OR parent='" + key + "'"); }
        public void Batch(Action action)
        {
            Sql("BEGIN IMMEDIATE");
            try { action(); Sql("COMMIT"); }
            catch { try { Sql("ROLLBACK"); } catch (Error) {} throw; }
        }
        // Bound each maintenance step. Count actual database pages (including indexes),
        // not the sum of encoded image sizes. Avoid a full VACUUM or any source traversal.
        public bool Trim(bool manual)
        {
            long used = Used;
            if (used >= limit * 9 / 10 || manual && used > limit * 3 / 4) pruning = true;
            if (used <= limit * 3 / 4) pruning = false;
            Sql("DELETE FROM thumbs WHERE rowid IN (SELECT rowid FROM thumbs " +
                (pruning ? "" : "WHERE used<" + (Day - 90)) + " ORDER BY used,rowid LIMIT 32)");
            bool more = Sql("SELECT changes()") >= 32;
            if (Sql("PRAGMA freelist_count") > 128 || manual || FileBytes > limit)
                Sql("PRAGMA incremental_vacuum(256)");
            return more || FileBytes > limit;
        }
        public void Dispose()
        {
            if (cipher != null) { cipher.Dispose(); cipher = null; }
            if (lookup != IntPtr.Zero) { sqlite3_finalize(lookup); lookup = IntPtr.Zero; }
            if (insert != IntPtr.Zero) { sqlite3_finalize(insert); insert = IntPtr.Zero; }
            if (db != IntPtr.Zero) { sqlite3_close(db); db = IntPtr.Zero; }
        }
    }
}
