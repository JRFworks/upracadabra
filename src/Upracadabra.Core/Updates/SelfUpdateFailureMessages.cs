using System.IO;

namespace Upracadabra.Core.Updates;

public static class SelfUpdateFailureMessages
{
    public static string Explain(Exception error) => error switch
    {
        InvalidDataException unavailable when unavailable.Message.Contains("no readable current release",StringComparison.OrdinalIgnoreCase) => "Upracadabra release unavailable. Other apps can still be updated.",
        OperationCanceledException => "Installer preparation cancelled or timed out. Upracadabra remains open. Close any installer wizard before retrying.",
        TimeoutException => error.Message,
        IOException io when (io.HResult & 0xffff) is 112 or 39 => "Not enough disk space to prepare the Upracadabra update. Free space on this drive and try again.",
        UnauthorizedAccessException => "Upracadabra could not write its update files. Close another instance and check access to its local app folder, then try again.",
        InvalidOperationException or InvalidDataException or DirectoryNotFoundException => error.Message,
        _ => $"The update could not finish (0x{error.HResult:X8}). Check your connection and try again. If Windows blocks the installer, leave the policy unchanged and inspect the block; no alternate execution route is attempted."
    };
}
