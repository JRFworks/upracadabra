using System.Runtime.InteropServices;
using System.Text;

namespace Upracadabra.Platform.Windows.AppUpdates;

// Query file use only. Never ask Restart Manager to stop or restart a process.
internal static class PythonUseCheck
{
    internal static bool Idle(string[] files)
    {
        // Only a positive report of users justifies telling someone to close
        // their apps. A failed query must still block the installer.
        static InvalidOperationException Unavailable() => new("Couldn’t check Python file usage.");
        var key = new StringBuilder(33);
        if (files.Length == 0 || RmStartSession(out var session, 0, key) != 0) throw Unavailable();
        try
        {
            if (RmRegisterResources(session, (uint)files.Length, files, 0, IntPtr.Zero, 0, IntPtr.Zero) != 0) throw Unavailable();
            uint slots = 0;
            const uint MoreData = 234;
            uint result = RmGetList(session, out var needed, ref slots, IntPtr.Zero, out var reboot);
            if (result == MoreData && needed > 0) return false;
            if (result != 0 || needed != 0 || slots != 0 || reboot != 0) throw Unavailable();
            return true;
        }
        finally { RmEndSession(session); }
    }

    [DllImport("rstrtmgr.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint RmStartSession(out uint session, uint flags, StringBuilder key);
    [DllImport("rstrtmgr.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint RmRegisterResources(uint session, uint count, [In] string[] files,
        uint applications, IntPtr processes, uint services, IntPtr names);
    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern uint RmGetList(uint session, out uint needed, ref uint slots, IntPtr processes, out uint rebootReasons);
    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern uint RmEndSession(uint session);
}
