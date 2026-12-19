using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Upracadabra.Core.Updates;
namespace Upracadabra.App.Updates;

public interface IInstallerReadySignal:IDisposable
{
 string Name {get;}
 bool IsReady {get;}
}
public interface IInstallerProcess:IDisposable
{
 bool HasExited {get;}
}
public sealed class WindowsInstallerLauncher:IInstallerLauncher
{
 private readonly Func<IInstallerReadySignal> createSignal;
 private readonly Func<ProcessStartInfo,IInstallerProcess> start;
 private readonly TimeSpan timeout;
 public WindowsInstallerLauncher():this(()=>new WindowsInstallerReadySignal(),info=>new NativeInstallerProcess(info),TimeSpan.FromMinutes(2)){}
 public WindowsInstallerLauncher(Func<IInstallerReadySignal> createSignal,Func<ProcessStartInfo,IInstallerProcess> start,TimeSpan timeout)
 {this.createSignal=createSignal;this.start=start;this.timeout=timeout;}
 public async Task<InstallerHandoffResult> LaunchAsync(string path,CancellationToken ct)
 {
  ct.ThrowIfCancellationRequested();
  using var signal=createSignal();
  try
  {
   using var process=start(new ProcessStartInfo(path){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(path)!,Arguments="/UPRACADABRAHANDOFF="+signal.Name});
   var watch=Stopwatch.StartNew();
   while(true)
   {
    if(signal.IsReady)return InstallerHandoffResult.Started;
    ct.ThrowIfCancellationRequested();
    if(process.HasExited)return InstallerHandoffResult.Cancelled;
    if(watch.Elapsed>=timeout)throw new TimeoutException("The installer wizard did not acknowledge handoff. Upracadabra remains open; close any installer window before retrying.");
    await Task.Delay(50,ct);
   }
  }
  catch(OperationCanceledException)when(signal.IsReady){return InstallerHandoffResult.Started;}
  catch(Win32Exception error)when(error.NativeErrorCode==1223){return InstallerHandoffResult.Cancelled;}
  catch(Win32Exception error){throw new InvalidOperationException($"Windows refused installer launch (0x{error.HResult:X8}). No alternate route was attempted.",error);}
 }
 private sealed class NativeInstallerProcess:IInstallerProcess
 {
  private readonly Process process;
  public NativeInstallerProcess(ProcessStartInfo info){process=Process.Start(info)??throw new InvalidOperationException("Windows did not start the installer.");}
  public bool HasExited=>process.HasExited;
  public void Dispose()=>process.Dispose();
 }
}
public sealed class WindowsInstallerReadySignal:IInstallerReadySignal
{
 private readonly SafeWaitHandle handle;
 public string Name {get;}="Local\\JRF.Upracadabra.InstallerReady."+Guid.NewGuid().ToString("N");
 public WindowsInstallerReadySignal()
 {
  var sid=WindowsIdentity.GetCurrent().User?.Value??throw new InvalidOperationException("The initiating Windows account could not be resolved.");
  var descriptor=IntPtr.Zero;
  try
  {
   if(!ConvertStringSecurityDescriptorToSecurityDescriptorW("D:P(A;;0x100002;;;"+sid+")(A;;0x2;;;BA)(A;;0x2;;;SY)",1,out descriptor,out _))throw new Win32Exception(Marshal.GetLastWin32Error());
   var attributes=new SecurityAttributes{Length=Marshal.SizeOf<SecurityAttributes>(),Descriptor=descriptor};
   handle=CreateEventW(ref attributes,true,false,Name);
   if(handle.IsInvalid||Marshal.GetLastWin32Error()==183){handle.Dispose();throw new InvalidOperationException("A private installer readiness signal could not be created.");}
  }
  finally{if(descriptor!=IntPtr.Zero)LocalFree(descriptor);}
 }
 public bool IsReady=>WaitForSingleObject(handle,0) switch{0=>true,258=>false,_=>throw new Win32Exception(Marshal.GetLastWin32Error())};
 public void Dispose()=>handle.Dispose();
 [StructLayout(LayoutKind.Sequential)]private struct SecurityAttributes{public int Length;public IntPtr Descriptor;public int Inherit;}
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text,uint revision,out IntPtr descriptor,out uint size);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern SafeWaitHandle CreateEventW(ref SecurityAttributes attributes,bool manualReset,bool initialState,string name);
 [DllImport("kernel32.dll",SetLastError=true)]private static extern uint WaitForSingleObject(SafeWaitHandle handle,uint milliseconds);
 [DllImport("kernel32.dll")]private static extern IntPtr LocalFree(IntPtr memory);
}
