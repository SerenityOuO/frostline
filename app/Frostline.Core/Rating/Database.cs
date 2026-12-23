using System.Runtime.InteropServices;
using System.Text;

namespace Frostline.Rating;

/// <summary>SQLite 的錯誤。訊息只有欄位名稱與原因，不含存進去的內容。</summary>
public sealed class DatabaseException(int code, string message) : Exception(message)
{
    /// <summary>檔案內容壞了（不是忙線、空間不足這類情況），只能重建。</summary>
    public bool Broken => (code & 0xFF) is 11 or 26;
    /// <summary>這個連線只能讀。</summary>
    public bool ReadOnly => (code & 0xFF) == 8;
}

/// <summary>Windows 內建 SQLite（winsqlite3.dll）的小包裝。同一時間只能有一個執行緒使用。</summary>
public sealed partial class Database : IDisposable
{
    const int Done = 101, HasRow = 100, ReadWrite = 2, Create = 4, NoMutex = 0x8000;

    readonly nint db;
    readonly Dictionary<string, Row> statements = [];

    public Database(string file)
    {
        var code = Native.Open(file, out db, ReadWrite | Create | NoMutex, 0);
        if (code == 0) { Native.BusyTimeout(db, 2000); return; }
        var error = Error(code);
        Native.Close(db);
        throw error;
    }

    /// <summary>可以一次好幾句，不帶參數。</summary>
    public void Script(string sql)
    {
        if (Native.Exec(db, sql, 0, 0, 0) is not 0 and var code) throw Error(code);
    }

    public void Run(string sql, params object?[] values) { foreach (var _ in Query(sql, values)) { } }

    /// <summary>
    /// 一列一列往下讀，每次給的都是同一個物件，要留的值當場取出來。
    /// 編譯過的語句會留著重用，所以同一句還沒讀完時不可以再問同一句。
    /// </summary>
    public IEnumerable<Row> Query(string sql, params object?[] values)
    {
        if (!statements.TryGetValue(sql, out var row))
        {
            Require(Native.Prepare(db, sql, -1, out var statement, 0));
            statements[sql] = row = new Row(statement);
        }
        try
        {
            for (int i = 0; i < values.Length; i++) Require(row.Bind(i + 1, values[i]));
            int code;
            while ((code = Native.Step(row.Statement)) == HasRow) yield return row;
            if (code != Done) throw Error(code);
        }
        finally { Native.Reset(row.Statement); }
    }

    /// <summary>全部成功才算數。只讀的工作也該包起來：不包的話每一句都要重新取得一次讀取權，會慢好幾倍。</summary>
    public T Atomically<T>(Func<T> work)
    {
        Run("BEGIN");
        try { var result = work(); Run("COMMIT"); return result; }
        catch
        {
            Native.Exec(db, "ROLLBACK", 0, 0, 0);   // 嚴重錯誤時 SQLite 可能已經自己還原，這裡再失敗也沒關係
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var row in statements.Values) Native.Finalize(row.Statement);
        statements.Clear();
        Native.Close(db);
    }

    void Require(int code) { if (code != 0) throw Error(code); }
    DatabaseException Error(int code) => new(code, $"資料庫錯誤 {code}：{Marshal.PtrToStringUTF8(Native.Message(db))}");

    public sealed class Row(nint statement)
    {
        internal nint Statement => statement;

        internal int Bind(int at, object? value) => value switch
        {
            null => Native.BindNull(statement, at),
            int v => Native.BindLong(statement, at, v),
            long v => Native.BindLong(statement, at, v),
            bool v => Native.BindLong(statement, at, v ? 1 : 0),
            double v => Native.BindDouble(statement, at, v),
            string v when Encoding.UTF8.GetBytes(v) is var bytes => Native.BindText(statement, at, bytes, bytes.Length, -1),
            byte[] v => Native.BindBlob(statement, at, v, v.Length, -1),   // −1：請 SQLite 自己複製一份
            _ => throw new ArgumentException($"不支援的參數型別 {value.GetType().Name}"),
        };

        public bool IsNull(int i) => Native.ColumnType(statement, i) == 5;
        public bool IsBlob(int i) => Native.ColumnType(statement, i) == 4;
        public long Long(int i) => Native.ColumnLong(statement, i);
        public int Int(int i) => (int)Native.ColumnLong(statement, i);
        public double Double(int i) => Native.ColumnDouble(statement, i);
        public string? Text(int i) => IsNull(i) ? null : Encoding.UTF8.GetString(Bytes(Native.ColumnText(statement, i), i));
        /// <summary>只在讀下一列之前有效。</summary>
        public ReadOnlySpan<byte> Blob(int i) => Bytes(Native.ColumnBlob(statement, i), i);
        unsafe ReadOnlySpan<byte> Bytes(nint start, int i) => new((void*)start, Native.ColumnBytes(statement, i));
    }

    static partial class Native
    {
        const string Dll = "winsqlite3.dll";
        // 第一個用到的函式指定只從系統資料夾載入，後面的都會用同一份
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport(Dll, EntryPoint = "sqlite3_open_v2", StringMarshalling = StringMarshalling.Utf8)] internal static partial int Open(string file, out nint db, int flags, nint vfs);
        [LibraryImport(Dll, EntryPoint = "sqlite3_close_v2")] internal static partial int Close(nint db);
        [LibraryImport(Dll, EntryPoint = "sqlite3_busy_timeout")] internal static partial int BusyTimeout(nint db, int milliseconds);
        [LibraryImport(Dll, EntryPoint = "sqlite3_errmsg")] internal static partial nint Message(nint db);
        [LibraryImport(Dll, EntryPoint = "sqlite3_exec", StringMarshalling = StringMarshalling.Utf8)] internal static partial int Exec(nint db, string sql, nint callback, nint state, nint error);
        [LibraryImport(Dll, EntryPoint = "sqlite3_prepare_v2", StringMarshalling = StringMarshalling.Utf8)] internal static partial int Prepare(nint db, string sql, int length, out nint statement, nint tail);
        [LibraryImport(Dll, EntryPoint = "sqlite3_step")] internal static partial int Step(nint statement);
        [LibraryImport(Dll, EntryPoint = "sqlite3_reset")] internal static partial int Reset(nint statement);
        [LibraryImport(Dll, EntryPoint = "sqlite3_finalize")] internal static partial int Finalize(nint statement);
        [LibraryImport(Dll, EntryPoint = "sqlite3_bind_null")] internal static partial int BindNull(nint statement, int at);
        [LibraryImport(Dll, EntryPoint = "sqlite3_bind_int64")] internal static partial int BindLong(nint statement, int at, long value);
        [LibraryImport(Dll, EntryPoint = "sqlite3_bind_double")] internal static partial int BindDouble(nint statement, int at, double value);
        [LibraryImport(Dll, EntryPoint = "sqlite3_bind_text")] internal static partial int BindText(nint statement, int at, byte[] value, int length, nint free);
        [LibraryImport(Dll, EntryPoint = "sqlite3_bind_blob")] internal static partial int BindBlob(nint statement, int at, byte[] value, int length, nint free);
        [LibraryImport(Dll, EntryPoint = "sqlite3_column_type")] internal static partial int ColumnType(nint statement, int i);
        [LibraryImport(Dll, EntryPoint = "sqlite3_column_int64")] internal static partial long ColumnLong(nint statement, int i);
        [LibraryImport(Dll, EntryPoint = "sqlite3_column_double")] internal static partial double ColumnDouble(nint statement, int i);
        [LibraryImport(Dll, EntryPoint = "sqlite3_column_text")] internal static partial nint ColumnText(nint statement, int i);
        [LibraryImport(Dll, EntryPoint = "sqlite3_column_blob")] internal static partial nint ColumnBlob(nint statement, int i);
        [LibraryImport(Dll, EntryPoint = "sqlite3_column_bytes")] internal static partial int ColumnBytes(nint statement, int i);
    }
}
