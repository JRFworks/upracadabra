using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace Upracadabra.Platform.Windows.AppUpdates;
// An owned job contains the full installer SFX and all inherited children. No kill-on-close flag.
internal static class OwnedVendorInstaller
{
    internal static async Task<uint> RunAsync(string executable,string arguments,string directory,Action started,Action<SafeFileHandle> observe)
    {
        using var job=CreateJobObject(IntPtr.Zero,null);if(job.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
        IntPtr size=IntPtr.Zero;InitializeProcThreadAttributeList(IntPtr.Zero,1,0,ref size);
        var list=Marshal.AllocHGlobal(size);var jobs=Marshal.AllocHGlobal(IntPtr.Size);var initialized=false;
        try
        {
            if(!InitializeProcThreadAttributeList(list,1,0,ref size))throw new Win32Exception(Marshal.GetLastWin32Error());
            initialized=true;
            Marshal.WriteIntPtr(jobs,job.DangerousGetHandle());
            if(!UpdateProcThreadAttribute(list,0,(IntPtr)0x0002000D,jobs,(IntPtr)IntPtr.Size,IntPtr.Zero,IntPtr.Zero))throw new Win32Exception(Marshal.GetLastWin32Error());
            var startup=new StartupEx{Startup=new(){Size=(uint)Marshal.SizeOf<StartupEx>()},Attributes=list};
            var command=new StringBuilder("\""+executable+"\" "+arguments);
            if(!CreateProcess(executable,command,IntPtr.Zero,IntPtr.Zero,false,0x00080000,IntPtr.Zero,directory,ref startup,out var process))throw new Win32Exception(Marshal.GetLastWin32Error());
            using var processHandle=new SafeProcessHandle(process.Process,true);using var thread=new SafeWaitHandle(process.Thread,true);
            try{started();}catch(Exception){/* Progress observers cannot abandon an owned installer. */}
            // Cancellation/disconnect after CreateProcess never abandons or force-kills the installer tree.
            return await DrainAsync(()=>observe(job),()=>
            {
                if(!QueryInformationJobObject(job,1,out var accounting,(uint)Marshal.SizeOf<Accounting>(),IntPtr.Zero))throw new Win32Exception(Marshal.GetLastWin32Error());
                return accounting.ActiveProcesses;
            },()=>
            {
                if(!GetExitCodeProcess(processHandle,out var code)||code==259)throw new IOException("Owned installer completion is uncertain.");
                return code;
            },()=>Task.Delay(150,CancellationToken.None));
        }
        finally{if(initialized)DeleteProcThreadAttributeList(list);Marshal.FreeHGlobal(list);Marshal.FreeHGlobal(jobs);}
    }
    // Production drain loop, with only OS observations/wait injectable for inert boundary regression.
    internal static async Task<uint> DrainAsync(Action observe,Func<uint> activeProcesses,Func<uint> exitCode,Func<Task> wait)
    {
        while(true){observe();if(activeProcesses()==0)break;await wait();}
        return exitCode();
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct Startup{public uint Size;public IntPtr Reserved,Desktop,Title;public uint X,Y,XSize,YSize,XChars,YChars,Fill,Flags;public ushort Show,Reserved2;public IntPtr ReservedPointer,Input,Output,Error;}
    [StructLayout(LayoutKind.Sequential)]private struct StartupEx{public Startup Startup;public IntPtr Attributes;}
    [StructLayout(LayoutKind.Sequential)]private struct ProcessInfo{public IntPtr Process,Thread;public uint ProcessId,ThreadId;}
    [StructLayout(LayoutKind.Sequential)]private struct Accounting{public long User,Kernel,PeriodUser,PeriodKernel;public uint Faults,TotalProcesses,ActiveProcesses,TerminatedProcesses;}
    [DllImport("kernel32.dll",EntryPoint="CreateJobObjectW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern SafeFileHandle CreateJobObject(IntPtr security,string? name);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool InitializeProcThreadAttributeList(IntPtr list,int count,uint flags,ref IntPtr size);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool UpdateProcThreadAttribute(IntPtr list,uint flags,IntPtr attribute,IntPtr value,IntPtr size,IntPtr previous,IntPtr returned);
    [DllImport("kernel32.dll")]private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll",EntryPoint="CreateProcessW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool CreateProcess(string app,StringBuilder command,IntPtr processSecurity,IntPtr threadSecurity,bool inherit,uint flags,IntPtr environment,string directory,ref StartupEx startup,out ProcessInfo process);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool QueryInformationJobObject(SafeFileHandle job,int kind,out Accounting info,uint length,IntPtr returned);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);
}
