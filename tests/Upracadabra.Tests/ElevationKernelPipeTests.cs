using System.IO.Pipes;
using System.Security.Principal;
using Upracadabra.Platform.Windows.AppUpdates.Elevation;
using Xunit;
namespace Upracadabra.Tests;
public sealed class ElevationKernelPipeTests
{
 [Fact(Timeout=10000)]public async Task RestrictedLocalPipeReportsTheActualKernelPeers()
 {using var user=WindowsIdentity.GetCurrent();var id=Guid.NewGuid();using var parent=ElevationLocalPipe.Create(id,user.User!.Value);using var child=new NamedPipeClientStream(".",ElevationLocalPipe.Name(id),PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);await Task.WhenAll(parent.WaitForConnectionAsync(),child.ConnectAsync());Assert.Equal(Environment.ProcessId,ElevationLocalPipe.ClientPid(parent));Assert.Equal(Environment.ProcessId,ElevationLocalPipe.ServerPid(child));}
 [Fact]public async Task OrdinaryTokenCannotEnterThePrivilegedWorkerBeforeArgumentOrNativeProcessing()
 {Assert.False(WindowsProcessIdentity.IsElevated());Assert.Equal(40,await WindowsElevatedBatchHost.RunAsync(["--native-elevated-batch","invalid","0","0"]));}
 [Fact]public void ReadOnlyProcessCaptureAgreesWithKernelStartTimeAndRejectsWritableTestHost()
 {var facts=WindowsProcessIdentity.Capture(Environment.ProcessId);using var process=System.Diagnostics.Process.GetCurrentProcess();Assert.Equal(process.Id,facts.ProcessId);Assert.Equal(process.StartTime.ToUniversalTime().Ticks,facts.CreatedUtcTicks);Assert.False(facts.ProtectedImage);}
 [Fact(Timeout=30000)]public async Task OrdinarySameUserChildCanDuplicateTheFixturesServerHandleWithoutElevation()
 {
  using var user=WindowsIdentity.GetCurrent();using var pipe=ElevationLocalPipe.Create(Guid.NewGuid(),user.User!.Value);
  const string code="""
using System;using System.Runtime.InteropServices;
public static class PipeHandleProbe {
 [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
 [DllImport("kernel32.dll")]static extern IntPtr GetCurrentProcess();
 [DllImport("kernel32.dll",SetLastError=true)]static extern bool DuplicateHandle(IntPtr source,IntPtr handle,IntPtr target,out IntPtr copy,uint access,bool inherit,uint options);
 [DllImport("kernel32.dll")]static extern uint GetFileType(IntPtr handle);
 [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr handle);
 public static int Inspect(int pid,long value){var process=OpenProcess(0x40,false,pid);if(process==IntPtr.Zero)return 1;try{IntPtr copy;if(!DuplicateHandle(process,new IntPtr(value),GetCurrentProcess(),out copy,0,false,2))return 2;try{return GetFileType(copy)==3?0:3;}finally{CloseHandle(copy);}}finally{CloseHandle(process);}}
}
""";
  var script="$ErrorActionPreference='Stop';if(([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){exit 4};Add-Type -TypeDefinition '"+code.Replace("'","''")+"';$taskResult=[PipeHandleProbe]::Inspect("+Environment.ProcessId+","+pipe.SafePipeHandle.DangerousGetHandle().ToInt64()+");Write-Output $taskResult;exit $taskResult";
  var info=new System.Diagnostics.ProcessStartInfo(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"){UseShellExecute=false,CreateNoWindow=true,WindowStyle=System.Diagnostics.ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true};
  info.ArgumentList.Add("-NoProfile");info.ArgumentList.Add("-NonInteractive");info.ArgumentList.Add("-EncodedCommand");info.ArgumentList.Add(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)));
  using var child=System.Diagnostics.Process.Start(info)!;
  try{var output=child.StandardOutput.ReadToEndAsync();var error=child.StandardError.ReadToEndAsync();await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));Assert.True(child.ExitCode==0,"Inert child duplicate probe failed: "+child.ExitCode+" "+await error);Assert.Equal("0",(await output).Trim());}
  finally{if(!child.HasExited){child.Kill();await child.WaitForExitAsync();}}
 }

}
