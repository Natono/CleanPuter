using System.Runtime.InteropServices;

namespace CleanPuter.Core;

/// <summary>The SQLite that ships with Windows, for the few queries browsers need.</summary>
public sealed partial class Sqlite : IDisposable
{
    const string Dll = "winsqlite3";
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial int sqlite3_open_v2(string file, out nint db, int flags, nint vfs);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial int sqlite3_exec(nint db, string sql, nint cb, nint arg, nint err);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial int sqlite3_prepare_v2(nint db, string sql, int n, out nint stmt, nint tail);
    [LibraryImport(Dll)] private static partial int sqlite3_step(nint stmt);
    [LibraryImport(Dll)] private static partial nint sqlite3_column_text(nint stmt, int col);
    [LibraryImport(Dll)] private static partial int sqlite3_finalize(nint stmt);
    [LibraryImport(Dll)] private static partial int sqlite3_close_v2(nint db);
    [LibraryImport(Dll)] private static partial int sqlite3_busy_timeout(nint db, int ms);
    [LibraryImport(Dll)] private static partial nint sqlite3_errmsg(nint db);

    readonly nint _db;

    public Sqlite(string file, bool write, bool create = false)
    {
        int code = sqlite3_open_v2(file, out _db, (write ? 2 : 1) | (create ? 4 : 0), 0);
        if (code != 0) { var e = Error(); sqlite3_close_v2(_db); throw e; }
        sqlite3_busy_timeout(_db, 1500);
    }

    IOException Error() => new(Marshal.PtrToStringUTF8(sqlite3_errmsg(_db)) ?? "SQLite");

    public void Exec(string sql) { if (sqlite3_exec(_db, sql, 0, 0, 0) != 0) throw Error(); }

    public List<string> Column(string sql)
    {
        if (sqlite3_prepare_v2(_db, sql, -1, out var stmt, 0) != 0) throw Error();
        try
        {
            var rows = new List<string>(); int r;
            while ((r = sqlite3_step(stmt)) == 100) rows.Add(Marshal.PtrToStringUTF8(sqlite3_column_text(stmt, 0)) ?? "");
            return r == 101 ? rows : throw Error();
        }
        finally { sqlite3_finalize(stmt); }
    }

    public void Dispose() => sqlite3_close_v2(_db);
}
