using Microsoft.Management.Deployment;
using Upracadabra.Core.Providers;
using Windows.System;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Platform.Windows.AppUpdates;

internal sealed class PythonSetupSource(WinGetClient? client = null) : IPythonSetupSource
{
    internal static bool ExactLocal(InstalledApp app, InstalledCopySearch local) =>
        local is { Truncated: false, Matches: [{ Scope: "user", Channel: "", InstallerType: "exe",
            ProductCodes: [var code], PackageFamilyNames.Count: 0 } copy] }
        && copy.Version == app.InstalledVersion && copy.PackageId.Equals(app.CatalogPackageId, StringComparison.OrdinalIgnoreCase)
        && code.Equals(app.ProductCode, StringComparison.OrdinalIgnoreCase);

    internal static bool Unclaimed(InstalledCopySearch result) =>
        result is { Truncated: false, Matches: [{ PackageId: PythonSetupPolicy.Package, Version: "", Channel: "",
            InstallerType: "unknown", Scope: "unknown", ProductCodes.Count: 0, PackageFamilyNames.Count: 0 }] };

    private readonly WinGetClient catalog = client ?? new();
    private readonly WinGetInstalledCopyCatalog installed = new();

    public async Task<PythonSetupProof?> CheckAsync(InstalledApp installation, string version, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!PythonSetupPolicy.IsRegistration(installation) || !PythonSetupPolicy.Stable(version)
            || WindowsPublisherReleases.PythonVersion(installation.Name, installation.InstalledVersion) is not { } current
            || Version.Parse(current) >= Version.Parse(version)) return null;

        var local = await Task.Run(() => PythonInstallationReader.Read(Guid.Parse(installation.ProductCode!), current), ct);
        ct.ThrowIfCancellationRequested();
        var codes = await CheckCatalogAsync(installation, version, ct);
        if (codes is null || codes.Any(code => Guid.TryParse(code, out var id) && id == local.Product)) return null;
        var selected = new ReleaseMetadata(ManifestResolver.PublicSourceId, PythonSetupPolicy.Package, version, "", "x64", "burn", null)
            { Scope = "machine" };
        var manifest = PythonSetupManifest.Read(await PublicManifestClient.TryReadAsync(selected, ct), version, local.Family, codes);
        if (manifest is null || manifest.Product == local.Product) return null;
        return new(local.Product, local.Family, manifest.Product, version, manifest.Sha256, local.Layout, local.Registration);
    }

    // The local ARP record must be unique, the public catalog must still be missing
    // its product code, and neither scope may have gained a native owner.
    private async Task<string[]?> CheckCatalogAsync(InstalledApp app, string version, CancellationToken ct)
    {
        using var native = NativeReadLifetime.Shared.Enter();
        if (!ExactLocal(app, await installed.FindLocalAsync(app, ct)) ||
            (await catalog.FindIdentityAsync(app.ProductCode, null, ct)).Count != 0) return null;
        foreach (var scope in new[] { "user", "machine" })
            if (!Unclaimed(await installed.FindScopedAsync(app, ManifestResolver.PublicSourceId, PythonSetupPolicy.Package, scope, ct)))
                return null;

        var source = await catalog.GetCatalogAsync(ct);
        var query = new FindPackagesOptions { ResultLimit = 2 };
        query.Filters.Add(new PackageMatchFilter { Field = PackageMatchField.Id,
            Option = PackageFieldMatchOption.Equals, Value = PythonSetupPolicy.Package });
        var result = await source.FindPackagesAsync(query).AsTask();
        try
        {
            ct.ThrowIfCancellationRequested();
            if (result.Status != FindPackagesResultStatus.Ok || result.WasLimitExceeded || result.Matches.Count != 1)
                return null;
            var package = result.Matches[0].CatalogPackage;
            var target = package.DefaultInstallVersion;
            if (package.Id != PythonSetupPolicy.Package || target is null || target.Version != version || target.Channel != ""
                || target.PackageCatalog.Info.Id != ManifestResolver.PublicSourceId
                || target.PackageCatalog.Info.Origin != PackageCatalogOrigin.Predefined) return null;
            var metadata = target.GetCatalogPackageMetadata();
            if (metadata.Publisher != PythonSetupPolicy.Publisher || metadata.Agreements.Count != 0) return null;
            var options = new InstallOptions { PackageInstallScope = PackageInstallScope.System, InstallerType = PackageInstallerType.Burn };
            options.AllowedArchitectures.Clear();
            options.AllowedArchitectures.Add(ProcessorArchitecture.X64);
            if (target.GetApplicableInstaller(options) is not { Architecture: ProcessorArchitecture.X64,
                InstallerType: PackageInstallerType.Burn, Scope: PackageInstallerScope.System, ElevationRequirement: ElevationRequirement.ElevatesSelf })
                return null;
            var codes = target.ProductCodes;
            if (codes.Count is < 1 or > 16) return null;
            var copy = new string[codes.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = codes[i];
            GC.KeepAlive(package);
            return copy;
        }
        finally { GC.KeepAlive(result); GC.KeepAlive(source); }
    }
}
