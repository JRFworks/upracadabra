using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Upracadabra.App.Updates;
using Upracadabra.Core.Updates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class InstallerHandoffTests
{
 private sealed class Signal:IInstallerReadySignal{public string Name=>"Local\\JRF.Upracadabra.InstallerReady."+new string('a',32);public bool Ready;public bool IsReady=>Ready;public void Dispose(){}}
 private sealed class Process:IInstallerProcess{public bool Exited;public bool HasExited=>Exited;public void Dispose(){}}
 [Fact]public async Task LoaderStartDoesNotMeanUacWasAccepted()
 {var signal=new Signal();var process=new Process();ProcessStartInfo? seen=null;var launcher=new WindowsInstallerLauncher(()=>signal,info=>{seen=info;return process;},TimeSpan.FromSeconds(2));var task=launcher.LaunchAsync(@"C:\Fixture\Setup.exe",CancellationToken.None);Assert.False(task.IsCompleted);Assert.True(seen!.UseShellExecute);Assert.Empty(seen.Verb);Assert.Contains(signal.Name,seen.Arguments);signal.Ready=true;Assert.Equal(InstallerHandoffResult.Started,await task);}
 [Fact]public async Task LoaderExitWithoutWizardKeepsAppOpen()
 {var launcher=new WindowsInstallerLauncher(()=>new Signal(),_=>new Process{Exited=true},TimeSpan.FromSeconds(1));Assert.Equal(InstallerHandoffResult.Cancelled,await launcher.LaunchAsync(@"C:\Fixture\Setup.exe",CancellationToken.None));}
 [Fact]public async Task ExplicitWindowsConsentDenialKeepsAppOpen()
 {var launcher=new WindowsInstallerLauncher(()=>new Signal(),_=>throw new Win32Exception(1223),TimeSpan.FromSeconds(1));Assert.Equal(InstallerHandoffResult.Cancelled,await launcher.LaunchAsync(@"C:\Fixture\Setup.exe",CancellationToken.None));}
 [Fact]public async Task CancelWaitingDoesNotClaimHandoff()
 {using var cancel=new CancellationTokenSource();var launcher=new WindowsInstallerLauncher(()=>new Signal(),_=>new Process(),TimeSpan.FromSeconds(1));var task=launcher.LaunchAsync(@"C:\Fixture\Setup.exe",cancel.Token);cancel.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>task);}
 [Fact]public async Task NoAcknowledgementTimesOutWithoutSuccess()
 {var launcher=new WindowsInstallerLauncher(()=>new Signal(),_=>new Process(),TimeSpan.FromMilliseconds(20));await Assert.ThrowsAsync<TimeoutException>(()=>launcher.LaunchAsync(@"C:\Fixture\Setup.exe",CancellationToken.None));}
 [Fact]public async Task AcceptedHandoffWinsCancellationDuringPendingWait()
 {var signal=new Signal();using var cancel=new CancellationTokenSource();var launcher=new WindowsInstallerLauncher(()=>signal,_=>new Process(),TimeSpan.FromSeconds(1));var task=launcher.LaunchAsync(@"C:\Fixture\Setup.exe",cancel.Token);signal.Ready=true;cancel.Cancel();Assert.Equal(InstallerHandoffResult.Started,await task);}
 [Fact]public void NativeReadinessSignalCanBeOpenedAndSetWithoutExecutingAnything()
 {using var signal=new WindowsInstallerReadySignal();Assert.False(signal.IsReady);var handle=OpenEventW(2,false,signal.Name);Assert.NotEqual(IntPtr.Zero,handle);try{Assert.True(SetEvent(handle));Assert.True(signal.IsReady);}finally{CloseHandle(handle);}}
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern IntPtr OpenEventW(uint access,bool inherit,string name);
 [DllImport("kernel32.dll",SetLastError=true)]private static extern bool SetEvent(IntPtr handle);
 [DllImport("kernel32.dll")]private static extern bool CloseHandle(IntPtr handle);
}
