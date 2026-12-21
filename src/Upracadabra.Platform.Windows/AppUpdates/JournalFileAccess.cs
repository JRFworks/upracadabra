using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace Upracadabra.Platform.Windows.AppUpdates;
internal static class JournalFileAccess
{
    internal sealed class RootLease(string path,List<SafeFileHandle> handles):IDisposable
    {
        private bool disposed;
        internal string Path {get;}=path;
        internal void AssertActive()=>ObjectDisposedException.ThrowIf(disposed,this);
        public void Dispose(){if(disposed)return;disposed=true;for(var i=handles.Count-1;i>=0;i--)handles[i].Dispose();}
    }
    // Normalize and reject unsupported namespaces before any filesystem or drive inquiry.
    internal static string NormalizeLocalRoot(string root)
    {
        if(string.IsNullOrWhiteSpace(root)||!Path.IsPathFullyQualified(root)||root.Length>1024
            ||root.Skip(2).Contains(':')||root.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar).Any(p=>p is "." or ".."))throw new IOException("Unsupported journal root.");
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if(full.Length<=3||!char.IsAsciiLetter(full[0])||full[1]!=':'||full[2]!='\\')throw new IOException("A dedicated local drive directory is required.");
        return full;
    }
    internal static RootLease AcquireRoot(string root,bool create,bool allowChildRename=false)
    {
        var full=NormalizeLocalRoot(root);var drive=Path.GetPathRoot(full)!;
        if(GetDriveType(drive) is not (2 or 3 or 6))throw new IOException("A supported local drive is required.");
        var handles=new List<SafeFileHandle>();
        try
        {
            var path=drive;handles.Add(OpenDirectory(path,allowChildRename));
            foreach(var part in full[drive.Length..].Split(Path.DirectorySeparatorChar))
            {
                path=Path.Combine(path,part);
                try{handles.Add(OpenDirectory(path,allowChildRename));}
                catch(Win32Exception e)when(create && e.NativeErrorCode is 2 or 3)
                {
                    // Parent and every ancestor remain open without write/delete sharing.
                    // Create exactly one child, then verify and hold it before proceeding.
                    if(!CreateDirectory(path,IntPtr.Zero) && Marshal.GetLastWin32Error()!=183)throw new Win32Exception(Marshal.GetLastWin32Error());
                    handles.Add(OpenDirectory(path,allowChildRename));
                }
            }
            return new(full,handles);
        }
        catch{for(var i=handles.Count-1;i>=0;i--)handles[i].Dispose();throw;}
    }
    private static SafeFileHandle OpenDirectory(string path,bool allowChildRename)
    {
        var handle=CreateFile(path,0x80000000,allowChildRename?3u:1u,IntPtr.Zero,3,0x02000000|0x00200000,IntPtr.Zero);
        if(handle.IsInvalid){var error=Marshal.GetLastWin32Error();handle.Dispose();throw new Win32Exception(error);}
        try
        {
            if(!GetFileInformationByHandle(handle,out var info)||(info.Attributes&0x410)!=0x10)throw new IOException("Journal ancestry is redirected or not a directory.");
            VerifyPath(handle,path);return handle;
        }
        catch{handle.Dispose();throw;}
    }
    internal static FileStream Open(RootLease root,bool write,bool create,bool allowRename=false)
    {
        return OpenNamed(root,FileUpdateAttemptJournal.FileName,write,create,allowRename);
    }
    internal static FileStream OpenNamed(RootLease root,string name,bool write,bool create,bool allowRename=false)
    {
        root.AssertActive();
        if(name!=FileUpdateAttemptJournal.FileName&&(name.Length!=43||!name.StartsWith("held-",StringComparison.Ordinal)||!name.EndsWith(".jsonl",StringComparison.Ordinal)||!Guid.TryParseExact(name.Substring(5,32),"N",out var heldId)||heldId==Guid.Empty))throw new IOException("Unsupported journal filename.");
        if(create&&name!=FileUpdateAttemptJournal.FileName)throw new IOException("Only the active slot can be created.");
        return OpenChecked(root,name,write,create,allowRename);
    }
    // Read-only reuse of the validated local ancestry/handle primitive. No metadata
    // name is ever accepted by the journal write/create or rename interfaces.
    internal static FileStream OpenNuspec(RootLease root,string packageId)
    {
        if(packageId.Length is <1 or >256||!char.IsAsciiLetterOrDigit(packageId[0])
            ||!packageId.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '_' or '-'))throw new IOException("Unsupported metadata name.");
        return OpenChecked(root,packageId+".nuspec",false,false,false);
    }
    internal static FileStream OpenDiagnosticLog(RootLease root,string name)
    {
        if(!System.Text.RegularExpressions.Regex.IsMatch(name,@"\AWinGetCOM-[0-9]{4}-[0-9]{2}-[0-9]{2}-[0-9]{2}-[0-9]{2}-[0-9]{2}\.[0-9]{3}\.log\z"))throw new IOException("Unsupported diagnostic filename.");
        return OpenChecked(root,name,false,false,false);
    }
    internal static FileStream OpenCompletedSnapshot(RootLease root,Guid id)
    {if(id==Guid.Empty)throw new IOException("Invalid snapshot identity.");return OpenChecked(root,$"completed-{id:N}.jsonl",false,false,false);}
    internal static FileStream OpenActivationReceipt(RootLease root,Guid id,bool create)
    {if(id==Guid.Empty)throw new IOException("Invalid activation identity.");return OpenChecked(root,$"activation-{id:N}.json",create,create,false);}
    internal static FileStream OpenRetryReceipt(RootLease root,Guid id,bool create)
    {if(id==Guid.Empty)throw new IOException("Invalid retry identity.");return OpenChecked(root,$"retry-{id:N}.json",create,create,false);}
    internal static FileStream OpenRecoveryReceipt(RootLease root,Guid id,bool create)
    {if(id==Guid.Empty)throw new IOException("Invalid recovery identity.");return OpenChecked(root,$"recovery-{id:N}.json",create,create,false);}
    internal static FileStream OpenVendorFile(RootLease root, string name, bool create = false)
    {
        if (name.Length is <1 or >128 || name.IndexOfAny(['/', '\\', ':']) >= 0 || name is "." or "..") throw new IOException("Invalid vendor filename.");
        return OpenChecked(root, name, create, create, false, shareRead: true);
    }
    // Only the exact current stage is eligible. No enumeration of sibling stages, recursion, or path deletion.
    internal static bool ReleaseVendorStage(string parent,string name,string directoryIdentity,string? installerIdentity,bool safeToRelease)
    {
        return safeToRelease && ReleaseStage(parent, name, directoryIdentity, "installer.exe", installerIdentity, null);
    }
    internal static bool ReleasePythonStage(string parent, string name, string directoryIdentity,
        string? installerIdentity, string version, string? answerIdentity)
    {
        if (!Core.AppUpdates.PythonSetupPolicy.Stable(version)) return false;
        return ReleaseStage(parent, name, directoryIdentity, $"python-{version}-amd64.exe", installerIdentity, answerIdentity);
    }
    private static bool ReleaseStage(string parent, string name, string directoryIdentity,
        string installerName, string? installerIdentity, string? answerIdentity)
    {
        if (!Guid.TryParseExact(name, "N", out var id) || id == Guid.Empty) return false;
        try
        {
            using var parentLease=AcquireRoot(parent,false,allowChildRename:true);
            var path=Path.Combine(parentLease.Path,name);
            using var directory=CreateFile(path,0x80010000,3,IntPtr.Zero,3,0x02000000|0x00200000,IntPtr.Zero);
            if(directory.IsInvalid||!GetFileInformationByHandle(directory,out var info)||(info.Attributes&0x410)!=0x10||Identity(directory)!=directoryIdentity)return false;
            VerifyPath(directory,path);
            var owned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (installerIdentity is not null) owned[Path.Combine(path, installerName)] = installerIdentity;
            if (answerIdentity is not null) owned[Path.Combine(path, "unattend.xml")] = answerIdentity;
            var entries = Directory.EnumerateFileSystemEntries(path).Take(owned.Count + 1).ToArray();
            if (entries.Length != owned.Count || entries.Any(entry => !owned.ContainsKey(entry))) return false;
            var handles = new List<SafeFileHandle>();
            try
            {
                foreach (var (entry, identity) in owned)
                {
                    var file = CreateFile(entry, 0x80010000, 1, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
                    handles.Add(file);
                    if (file.IsInvalid || !GetFileInformationByHandle(file, out info) || info.Links != 1
                        || (info.Attributes & 0x410) != 0 || Identity(file) != identity) return false;
                    VerifyPath(file, entry);
                }
                foreach (var file in handles) MarkForDeletion(file);
            }
            finally { foreach (var file in handles) file.Dispose(); }
            // Windows refuses deleting a nonempty directory; a late extra entry is preserved.
            MarkForDeletion(directory);return true;
        }
        catch(Exception error)when(error is IOException or Win32Exception or UnauthorizedAccessException){return false;}
    }
    private static void MarkForDeletion(SafeFileHandle handle)
    {
        var disposition=Marshal.AllocHGlobal(4);
        try{Marshal.WriteInt32(disposition,1);if(!SetFileInformationByHandle(handle,4,disposition,4))throw new Win32Exception(Marshal.GetLastWin32Error());}
        finally{Marshal.FreeHGlobal(disposition);}
    }
    internal static string Identity(Microsoft.Win32.SafeHandles.SafeFileHandle file)
    {
        if (!GetFileInformationByHandle(file, out var info)) throw new IOException("File identity unavailable.");
        return $"{info.Volume:X8}:{info.IndexHigh:X8}{info.IndexLow:X8}";
    }
    internal static string DirectoryIdentity(RootLease root)
    { root.AssertActive(); using var handle = OpenDirectory(root.Path, false); return Identity(handle); }
    private static FileStream OpenChecked(RootLease root,string name,bool write,bool create,bool allowRename,bool shareRead=false)
    {
        root.AssertActive();var path=Path.Combine(root.Path,name);
        var handle=CreateFile(path,write?0xC0000000u|(allowRename?0x10000u:0):0x80000000u,shareRead?1u:0u,IntPtr.Zero,create?1u:3u,0x00200000u|0x40000000u|(write?0x80000000u:0),IntPtr.Zero);
        if(handle.IsInvalid){var error=Marshal.GetLastWin32Error();handle.Dispose();throw new Win32Exception(error);}
        try
        {
            if(!GetFileInformationByHandle(handle,out var info)||info.Links!=1||(info.Attributes&0x410)!=0)throw new IOException("Unsafe journal file identity.");
            VerifyPath(handle,path);return new FileStream(handle,write?FileAccess.ReadWrite:FileAccess.Read,4096,isAsync:true);
        }
        catch{handle.Dispose();throw;}
    }
    internal static void Archive(FileStream file,RootLease root,Guid id,string prefix="completed")
    {
        root.AssertActive();if(prefix is not ("completed" or "held"))throw new IOException("Unsupported archive kind.");var name=Encoding.Unicode.GetBytes(Path.Combine(root.Path,$"{prefix}-{id:N}.jsonl"));
        var offset=Marshal.OffsetOf<RenameInformation>(nameof(RenameInformation.FileName)).ToInt32();
        var size=checked(offset+name.Length+2);var buffer=Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(new RenameInformation {RootDirectory=IntPtr.Zero,FileNameLength=(uint)name.Length},buffer,false);
            Marshal.Copy(name,0,IntPtr.Add(buffer,offset),name.Length);Marshal.WriteInt16(buffer,offset+name.Length,0);
            // Rename the verified open file inside its held parent. No source-path reopen,
            // no replacement flag and no close/reopen identity gap.
            if(!SetFileInformationByHandle(file.SafeFileHandle,3,buffer,(uint)size))throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally{Marshal.FreeHGlobal(buffer);}
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct RenameInformation
    {public uint Flags;public IntPtr RootDirectory;public uint FileNameLength;public char FileName;}
    [DllImport("kernel32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetFileInformationByHandle(SafeFileHandle file,int informationClass,IntPtr information,uint size);
    private static void VerifyPath(SafeFileHandle handle,string expected)
    {
        var buffer=new StringBuilder(32768);var length=GetFinalPathNameByHandle(handle,buffer,(uint)buffer.Capacity,0);
        if(length==0||length>=buffer.Capacity)throw new IOException("Journal handle path is unresolved.");
        var actual=buffer.ToString();if(actual.StartsWith(@"\\?\",StringComparison.Ordinal))actual=actual[4..];
        if(!actual.Equals(expected,StringComparison.OrdinalIgnoreCase))throw new IOException("Journal handle path changed.");
    }
    [StructLayout(LayoutKind.Sequential)]private struct FileInformation
    {public uint Attributes;public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;}
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",EntryPoint="CreateDirectoryW",CharSet=CharSet.Unicode,SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool CreateDirectory(string path,IntPtr security);
    [DllImport("kernel32.dll",EntryPoint="GetDriveTypeW",CharSet=CharSet.Unicode)]private static extern uint GetDriveType(string root);
    [DllImport("kernel32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInformation information);
    [DllImport("kernel32.dll",EntryPoint="GetFinalPathNameByHandleW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern uint GetFinalPathNameByHandle(SafeFileHandle file,StringBuilder path,uint length,uint flags);
}
