using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Viktor;

// Windows supplies the SQLite engine. All access is serialized by ArchiveIndex.
// Only static SQL is prepared. Paths, timestamps and all other values are bound.
internal sealed class IndexDatabase : IDisposable
{
    const string Library = "winsqlite3.dll";
    [DllImport(Library, CharSet=CharSet.Unicode, ExactSpelling=true)] static extern int sqlite3_open16(string file, out IntPtr db);
    [DllImport(Library)] static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Library)] static extern int sqlite3_busy_timeout(IntPtr db,int ms);
    [DllImport(Library)] static extern IntPtr sqlite3_errmsg16(IntPtr db);
    [DllImport(Library, CharSet=CharSet.Unicode, ExactSpelling=true)] static extern int sqlite3_prepare16_v2(IntPtr db,string sql,int count,out IntPtr stmt,IntPtr tail);
    [DllImport(Library)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Library)] static extern int sqlite3_reset(IntPtr stmt);
    [DllImport(Library)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Library)] static extern int sqlite3_bind_int64(IntPtr stmt,int pos,long value);
    [DllImport(Library, CharSet=CharSet.Unicode, ExactSpelling=true)] static extern int sqlite3_bind_text16(IntPtr stmt,int pos,string value,int bytes,IntPtr destructor);
    [DllImport(Library)] static extern long sqlite3_column_int64(IntPtr stmt,int i);
    [DllImport(Library)] static extern IntPtr sqlite3_column_text16(IntPtr stmt,int i);
    IntPtr db;
    public IndexDatabase(string file)
    {
        try
        {
            Check(sqlite3_open16(file,out db));
            Check(sqlite3_busy_timeout(db,1200));
            Execute("PRAGMA trusted_schema=OFF");
            Execute("PRAGMA synchronous=NORMAL");
            Execute("CREATE TABLE IF NOT EXISTS photos(name TEXT PRIMARY KEY COLLATE NOCASE, day INTEGER NOT NULL, time INTEGER NOT NULL, camera TEXT NOT NULL, bytes INTEGER NOT NULL, modified INTEGER NOT NULL, score INTEGER DEFAULT -1, changed INTEGER DEFAULT 0, tiles INTEGER DEFAULT 0, seen INTEGER NOT NULL)");
            Execute("CREATE INDEX IF NOT EXISTS by_day ON photos(day,time,camera)");
            Execute("CREATE INDEX IF NOT EXISTS by_camera ON photos(camera,time)");
            Execute("CREATE TABLE IF NOT EXISTS skips(day INTEGER, camera TEXT, count INTEGER, bytes INTEGER, PRIMARY KEY(day,camera))");
        }
        catch { Dispose(); throw; }
    }
    internal sealed class Broken(string message) : IOException(message);
    void Check(int rc)
    {
        if (rc==0) return;
        string message=db==IntPtr.Zero ? "Cannot open local index" : Marshal.PtrToStringUni(sqlite3_errmsg16(db))??"Index error";
        if ((rc&255) is 11 or 26) throw new Broken(message);
        throw new IOException($"SQLite ({rc}) {message}");
    }
    public Statement Prepare(string sql) => new(this,sql);
    public void Execute(string sql) { using var cmd=Prepare(sql); cmd.Execute(); }
    public void Transaction(Action body)
    {
        Execute("BEGIN IMMEDIATE");
        try { body(); Execute("COMMIT"); }
        catch { try { Execute("ROLLBACK"); } catch { } throw; }
    }
    public void Dispose()
    {
        if (db==IntPtr.Zero) return;
        sqlite3_close_v2(db); db=IntPtr.Zero;
    }
    public sealed class Statement : IDisposable
    {
        IntPtr handle;
        readonly IndexDatabase owner;
        public Statement(IndexDatabase owner,string sql)
        {
            this.owner=owner;
            owner.Check(sqlite3_prepare16_v2(owner.db,sql,-1,out handle,IntPtr.Zero));
        }
        public Statement Set(int pos,long value) { owner.Check(sqlite3_bind_int64(handle,pos,value)); return this; }
        public Statement Set(int pos,string value)
        {
            owner.Check(sqlite3_bind_text16(handle,pos,value,checked(value.Length*2),new IntPtr(-1)));return this;
        }
        public long Number(int pos)=>sqlite3_column_int64(handle,pos);
        public string Text(int pos)=>Marshal.PtrToStringUni(sqlite3_column_text16(handle,pos))??"";
        public bool Read()
        {
            int rc=sqlite3_step(handle);
            if(rc==100) return true;
            if(rc!=101)owner.Check(rc);
            return false;
        }
        public void Execute()
        {
            while(Read()) { }
            owner.Check(sqlite3_reset(handle));
        }
        public void Dispose()
        {
            if(handle==IntPtr.Zero)return;
            sqlite3_finalize(handle);handle=IntPtr.Zero;
        }
    }
}
