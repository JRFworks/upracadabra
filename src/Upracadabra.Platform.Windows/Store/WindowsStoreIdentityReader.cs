using Upracadabra.Core.Inventory;
using Upracadabra.Core.Store;

namespace Upracadabra.Platform.Windows.Store;
public sealed record StoreMsixRegistration(string Family, string FullName, string Version, string Architecture, string DisplayName,
    string? StorePublisher = null);
public sealed record StoreDesktopRegistration(string ProductId, string ProductCode, string Version, string Scope, string DisplayName, string SourceId);
public interface IStoreRegistrationSource
{
    void Reset(CancellationToken cancellationToken);
    Task<IReadOnlyList<StoreMsixRegistration>> ReadPackagesAsync(string family, CancellationToken cancellationToken);
    Task<IReadOnlyList<StoreDesktopRegistration>> ReadDesktopAsync(CancellationToken cancellationToken);
    Task<bool> IsRegistryCurrentAsync(InstalledApp app, CancellationToken cancellationToken);
}
public sealed class WindowsStoreIdentityReader(IStoreRegistrationSource source) : IStoreInstalledIdentityReader
{
    public void Reset(CancellationToken cancellationToken = default) => source.Reset(cancellationToken);
    public async Task<StoreInstalledIdentity?> ReadAsync(InstalledApp app, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (app.ConflictingVersions || app.IdentityEvidenceIncomplete || app.HasConflictingKnownChannels || string.IsNullOrWhiteSpace(app.InstalledVersion)) return null;
        if (StorePreferencePolicy.IsFamily(app.PackageFamilyName) && app.ProductCode is null && app.InstallerType == "msix" && app.Scope is null or "user")
        {
            var packages = await source.ReadPackagesAsync(app.PackageFamilyName!, cancellationToken);
            if (packages.Count != 1) return null;
            var package = packages[0];
            var split = app.PackageFamilyName!.LastIndexOf('_');
            var expected = $"{app.PackageFamilyName[..split]}_{app.InstalledVersion}_{package.Architecture}__{app.PackageFamilyName[(split + 1)..]}";
            if (!string.Equals(package.Family, app.PackageFamilyName, StringComparison.OrdinalIgnoreCase)
                || package.Version != app.InstalledVersion || package.Architecture is not ("x86" or "x64" or "arm" or "arm64" or "neutral")
                || app.Architecture is not null && app.Architecture != package.Architecture
                || !string.Equals(expected, package.FullName, StringComparison.OrdinalIgnoreCase)
                || app.IdentityEvidence.Any(x => x.Kind is "msix" or "winget-msix" && x.FullName is { Length: > 0 }
                    && !string.Equals(x.FullName, package.FullName, StringComparison.OrdinalIgnoreCase))) return null;
            return new(StoreIdentityKind.MsixFamily, package.Family, package.FullName, package.Version, "user", package.Architecture,
                package.DisplayName, StorePublisher: package.StorePublisher);
        }
        if (app.PackageFamilyName is not null || app.InstallerType == "msix" || !Guid.TryParse(app.ProductCode, out var code) || app.Scope is not ("user" or "machine")) return null;
        var desktop = await source.ReadDesktopAsync(cancellationToken);
        var copies = desktop.Where(x => Guid.TryParse(x.ProductCode, out var current) && current == code).ToArray();
        if (copies.Length != 1) return null;
        var found = copies[0];
        if (!StorePreferencePolicy.IsProductId(found.ProductId) || found.SourceId != StorePreferencePolicy.StoreCatalogId
            || found.Scope != app.Scope || found.Version != app.InstalledVersion || !await source.IsRegistryCurrentAsync(app, cancellationToken)) return null;
        return new(StoreIdentityKind.DesktopProduct, found.ProductId, found.ProductCode, found.Version, found.Scope, app.Architecture ?? "unknown", found.DisplayName, found.SourceId);
    }
    public async Task<bool> IsCurrentAsync(InstalledApp app, StoreInstalledIdentity identity, CancellationToken cancellationToken)
        => await ReadAsync(app, cancellationToken) == identity;
}
