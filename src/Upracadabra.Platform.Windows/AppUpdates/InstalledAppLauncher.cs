using Microsoft.Win32;
using System.Diagnostics;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;

namespace Upracadabra.Platform.Windows.AppUpdates;

public enum UpdateClient { Firefox, Resolve, Edge, Chrome, GHub }

// This action opens a known application without arguments. Neither the
// catalog nor a registry command, icon or install path can name the executable.
public static class InstalledAppLauncher
{
    private sealed record Client(string Directory, string File, string Signer, string Product,
        string? Company = null, string? Original = null, bool X86Directory = false);

    private static readonly Dictionary<UpdateClient, Client> Clients = new()
    {
        [UpdateClient.Firefox] = new("Mozilla Firefox", "firefox.exe", "Mozilla Corporation", "Firefox"),
        [UpdateClient.Resolve] = new(@"Blackmagic Design\DaVinci Resolve", "Resolve.exe",
            "Blackmagic Design Pty Ltd", "DaVinci Resolve", "Blackmagic Design Pty. Ltd."),
        [UpdateClient.Edge] = new(@"Microsoft\Edge\Application", "msedge.exe", "Microsoft Corporation",
            "Microsoft Edge", X86Directory: true),
        [UpdateClient.Chrome] = new(@"Google\Chrome\Application", "chrome.exe", "Google LLC", "Google Chrome"),
        [UpdateClient.GHub] = new("LGHUB", "lghub.exe", "Logitech Inc", "LGHUB", "Logitech, Inc.", "lghub")
    };

    public static UpdateClient? Identify(InstalledApp app)
    {
        if (app.Scope != "machine" || app.PackageFamilyName is not null || app.InstanceCorrelation is not null ||
            app.Architecture is not (null or "x64") || app.IdentityEvidenceIncomplete || app.ConflictingVersions ||
            app.Channel is not (null or "") || app.ObservedChannels.Any(x => x != "") ||
            app.ObservedVersions.Any(x => x != app.InstalledVersion) ||
            app.IdentityEvidence.Count is < 1 or > 2 ||
            app.IdentityEvidence.Where(x => x.Kind == "registry").ToArray() is not [{ View: "32" or "64" } registration] ||
            !registration.Key.Equals(app.ProductCode, StringComparison.OrdinalIgnoreCase)) return null;

        var arp = $@"ARP\Machine\{(registration.View == "64" ? "X64" : "X86")}\{registration.Key}";
        if (app.IdentityEvidence.Any(x => x.Name != app.Name || x.Scope != app.Scope ||
                x.Publisher != app.Publisher || x.Version != app.InstalledVersion ||
                x.Kind != "registry" && (x.Kind != "winget-arp" || !arp.Equals(x.Key, StringComparison.OrdinalIgnoreCase))) ||
            (app.IdentityEvidence.Count == 1 ? app.CatalogPackageId is not null :
                !arp.Equals(app.CatalogPackageId, StringComparison.OrdinalIgnoreCase))) return null;

        if (FirefoxReleaseEvidence.Registration(app) is not null) return UpdateClient.Firefox;
        var guid = Guid.TryParseExact(registration.Key, "B", out var id) && id != Guid.Empty;
        var parts = NumericReleaseVersion.TryParse(app.InstalledVersion, false, out var numbers) ? numbers : [];
        return (app.Name, app.Publisher, app.InstallerType, registration.View) switch
        {
            ("Mozilla Firefox (x64 en-US)", "Mozilla", "exe", "64") when parts.Length is 2 or 3 &&
                registration.Key == $"Mozilla Firefox {app.InstalledVersion} (x64 en-US)" => UpdateClient.Firefox,
            ("DaVinci Resolve" or "DaVinci Resolve Studio", "Blackmagic Design", "msi", "64") when guid &&
                WindowsPublisherReleases.ResolveBuild(app.InstalledVersion) is { Major: >= 19 } => UpdateClient.Resolve,
            ("Microsoft Edge", "Microsoft Corporation", "exe", "32") when registration.Key == app.Name &&
                parts.Length == 4 => UpdateClient.Edge,
            ("Google Chrome", "Google LLC", "exe", "32") when registration.Key == app.Name &&
                parts.Length == 4 => UpdateClient.Chrome,
            ("Logitech G HUB", "Logitech", "exe", "64") when guid &&
                parts is [>= 2020 and <= 2099, _, > 0] => UpdateClient.GHub,
            _ => null
        };
    }

    public static bool CanOpen(InstalledApp app) => WithVerifiedClient(app, _ => true);

    public static bool TryOpen(InstalledApp app, Func<bool> stillCurrent) => WithVerifiedClient(app, start =>
    {
        if (!stillCurrent()) return false;
        using var process = Process.Start(start);
        return process is not null;
    });

    // Verify again on click. Hold the verified file and its directory chain
    // through process creation so they cannot be replaced between checks.
    internal static bool WithVerifiedClient(InstalledApp app, Func<ProcessStartInfo, bool> use)
    {
        if (Identify(app) is not { } id) return false;
        try
        {
            if (Elevation.WindowsProcessIdentity.IsElevated()) return false;
            var client = Clients[id];
            var root = Environment.GetFolderPath(client.X86Directory
                ? Environment.SpecialFolder.ProgramFilesX86 : Environment.SpecialFolder.ProgramFiles);
            if (!Path.IsPathFullyQualified(root)) return false;
            using var directory = JournalFileAccess.AcquireRoot(Path.Combine(root, client.Directory), false);
            using var file = JournalFileAccess.OpenVendorFile(directory, client.File);
            var path = Path.Combine(directory.Path, client.File);
            if (!MatchesRegistration(app, id, directory.Path, path) ||
                !MozillaAuthenticode.VerifyPublisher(path, client.Signer)) return false;
            var info = FileVersionInfo.GetVersionInfo(path);
            if (info.ProductName != client.Product || info.FileDescription != client.Product ||
                info.CompanyName != (client.Company ?? client.Signer) ||
                !string.Equals(info.OriginalFilename, client.Original ?? client.File, StringComparison.OrdinalIgnoreCase) ||
                !MatchesVersion(id, app.InstalledVersion!, info.ProductVersion)) return false;
            return use(new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = directory.Path });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or System.Security.Cryptography.CryptographicException or InvalidOperationException or System.Security.SecurityException
            or ArgumentException or OperationCanceledException or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool MatchesVersion(UpdateClient id, string installed, string? productVersion) => id switch
    {
        UpdateClient.Resolve => WindowsPublisherReleases.ResolveBuild(installed) is { } version &&
            version.ToString() == productVersion,
        // G HUB only embeds year and release. Require its full registration
        // version and the exact icon path as well in MatchesRegistration.
        UpdateClient.GHub => Version.TryParse(installed, out var hub) && hub.Build > 0 && hub.Revision == -1 &&
            hub.ToString(2) == productVersion,
        _ => installed == productVersion
    };

    private static bool MatchesRegistration(InstalledApp app, UpdateClient id, string directory, string path)
    {
        var witness = app.IdentityEvidence.Single(x => x.Kind == "registry");
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
            witness.View == "64" ? RegistryView.Registry64 : RegistryView.Registry32);
        using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + witness.Key);
        if (key is null) return false;
        string? Text(string name) => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if (Text("DisplayName") != app.Name || Text("Publisher") != app.Publisher ||
            Text("DisplayVersion") != app.InstalledVersion) return false;
        if (id == UpdateClient.Resolve) return key.GetValue("WindowsInstaller") is 1;
        if (id == UpdateClient.GHub)
        {
            var icon = Text("DisplayIcon");
            if (icon?.EndsWith(",0", StringComparison.Ordinal) == true) icon = icon[..^2];
            return path.Equals(icon?.Trim('"'), StringComparison.OrdinalIgnoreCase);
        }
        return directory.Equals(Text("InstallLocation")?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) &&
            (witness.PayloadRoot is null || directory.Equals(witness.PayloadRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
    }
}
