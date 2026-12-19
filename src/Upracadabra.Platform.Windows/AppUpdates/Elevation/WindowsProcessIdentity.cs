using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace Upracadabra.Platform.Windows.AppUpdates.Elevation;
public static class WindowsProcessIdentity
{
 public static bool IsElevated(){using var identity=WindowsIdentity.GetCurrent();return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);}
 public static ElevationPeerFacts Capture(int pid)
 {
  using var process=OpenProcess(0x00101000,false,pid);if(process.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
  if(!GetProcessTimes(process,out var created,out _,out _,out _))throw new Win32Exception(Marshal.GetLastWin32Error());
  var image=new StringBuilder(32768);var size=image.Capacity;if(!QueryFullProcessImageName(process,0,image,ref size))throw new Win32Exception(Marshal.GetLastWin32Error());
  if(!OpenProcessToken(process,8,out var token))throw new Win32Exception(Marshal.GetLastWin32Error());
  using(token)
  {
   using var identity=new WindowsIdentity(token.DangerousGetHandle());var sid=identity.User?.Value??throw new ElevationIdentityException("The original Windows account could not be established.");
   if(!GetTokenInformation(token,20,out var elevated,4,out _))throw new Win32Exception(Marshal.GetLastWin32Error());
   if(!ProcessIdToSessionId((uint)pid,out var session))throw new Win32Exception(Marshal.GetLastWin32Error());
   var path=Path.GetFullPath(image.ToString());return new(pid,DateTime.FromFileTimeUtc(created).Ticks,sid,(int)session,path,elevated!=0,IsProtectedInstallation(path));
  }
 }
 private static readonly HashSet<string> PrivilegedOwners=new(StringComparer.Ordinal){"S-1-5-18","S-1-5-32-544","S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"};
 public static bool IsProtectedInstallation(string image)
 {
  try
  {
   var full=Path.GetFullPath(image);var program=Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
   if(!full.StartsWith(program+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||!string.Equals(Path.GetFileName(full),"Upracadabra.exe",StringComparison.OrdinalIgnoreCase))return false;
   var directory=new DirectoryInfo(Path.GetDirectoryName(full)!);
   for(var current=directory;current is not null;current=current.Parent)
   {
    if((current.Attributes&FileAttributes.ReparsePoint)!=0)return false;
    if(current.FullName.Length>=program.Length&&!Protected(current.GetAccessControl()))return false;
   }
   foreach(var file in directory.EnumerateFiles())
    if((file.Attributes&FileAttributes.ReparsePoint)!=0||!Protected(file.GetAccessControl()))return false;
   return true;
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException){return false;}
 }
 internal static bool Protected(FileSystemSecurity security)
 {
  if(security.GetOwner(typeof(SecurityIdentifier))is not SecurityIdentifier owner||!PrivilegedOwners.Contains(owner.Value))return false;
  const FileSystemRights writes=FileSystemRights.WriteData|FileSystemRights.AppendData|FileSystemRights.WriteAttributes|FileSystemRights.WriteExtendedAttributes|FileSystemRights.Delete|FileSystemRights.DeleteSubdirectoriesAndFiles|FileSystemRights.ChangePermissions|FileSystemRights.TakeOwnership;
  return !security.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(rule=>rule.AccessControlType==AccessControlType.Allow
   &&(rule.PropagationFlags&PropagationFlags.InheritOnly)==0&&(rule.FileSystemRights&writes)!=0&&!PrivilegedOwners.Contains(rule.IdentityReference.Value));
 }
 [DllImport("kernel32.dll",SetLastError=true)]private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
 [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetProcessTimes(SafeProcessHandle process,out long creation,out long exit,out long kernel,out long user);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool QueryFullProcessImageName(SafeProcessHandle process,uint flags,StringBuilder name,ref int size);
 [DllImport("advapi32.dll",SetLastError=true)]private static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out SafeAccessTokenHandle token);
 [DllImport("advapi32.dll",SetLastError=true)]private static extern bool GetTokenInformation(SafeAccessTokenHandle token,int informationClass,out int value,int size,out int required);
 [DllImport("kernel32.dll",SetLastError=true)]private static extern bool ProcessIdToSessionId(uint pid,out uint session);
}
