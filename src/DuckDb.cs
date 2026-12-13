// Minimal read-only access to DuckDB files through duckdb.dll (DuckDB's C API, shipped next to GhostCoach.exe).
// Used to read Le Mans Ultimate's own telemetry recordings (UserData\Telemetry\*.duckdb).
// The game's file is never opened directly: it is copied to a temp file first and opened read-only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GhostCoach
{
    public sealed class DuckDb : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Result { public ulong ColCount, RowCount, RowsChanged; public IntPtr Columns, Error, Internal; }

        const string Dll = "duckdb.dll";
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int duckdb_create_config(out IntPtr config);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int duckdb_set_config(IntPtr config, byte[] name, byte[] option);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void duckdb_destroy_config(ref IntPtr config);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int duckdb_open_ext(byte[] path, out IntPtr db, IntPtr config, out IntPtr error);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void duckdb_close(ref IntPtr db);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int duckdb_connect(IntPtr db, out IntPtr con);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void duckdb_disconnect(ref IntPtr con);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int duckdb_query(IntPtr con, byte[] sql, ref Result result);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void duckdb_destroy_result(ref Result result);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern ulong duckdb_column_count(ref Result result);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern ulong duckdb_row_count(ref Result result);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr duckdb_column_name(ref Result result, ulong col);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr duckdb_result_error(ref Result result);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr duckdb_value_varchar(ref Result result, ulong col, ulong row);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern double duckdb_value_double(ref Result result, ulong col, ulong row);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] static extern bool duckdb_value_is_null(ref Result result, ulong col, ulong row);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void duckdb_free(IntPtr p);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibrary(string path);

        static bool _loaded;
        /// Loads duckdb.dll from next to GhostCoach.exe (or a given folder). False when it isn't there.
        public static bool Available(string folder = null)
        {
            if (_loaded) return true;
            string dir = folder ?? AppDomain.CurrentDomain.BaseDirectory;
            string p = Path.Combine(dir, Dll);
            if (!File.Exists(p)) return false;
            _loaded = LoadLibrary(p) != IntPtr.Zero;
            return _loaded;
        }

        IntPtr _db, _con;
        readonly string _copy;

        /// Opens a copy of the file read-only.
        public DuckDb(string file)
        {
            if (!Available()) throw new FileNotFoundException("duckdb.dll is missing next to GhostCoach.exe");
            _copy = Path.Combine(Path.GetTempPath(), "GhostCoach_" + Guid.NewGuid().ToString("N") + ".duckdb");
            using (var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = File.Create(_copy)) src.CopyTo(dst);
            IntPtr cfg, err;
            duckdb_create_config(out cfg);
            duckdb_set_config(cfg, Z("access_mode"), Z("READ_ONLY"));
            int st = duckdb_open_ext(Z(_copy), out _db, cfg, out err);
            duckdb_destroy_config(ref cfg);
            if (st != 0)
            {
                string msg = Str(err); if (err != IntPtr.Zero) duckdb_free(err);
                Cleanup();
                throw new InvalidDataException("Could not open " + Path.GetFileName(file) + ": " + msg);
            }
            if (duckdb_connect(_db, out _con) != 0) { Cleanup(); throw new InvalidDataException("Could not connect to " + Path.GetFileName(file)); }
        }

        static byte[] Z(string s) { var b = Encoding.UTF8.GetBytes(s ?? ""); var o = new byte[b.Length + 1]; Array.Copy(b, o, b.Length); return o; }
        static string Str(IntPtr p)
        {
            if (p == IntPtr.Zero) return "";
            int n = 0; while (Marshal.ReadByte(p, n) != 0) n++;
            var b = new byte[n]; Marshal.Copy(p, b, 0, n);
            return Encoding.UTF8.GetString(b);
        }

        /// A query's columns and rows as strings (null for SQL NULL).
        public List<string[]> Rows(string sql, out string[] columns)
        {
            var r = new Result();
            try
            {
                if (duckdb_query(_con, Z(sql), ref r) != 0) throw new InvalidDataException(Str(duckdb_result_error(ref r)));
                int nc = (int)duckdb_column_count(ref r); ulong nr = duckdb_row_count(ref r);
                columns = new string[nc];
                for (int c = 0; c < nc; c++) columns[c] = Str(duckdb_column_name(ref r, (ulong)c));
                var rows = new List<string[]>((int)Math.Min(nr, 1000000));
                for (ulong i = 0; i < nr; i++)
                {
                    var row = new string[nc];
                    for (int c = 0; c < nc; c++)
                    {
                        if (duckdb_value_is_null(ref r, (ulong)c, i)) continue;
                        var p = duckdb_value_varchar(ref r, (ulong)c, i);
                        row[c] = Str(p); duckdb_free(p);
                    }
                    rows.Add(row);
                }
                return rows;
            }
            finally { duckdb_destroy_result(ref r); }
        }

        /// A query's columns as numbers (NaN for NULL), fast path for telemetry channels.
        public double[][] Numbers(string sql, out string[] columns)
        {
            var r = new Result();
            try
            {
                if (duckdb_query(_con, Z(sql), ref r) != 0) throw new InvalidDataException(Str(duckdb_result_error(ref r)));
                int nc = (int)duckdb_column_count(ref r); ulong nr = duckdb_row_count(ref r);
                columns = new string[nc];
                var o = new double[nc][];
                for (int c = 0; c < nc; c++)
                {
                    columns[c] = Str(duckdb_column_name(ref r, (ulong)c));
                    o[c] = new double[nr];
                    for (ulong i = 0; i < nr; i++) o[c][i] = duckdb_value_is_null(ref r, (ulong)c, i) ? double.NaN : duckdb_value_double(ref r, (ulong)c, i);
                }
                return o;
            }
            finally { duckdb_destroy_result(ref r); }
        }

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int duckdb_open(byte[] path, out IntPtr db);

        /// Selftest only: creates a new DuckDB file and runs SQL statements in it.
        public static void CreateForTest(string path, IEnumerable<string> statements)
        {
            if (!Available()) throw new FileNotFoundException("duckdb.dll is missing");
            IntPtr db, con;
            if (duckdb_open(Z(path), out db) != 0) throw new InvalidDataException("Could not create " + path);
            try
            {
                if (duckdb_connect(db, out con) != 0) throw new InvalidDataException("Could not connect");
                try
                {
                    foreach (var sql in statements)
                    {
                        var r = new Result();
                        int st = duckdb_query(con, Z(sql), ref r);
                        string err = st != 0 ? Str(duckdb_result_error(ref r)) : null;
                        duckdb_destroy_result(ref r);
                        if (err != null) throw new InvalidDataException(err + " in: " + sql);
                    }
                }
                finally { duckdb_disconnect(ref con); }
            }
            finally { duckdb_close(ref db); }
        }

        void Cleanup()
        {
            if (_con != IntPtr.Zero) duckdb_disconnect(ref _con);
            if (_db != IntPtr.Zero) duckdb_close(ref _db);
            try { if (_copy != null && File.Exists(_copy)) File.Delete(_copy); } catch { }
            try { if (_copy != null && File.Exists(_copy + ".wal")) File.Delete(_copy + ".wal"); } catch { }
        }

        public void Dispose() { Cleanup(); }
    }
}
