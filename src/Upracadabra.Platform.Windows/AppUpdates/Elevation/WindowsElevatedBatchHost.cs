using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Upracadabra.Core.AppUpdates;
namespace Upracadabra.Platform.Windows.AppUpdates.Elevation;
public static class WindowsElevatedBatchHost
{
 public static async Task<int> RunAsync(string[] args)
 {
  // Reject before WPF initialization, application data access, WinGet activation or any mutation.
  var dependency=args.Length>0&&args[0]=="--native-dependency-worker";
#if STORE_PACKAGE
  if (!dependency || WindowsProcessIdentity.IsElevated()) return 40;
  if(args.Length!=5 || !Guid.TryParseExact(args[1],"N",out var pipeId) || pipeId==Guid.Empty
#else
  if(dependency?WindowsProcessIdentity.IsElevated():!WindowsProcessIdentity.IsElevated())return 40;
  if(args.Length!=5||args[0]!=(dependency?"--native-dependency-worker":"--native-elevated-batch")||!Guid.TryParseExact(args[1],"N",out var pipeId)||pipeId==Guid.Empty
#endif
   ||!int.TryParse(args[2],NumberStyles.None,CultureInfo.InvariantCulture,out var parentPid)||parentPid<=0
   ||!long.TryParse(args[3],NumberStyles.None,CultureInfo.InvariantCulture,out var created)||created<=0||!ElevationBatchSeal.IsValid(args[4]))return 42;
  try
  {
   var worker=WindowsProcessIdentity.Capture(Environment.ProcessId);var parent=WindowsProcessIdentity.Capture(parentPid);
   try{if(dependency)ElevationPeerPolicy.RequireDependencyParent(parent,parentPid,created,worker);else ElevationPeerPolicy.RequireParent(parent,parentPid,created,worker);}
   catch(ElevationIdentityException){return parent.UserSid!=worker.UserSid?41:42;}
   if(!SetDefaultDllDirectories(0x00000800|0x00000200))return 43; // System32 and protected application directory.
   using var pipe=new NamedPipeClientStream(".",ElevationLocalPipe.Name(pipeId),PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
   using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));await pipe.ConnectAsync(deadline.Token);
   if(ElevationLocalPipe.ServerPid(pipe)!=parentPid)return 42;
   if(dependency)ElevationPeerPolicy.RequireDependencyParent(WindowsProcessIdentity.Capture(parentPid),parentPid,created,worker);else ElevationPeerPolicy.RequireParent(WindowsProcessIdentity.Capture(parentPid),parentPid,created,worker);
   // Keep the product's installer-presence mutex alive if the GUI disconnects while native work drains.
   using var presence=new Mutex(false,@"Local\JRF.Upracadabra.Instance");
   await using var parentLifetime=WindowsParentLifetime.Open(parentPid,created);
   var backend=new WinGetAppUpdateBackend();
#if STORE_PACKAGE
   await new ElevationWorkerSession(backend.ApplyFromDependencyWorkerAsync,args[4]).RunAsync(pipe,parentLifetime.Token);
#else
   var vendor=new FirefoxVendorBackend(new WindowsFirefoxVendorEnvironment(),new FirefoxVendorMetadata());
   await new ElevationWorkerSession((review,progress,ct)=>dependency?backend.ApplyFromDependencyWorkerAsync(review,progress,ct):review.SelectionMode switch
   {
       NativeSelectionMode.NativeInstalledAwareV1 => backend.ApplyFromAuthorizedHelperAsync(review,progress,ct),
       NativeSelectionMode.FirefoxVendorReleaseV1 => vendor.ApplyAuthorizedAsync(review,progress,ct),
       _ => throw new InvalidOperationException("Unregistered elevated selection mode.")
   },args[4]).RunAsync(pipe,parentLifetime.Token);
#endif
   return 0;
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException){return 43;}
 }
 [DllImport("kernel32.dll",SetLastError=true)]private static extern bool SetDefaultDllDirectories(uint flags);
}
