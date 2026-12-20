using Microsoft.Win32;
using Microsoft.Management.Deployment;

using Upracadabra.Core.Inventory;
namespace Upracadabra.Platform.Windows;

public sealed class RegistryInventorySource : IInventorySource
{
    public Task<InventorySnapshot> ReadAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var apps = new List<InstalledApp>(); var warnings = new List<string>();
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scope = hive == RegistryHive.LocalMachine ? "machine" : "user";
            var bits = view == RegistryView.Registry64 ? "64" : "32";
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", writable: false);
                if (uninstall is null) { warnings.Add($"Uninstall registry {scope}/{bits}: view absent."); continue; }
                foreach (var keyName in uninstall.GetSubKeyNames())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        using var key = uninstall.OpenSubKey(keyName, writable: false);
                        if (key is null) { warnings.Add($"Uninstall registry {scope}/{bits}: registration became unavailable."); continue; }
                        string Text(string field) => key.GetValue(field, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
                        var record = new RegistryRecord(keyName, Text("DisplayName"), Text("DisplayVersion"), Text("Publisher"), scope, bits,
                            key.GetValue("SystemComponent") is int value && value == 1, Text("InstallLocation"));
                        if (RegistryInventoryParser.Parse(record) is { } app) apps.Add(app);
                    }
                    catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                    { warnings.Add($"Uninstall registry {scope}/{bits}: one registration unreadable (0x{error.HResult:X8})."); }
                }
            }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            { warnings.Add($"Uninstall registry {scope}/{bits}: unavailable (0x{error.HResult:X8})."); }
        }
        return new InventorySnapshot(apps, warnings.Distinct().ToList(), DateTimeOffset.UtcNow);
    }, cancellationToken);
}

public sealed class WinGetInventorySource : IInventorySource
{
    public async Task<InventorySnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        var reference = new PackageManager().GetLocalPackageCatalog(LocalPackageCatalog.InstalledPackages);
        reference.AcceptSourceAgreements = false;
        var connected = await reference.ConnectAsync().AsTask(); cancellationToken.ThrowIfCancellationRequested();
        if (connected.Status != ConnectResultStatus.Ok) throw new InvalidOperationException($"Installed catalog: {connected.Status}.");
        var results = await connected.PackageCatalog.FindPackagesAsync(new FindPackagesOptions()).AsTask(); cancellationToken.ThrowIfCancellationRequested();
        if (results.Status != FindPackagesResultStatus.Ok) throw new InvalidOperationException($"Installed catalog search: {results.Status}.");
        var apps = new List<InstalledApp>();
        for (var i = 0; i < results.Matches.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var package = results.Matches[i].CatalogPackage; var version = package.InstalledVersion;
            if (version is null) continue;
            var codes = version.ProductCodes; var families = version.PackageFamilyNames;
            var code = codes.Count == 1 ? codes[0] : null;
            if (code is not null && Guid.TryParse(code, out var guid)) code = guid.ToString("B").ToUpperInvariant();
            var family = families.Count == 1 ? families[0] : null;
            var rawScope = version.GetMetadata(PackageVersionMetadataField.InstalledScope);
            var scope = rawScope?.ToLowerInvariant() switch { "user" => "user", "machine" or "system" => "machine", _ => null };
            var identity = code is not null ? $"product:{code}:{scope}" : family is not null ? $"family:{family}:{scope}" : $"winget-local:{package.Id}:{scope}";
            // The installed local catalog's package ID is the source-owned
            // ARP\\scope\\view\\key or MSIX\\full-name registration identifier.
            var localKey = package.Id;
            InstalledIdentityEvidence[] witness = [];
            var incomplete = localKey is { Length: > 512 };
            if (!string.IsNullOrEmpty(localKey) && localKey.Length <= 512)
            {
                var kind = localKey.StartsWith("ARP\\", StringComparison.OrdinalIgnoreCase) ? "winget-arp"
                    : localKey.StartsWith("MSIX\\", StringComparison.OrdinalIgnoreCase) ? "winget-msix" : null;
                if (kind is not null)
                {
                    var candidate = new InstalledIdentityEvidence(kind, localKey, package.Name,
                        version.GetMetadata(PackageVersionMetadataField.PublisherDisplayName), version.Version, scope ?? "unknown",
                        FullName: kind == "winget-msix" ? localKey[5..] : null);
                    if (candidate.IsBounded) witness = [candidate]; else incomplete = true;
                }
            }
            apps.Add(new(identity, package.Name, version.GetMetadata(PackageVersionMetadataField.PublisherDisplayName), version.Version, null, scope, version.Channel, ["WinGet installed catalog"])
            { ProductCode = code, PackageFamilyName = family, CatalogPackageId = package.Id, InstallerType = version.GetMetadata(PackageVersionMetadataField.InstallerType),
                IdentityEvidence = witness, IdentityEvidenceIncomplete = incomplete });
        }
        return new(apps, results.WasLimitExceeded ? ["WinGet installed inventory was truncated."] : [], DateTimeOffset.UtcNow);
    }
}

public sealed class CurrentUserPackageSource : IInventorySource
{
    private static bool IsSystemApp(global::Windows.ApplicationModel.Package package)
    {
        try
        {
            return package.SignatureKind == global::Windows.ApplicationModel.PackageSignatureKind.System &&
                IsSystemAppPath(package.InstalledPath);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException
            or IOException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            // Missing optional metadata must never drop the installation.
            return false;
        }
    }

    internal static bool IsSystemAppPath(string path)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return !string.IsNullOrWhiteSpace(windows) && Path.IsPathFullyQualified(path) &&
            string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))),
                Path.Combine(windows, "SystemApps"), StringComparison.OrdinalIgnoreCase);
    }

    public Task<InventorySnapshot> ReadAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var apps = new List<InstalledApp>(); var warnings = new List<string>();
        // Empty SID means the current user, never all users.
        foreach (var package in new global::Windows.Management.Deployment.PackageManager().FindPackagesForUser(""))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (package.IsFramework || package.IsResourcePackage) continue;
            try
            {
                var id = package.Id; var value = id.Version;
                var architecture = id.Architecture.ToString().ToLowerInvariant();
                var copilotFamily = id.FamilyName is CopilotOwnerCollector.OfficeFamily or CopilotOwnerCollector.LegacyFamily;
                var rawRoot = copilotFamily ? CopilotOwnerCollector.TryRegisteredRoot(id.FullName) : null;
                var root = rawRoot is { Length: <= 512 } ? rawRoot : null;
                var proof = id.FamilyName == CopilotOwnerCollector.OfficeFamily
                    ? CopilotOwnerCollector.TryRead(id.FullName, cancellationToken) : null;
                var witness = new InstalledIdentityEvidence("msix", id.FamilyName, id.Name, package.PublisherDisplayName,
                    $"{value.Major}.{value.Minor}.{value.Build}.{value.Revision}", "user", PublisherIdentity: id.Publisher,
                    FullName: id.FullName, Architecture: architecture, PayloadRoot: root,
                    EntryPoint: proof is null ? null : Path.Combine(proof.OwnerRoot, "copilotapp_proxy.exe"),
                    EntryPointOwner: proof is null ? null : "Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe!Microsoft.MicrosoftOfficeHub")
                    { WindowsSystemApp = IsSystemApp(package) };
                apps.Add(new($"family:{id.FamilyName}:user", string.IsNullOrWhiteSpace(package.DisplayName) ? id.Name : package.DisplayName,
                    package.PublisherDisplayName, $"{value.Major}.{value.Minor}.{value.Build}.{value.Revision}", architecture, "user", null, ["Current-user packages"])
                { PackageFamilyName = id.FamilyName, InstallerType = "msix",
                    IdentityEvidence = witness.IsBounded ? [witness] : [],
                    IdentityEvidenceIncomplete = !witness.IsBounded || rawRoot is { Length: > 512 },
                    InstanceCorrelation = proof });
            }
            catch (System.Runtime.InteropServices.COMException error) { warnings.Add($"Current-user package metadata unreadable (0x{error.HResult:X8})."); }
        }
        return new InventorySnapshot(apps, warnings.Distinct().ToList(), DateTimeOffset.UtcNow);
    }, cancellationToken);
}
