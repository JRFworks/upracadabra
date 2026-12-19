using Upracadabra.Core.AppUpdates;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace Upracadabra.Platform.Windows.AppUpdates;
internal sealed record FirefoxProcessObservation(string? ImagePath,bool? OwnedByInstaller,string? CommandLine=null);
internal interface IFirefoxProcessQueries
{
    string? Image(SafeProcessHandle process);
    bool? Owned(SafeProcessHandle process,SafeFileHandle job);
    string? Command(SafeProcessHandle process);
}
internal static class FirefoxProcessGuard
{
    // Before launch and after drain there is no exemption for any same-root Firefox process.
    internal static void RequireClosed(string root)=>RequireClosed(root,ObserveProcesses(null),false);
    internal static void RequireNoExternalBrowser(FirefoxInstallationProof reviewedInstallation,SafeFileHandle installerJob)
    {
        if(installerJob.IsInvalid||installerJob.IsClosed)throw new InvalidOperationException("Installer process ownership is unavailable.");
        RequireClosed(reviewedInstallation.Root,ObserveProcesses(installerJob),true,reviewedInstallation);
    }
    internal static void RequireClosed(string root,IEnumerable<FirefoxProcessObservation> processes,bool allowInstallerOwned,FirefoxInstallationProof? reviewedInstallation=null)
    {
        foreach(var process in processes)
        {
            if(process.ImagePath is null)throw new InvalidOperationException("Firefox process ownership could not be checked.");
            if(Path.GetDirectoryName(process.ImagePath)?.Equals(root,StringComparison.OrdinalIgnoreCase)==true
                &&(!allowInstallerOwned||process.OwnedByInstaller!=true||!ExpectedInstallTask(root,process,reviewedInstallation)))
                throw new InvalidOperationException("Close Firefox before updating this installation.");
        }
    }
    private static bool ExpectedInstallTask(string root,FirefoxProcessObservation process,FirefoxInstallationProof? reviewedInstallation)
    {
        var image=Path.Combine(root,"firefox.exe");
        if(process.ImagePath?.Equals(image,StringComparison.OrdinalIgnoreCase)!=true||process.CommandLine is not {} command)return false;
        // NSIS always quotes this executable, even if the installed path contains no whitespace.
        if(ExactInvocation(command,"\""+image+"\""," --backgroundtask install"))return true;
        if(reviewedInstallation is not {RegisterDefaultAgent:1,IsBounded:true}
            ||!reviewedInstallation.Root.Equals(root,StringComparison.OrdinalIgnoreCase))return false;
        // The proxy's MakeCommandLine quotes only arguments containing space/tab. All remaining
        // argv are fixed ASCII tokens and the exact already-reviewed, no-space hex installation ID.
        var proxyImage=image.IndexOfAny([' ','\t'])>=0?"\""+image+"\"":image;
        return ExactInvocation(command,proxyImage," --backgroundtask defaultagent register-task "+reviewedInstallation.AgentId);
    }
    private static bool ExactInvocation(string command,string encodedImage,string exactArguments)
        =>command.Length==encodedImage.Length+exactArguments.Length&&command.StartsWith(encodedImage,StringComparison.OrdinalIgnoreCase)
            &&command[encodedImage.Length..]==exactArguments;
    private static IEnumerable<FirefoxProcessObservation> ObserveProcesses(SafeFileHandle? installerJob)
    {
        foreach(var process in Process.GetProcessesByName("firefox"))using(process)
        {
            // Image, exact job membership and purpose all come through this one retained process handle.
            using var handle=OpenProcess(0x1000,false,(uint)process.Id);
            yield return ObserveProcess(handle,installerJob);
        }
    }
    internal static FirefoxProcessObservation ObserveProcess(SafeProcessHandle process,SafeFileHandle? installerJob,IFirefoxProcessQueries? queries=null)
    {
        if(process.IsInvalid||process.IsClosed)return new(null,null);
        queries??=NativeQueries.Instance;var image=queries.Image(process);if(image is null)return new(null,null);
        bool? owned=false;
        if(installerJob is not null)owned=!installerJob.IsInvalid&&!installerJob.IsClosed?queries.Owned(process,installerJob):null;
        // Never copy arbitrary arguments from external or ownership-unknown processes, and never log copied text.
        return new(image,owned,owned==true?queries.Command(process):null);
    }
    private sealed class NativeQueries:IFirefoxProcessQueries
    {
        internal static readonly NativeQueries Instance=new();
        public string? Image(SafeProcessHandle process)
        {var path=new StringBuilder(32768);var size=(uint)path.Capacity;return QueryFullProcessImageName(process,0,path,ref size)?path.ToString():null;}
        public bool? Owned(SafeProcessHandle process,SafeFileHandle job)=>IsProcessInJob(process,job,out var owned)?owned:null;
        public string? Command(SafeProcessHandle process)
        {
            // ProcessCommandLineInformation copies a UNICODE_STRING into our bounded buffer.
            // Unsupported Windows/API/layout or transient process exit means unknown purpose, never an exemption.
            const int capacity=8192;var buffer=Marshal.AllocHGlobal(capacity);
            try
            {
                if(NtQueryInformationProcess(process,60,buffer,capacity,out var returned)!=0||returned<Marshal.SizeOf<UnicodeString>()||returned>capacity)return null;
                var value=Marshal.PtrToStructure<UnicodeString>(buffer);var start=buffer.ToInt64();var pointer=value.Buffer.ToInt64();
                if(value.Length==0||value.Length>4096||value.Length%2!=0||value.MaximumLength<value.Length
                    ||pointer<start+Marshal.SizeOf<UnicodeString>()||pointer>start+returned-value.Length)return null;
                var command=Marshal.PtrToStringUni(value.Buffer,value.Length/2);
                return command?.Contains('\0')==false?command:null;
            }
            catch(EntryPointNotFoundException){return null;}
            finally{Marshal.FreeHGlobal(buffer);}
        }
    }
    [StructLayout(LayoutKind.Sequential)]private struct UnicodeString{internal ushort Length,MaximumLength;internal IntPtr Buffer;}
    [DllImport("kernel32.dll",SetLastError=true)]private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint processId);
    [DllImport("kernel32.dll",EntryPoint="QueryFullProcessImageNameW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool QueryFullProcessImageName(SafeProcessHandle process,uint flags,StringBuilder path,ref uint size);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool IsProcessInJob(SafeProcessHandle process,SafeFileHandle job,[MarshalAs(UnmanagedType.Bool)]out bool result);
    [DllImport("ntdll.dll")]private static extern int NtQueryInformationProcess(SafeProcessHandle process,int kind,IntPtr information,int size,out int returned);
}
internal sealed class FirefoxInstallMonitor
{
    private bool race;
    internal void Observe(Action inspect){try{inspect();}catch(Exception){race=true;}}
    internal bool CanVerifySuccess(uint code,Func<bool> verifyExactSuccessor)=>!race&&code==0&&verifyExactSuccessor();
}
