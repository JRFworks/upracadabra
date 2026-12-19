using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace Upracadabra.Platform.Windows.AppUpdates.Elevation;
internal static class ElevationLocalPipe
{
 internal static string Name(Guid id)=>"JRF.Upracadabra.Batch."+id.ToString("N");
 internal static NamedPipeServerStream Create(Guid id,string originalSid)
 {
  if(!ConvertStringSecurityDescriptorToSecurityDescriptor($"D:P(A;;GA;;;{originalSid})(A;;GA;;;SY)",1,out var descriptor,out _))throw new Win32Exception(Marshal.GetLastWin32Error());
  try
  {
   var attributes=new SecurityAttributes{Length=Marshal.SizeOf<SecurityAttributes>(),Descriptor=descriptor,Inherit=false};
   // First instance, overlapped I/O, local clients only. No inherited or broad pipe ACL.
   var handle=CreateNamedPipe(@"\\.\pipe\"+Name(id),0x40080003,8,1,65536,65536,10000,ref attributes);
   if(handle.IsInvalid){handle.Dispose();throw new Win32Exception(Marshal.GetLastWin32Error());}
   return new NamedPipeServerStream(PipeDirection.InOut,true,false,handle);
  }
  finally{LocalFree(descriptor);}
 }
 internal static int ClientPid(NamedPipeServerStream pipe){if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var id))throw new Win32Exception(Marshal.GetLastWin32Error());return checked((int)id);}
 internal static int ServerPid(NamedPipeClientStream pipe){if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var id))throw new Win32Exception(Marshal.GetLastWin32Error());return checked((int)id);}
 [StructLayout(LayoutKind.Sequential)]private struct SecurityAttributes{public int Length;public IntPtr Descriptor;[MarshalAs(UnmanagedType.Bool)]public bool Inherit;}
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text,uint revision,out IntPtr descriptor,out uint size);
 [DllImport("kernel32.dll")]private static extern IntPtr LocalFree(IntPtr memory);
 [DllImport("kernel32.dll",EntryPoint="CreateNamedPipeW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern SafePipeHandle CreateNamedPipe(string name,uint open,uint mode,uint instances,uint output,uint input,uint timeout,ref SecurityAttributes attributes);
 [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint pid);
 [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint pid);
}
