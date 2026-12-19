using System.Runtime.InteropServices;
using System.Security.Cryptography;
namespace Upracadabra.Platform.Windows.AppUpdates;
// A no-pins proof is deliberately narrower than interpreting WinGet pin policy.
internal static class FirefoxPinEvidence
{
    internal static string Read()
    {
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Packages","Microsoft.DesktopAppInstaller_8wekyb3d8bbwe","LocalState");
        using var lease=JournalFileAccess.AcquireRoot(root,false);
        var path=Path.Combine(root,"pinning.db");
        if(Exists(path+"-wal")||Exists(path+"-journal"))throw new IOException("WinGet pin state is changing.");
        if(!Exists(path))return Convert.ToHexString(SHA256.HashData("no-pinning-database-v1"u8));
        using var file=JournalFileAccess.OpenVendorFile(lease,"pinning.db");
        if(file.Length is <512 or >4_194_304)throw new IOException("Unsupported pin database size.");
        var bytes=new byte[(int)file.Length];file.ReadExactly(bytes);
        RequireEmptyKnownSchema(bytes);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
    private static bool Exists(string path)
    {
        try{_ = File.GetAttributes(path);return true;}
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
        // Access-denied or other errors are unknown pin evidence, never absence.
    }
    internal static void RequireEmptyKnownSchema(byte[] bytes)
    {
        if(sqlite3_open(":memory:",out var db)!=0)throw new IOException("Pin evidence parser unavailable.");
        var memory=Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes,0,memory,bytes.Length);
            if(sqlite3_deserialize(db,"main",memory,bytes.Length,bytes.Length,4)!=0)throw new IOException("Invalid pin evidence.");
            if(Scalar(db,"PRAGMA integrity_check")!="ok"||Scalar(db,"SELECT group_concat(name, ',') FROM (SELECT name FROM sqlite_master WHERE type='table' ORDER BY name)")!="metadata,pin"
                ||Scalar(db,"SELECT value FROM metadata WHERE name='majorVersion'")!="1"||Scalar(db,"SELECT value FROM metadata WHERE name='minorVersion'")!="0"
                ||Scalar(db,"SELECT count(*) FROM pin")!="0"
                ||Scalar(db,"SELECT group_concat(name||':'||type||':'||\"notnull\"||':'||pk, ',') FROM pragma_table_info('pin')")!="package_id:TEXT:1:0,source_id:TEXT:1:0,type:INT64:1:0,version:TEXT:1:0"
                ||Scalar(db,"SELECT group_concat(name||':'||type||':'||\"notnull\"||':'||pk, ',') FROM pragma_table_info('metadata')")!="name:TEXT:1:1,value:TEXT:1:0")throw new IOException("WinGet pin store is unknown or contains pins. Use the supported manager.");
        }
        finally{sqlite3_close(db);Marshal.FreeHGlobal(memory);}
    }
    private static string Scalar(IntPtr db,string sql)
    {
        if(sqlite3_prepare_v2(db,sql,-1,out var statement,IntPtr.Zero)!=0)throw new IOException("Unsupported pin schema.");
        try{if(sqlite3_step(statement)!=100)throw new IOException("Missing pin evidence.");var value=Marshal.PtrToStringUTF8(sqlite3_column_text(statement,0))??"";if(value.Length>1024||sqlite3_step(statement)!=101)throw new IOException("Ambiguous pin evidence.");return value;}
        finally{sqlite3_finalize(statement);}
    }
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]private static extern int sqlite3_open([MarshalAs(UnmanagedType.LPUTF8Str)]string name,out IntPtr db);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]private static extern int sqlite3_deserialize(IntPtr db,[MarshalAs(UnmanagedType.LPUTF8Str)]string name,IntPtr data,long size,long capacity,uint flags);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]private static extern int sqlite3_prepare_v2(IntPtr db,[MarshalAs(UnmanagedType.LPUTF8Str)]string sql,int length,out IntPtr statement,IntPtr tail);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]private static extern int sqlite3_step(IntPtr statement);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]private static extern IntPtr sqlite3_column_text(IntPtr statement,int column);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]private static extern int sqlite3_close(IntPtr db);
}
