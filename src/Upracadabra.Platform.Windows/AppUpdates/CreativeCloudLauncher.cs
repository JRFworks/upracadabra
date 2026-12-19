using System.Diagnostics;

namespace Upracadabra.Platform.Windows.AppUpdates;

public static class CreativeCloudLauncher
{
    public static bool TryOpen() => WithVerifiedClient(path =>
    {
        using var process = Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)!
        });
        return process is not null;
    });

    internal static bool WithVerifiedClient(Func<string, bool> action)
    {
        try
        {
            // A publisher page, inventory result or registry value can never choose a program or arguments.
            var path = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!Path.IsPathFullyQualified(path)) return false;
            foreach (var part in new[] { "Adobe", "Adobe Creative Cloud", "ACC", "Creative Cloud.exe" })
            {
                path = Path.Combine(path, part);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            }
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!MozillaAuthenticode.VerifyPublisher(path, "Adobe Inc.") ||
                FileVersionInfo.GetVersionInfo(path) is not
                { ProductName: "Creative Cloud Desktop", CompanyName: "Adobe Inc.", FileDescription: "Creative Cloud" })
                return false;
            return action(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or System.Security.Cryptography.CryptographicException or InvalidOperationException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
