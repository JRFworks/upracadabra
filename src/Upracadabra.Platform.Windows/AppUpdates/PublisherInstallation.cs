#if !STORE_PACKAGE
using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Upracadabra.Core.Providers;
using static Upracadabra.Core.Providers.WindowsPublisherReleases;

namespace Upracadabra.Platform.Windows.AppUpdates;

// A catalog or registry entry cannot choose a command, executable, install
// path or switch. Custom layouts keep their publisher guide.
internal static class PublisherInstallation
{
    private static string Programs(bool x86 = false)
    {
        var path = Environment.GetFolderPath(x86 ? Environment.SpecialFolder.ProgramFilesX86 : Environment.SpecialFolder.ProgramFiles);
        if (!Path.IsPathFullyQualified(path) || path[1] != ':' || new DriveInfo(path[..3]).DriveType != DriveType.Fixed)
            throw new IOException("Program Files is not on a local fixed drive.");
        return path;
    }

    internal static bool CanUse(ProviderBinding binding)
    {
        try
        {
            if (binding is not { InstalledVersion: { } installed, ProductCode: { } key, Scope: "machine",
                ProviderId: Id, IndependentIdentity: true, ComparisonSupported: true, ReleaseChannel: "stable" }
                || RuntimeInformation.OSArchitecture != Architecture.X64 || RuntimeInformation.ProcessArchitecture != Architecture.X64)
                return false;
            using var identity = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return false;
            return binding.PackageId switch
            {
                BuildTools => WithVisualStudio(key, installed, _ => true),
                NvidiaApp => NvidiaMatches(key, installed),
                _ => false
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception
            or System.Security.Cryptography.CryptographicException or InvalidOperationException or System.Security.SecurityException
            or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool WithVisualStudio(string key, string installed, Func<ProcessStartInfo, bool> use)
    {
        var root = Path.Combine(Programs(x86: true), "Microsoft Visual Studio");
        var folder = Path.Combine(root, "18", "BuildTools");
        using var product = JournalFileAccess.AcquireRoot(Path.Combine(folder, "MSBuild", "Current", "Bin"), false);
        using var engine = JournalFileAccess.AcquireRoot(Path.Combine(root, "Installer"), false);
        using var file = JournalFileAccess.OpenVendorFile(engine, "setup.exe");
        var installer = Path.Combine(engine.Path, "setup.exe");
        if (!File.Exists(Path.Combine(product.Path, "MSBuild.exe"))
            || !MozillaAuthenticode.VerifyPublisher(installer, "Microsoft Corporation")
            || FileVersionInfo.GetVersionInfo(installer) is not
                { OriginalFilename: "setup.exe", ProductName: "Visual Studio", FileDescription: "Visual Studio Installer" }
            || !BuildToolsChannel.TryRead(key, installed, out var location)
            || !string.Equals(folder, location, StringComparison.OrdinalIgnoreCase)) return false;
        return use(VisualStudioCommand(installer, folder));
    }

    // Microsoft requires setup.exe to start outside the Installer directory.
    // Leave channel, workloads, elevation, prompts and restart to Setup.
    internal static ProcessStartInfo VisualStudioCommand(string installer, string folder) =>
        new(installer)
        {
            UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory,
            ArgumentList = { "update", "--installPath", folder }
        };

    // The setup process can hand work to another process and exit early.
    // Confirm the original registration and the installed product independently.
    internal static string? ReadVersion(ProviderBinding reviewed)
    {
        if (reviewed.ProductCode is not { } key || key.Contains('\\') || key.Contains('/')) return null;
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
            reviewed.PackageId == BuildTools ? RegistryView.Registry32 : RegistryView.Registry64);
        using var entry = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + key);
        if (entry?.GetValue("DisplayVersion", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string current ||
            NumericReleaseVersion.Compare(current, reviewed.InstalledVersion) != Core.Catalog.VersionRelation.Greater) return null;
        return reviewed.PackageId switch
        {
            BuildTools when WithVisualStudio(key, current, _ => true) => current,
            NvidiaApp when NvidiaMatches(key, current) => current,
            _ => null
        };
    }

    internal static bool NvidiaMatches(string key, string installed)
    {
        const string suffix = "_Display.NvApp";
        if (key.Length != 38 + suffix.Length || !key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParseExact(key[..38], "B", out var product) || product == Guid.Empty
            || !NumericReleaseVersion.TryParse(installed, false, out var parts) || parts is not [11, _, _, > 0]) return false;
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var root = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        if (root is null || root.GetSubKeyNames().Where(k => k.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).ToArray()
            is not [var only] || !key.Equals(only, StringComparison.OrdinalIgnoreCase)) return false;
        using var entry = root.OpenSubKey(key);
        string? Text(string name) => entry?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if (Text("Publisher") != "NVIDIA Corporation" || Text("DisplayName") != "NVIDIA App " + installed ||
            Text("DisplayVersion") != installed) return false;

        using var folder = JournalFileAccess.AcquireRoot(Path.Combine(Programs(), "NVIDIA Corporation", "NVIDIA app", "CEF"), false);
        using var file = JournalFileAccess.OpenVendorFile(folder, "NVIDIA app.exe");
        var path = Path.Combine(folder.Path, "NVIDIA app.exe");
        return MozillaAuthenticode.VerifyPublisher(path, "NVIDIA Corporation")
            && FileVersionInfo.GetVersionInfo(path) is { OriginalFilename: "NVIDIA App.exe", FileDescription: "NVIDIA App",
                CompanyName: "NVIDIA Corporation", ProductName: "NVIDIA App", ProductVersion: { } version } && version == installed;
    }
}
#endif
