using System.Runtime.InteropServices;
using System.Text;

namespace Upracadabra.Platform.Windows.AppUpdates;

// Query file use only. Never ask Restart Manager to stop or restart a process.
internal static class PythonUseCheck
{
    internal static bool Idle(string[] files)
    {
        var key = new StringBuilder(33);
        if (files.Length == 0 || RmStartSession(out var session, 0, key) != 0) return false;
        try
        {
            if (RmRegisterResources(session, (uint)files.Length, files, 0, IntPtr.Zero, 0, IntPtr.Zero) != 0) return false;
            uint slots = 0;
            return RmGetList(session, out var needed, ref slots, IntPtr.Zero, out var reboot) == 0
                && needed == 0 && slots == 0 && reboot == 0;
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
