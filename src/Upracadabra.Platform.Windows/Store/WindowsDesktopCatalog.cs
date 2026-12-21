using Microsoft.Management.Deployment;
using Upracadabra.Core.Store;

namespace Upracadabra.Platform.Windows.Store;

internal interface IDesktopCatalog
{
    DesktopStoreTerms Terms { get; }
    bool Accepted { get; set; }
    Task<IReadOnlyList<StoreDesktopRegistration>> FindAsync(IReadOnlyList<Guid> codes, CancellationToken token);
}

// Never share an accepted catalog reference between scans.
internal sealed class WindowsDesktopCatalog : IDesktopCatalog
{
    private readonly PackageManager manager = new();
    private readonly PackageCatalogReference reference;
    public WindowsDesktopCatalog()
    {
        reference = manager.GetPredefinedPackageCatalog(PredefinedPackageCatalog.MicrosoftStore);
        reference.AcceptSourceAgreements = false;
        reference.PackageCatalogBackgroundUpdateInterval = TimeSpan.Zero;
    }

    public bool Accepted
    {
        get => reference.AcceptSourceAgreements;
        set => reference.AcceptSourceAgreements = value;
    }
    public DesktopStoreTerms Terms
    {
        get
        {
            var terms = reference.SourceAgreements;
            var item = terms.Count == 1 ? terms[0] : null;
            return new(reference.Info.Id, reference.Info.Origin == PackageCatalogOrigin.Predefined,
                reference.AuthenticationInfo.AuthenticationType == AuthenticationType.None,
                terms.Count, item?.Label, item?.Url, item?.Text);
        }
    }

    public async Task<IReadOnlyList<StoreDesktopRegistration>> FindAsync(IReadOnlyList<Guid> codes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (codes.Count == 0 || !Accepted && !Terms.NoAgreement) return [];
        var options = new CreateCompositePackageCatalogOptions
        {
            CompositeSearchBehavior = CompositeSearchBehavior.LocalCatalogs, InstalledScope = PackageInstallScope.Any
        };
        options.Catalogs.Add(reference);
        var composite = manager.CreateCompositePackageCatalog(options);
        var stage = DesktopCatalogIssue.Connection;
        try
        {
            token.ThrowIfCancellationRequested();
            var connected = await composite.ConnectAsync().AsTask();
            try
            {
                token.ThrowIfCancellationRequested();
                DesktopCatalogException.CheckConnection(connected.Status, connected.Status == ConnectResultStatus.Ok
                    ? null : connected.ExtendedErrorCode?.HResult);
                var records = new List<StoreDesktopRegistration>();
                // Selectors are inclusions (OR). Never issue an unfiltered installed-app search.
                foreach (var chunk in codes.Chunk(64))
                {
                    stage = DesktopCatalogIssue.Search;
                    token.ThrowIfCancellationRequested();
                    var search = new FindPackagesOptions { ResultLimit = 256 };
                    foreach (var code in chunk)
                    foreach (var format in new[] { "B", "D" })
                        search.Selectors.Add(new PackageMatchFilter { Field = PackageMatchField.ProductCode,
                            Option = PackageFieldMatchOption.EqualsCaseInsensitive, Value = code.ToString(format).ToUpperInvariant() });
                    token.ThrowIfCancellationRequested();
                    var found = await connected.PackageCatalog.FindPackagesAsync(search).AsTask();
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        var status = found.Status;
                        DesktopCatalogException.CheckSearch(status, status == FindPackagesResultStatus.Ok
                            ? null : found.ExtendedErrorCode?.HResult, status == FindPackagesResultStatus.Ok && found.WasLimitExceeded);
                        stage = DesktopCatalogIssue.Metadata;
                        // Index WinRT views directly. Enumerating can require a separate COM interface.
                        var matches = found.Matches;
                        for (var index = 0; index < matches.Count; index++)
                        {
                            token.ThrowIfCancellationRequested();
                            var package = matches[index].CatalogPackage;
                            var installed = package.InstalledVersion;
                            if (installed is null) continue;
                            var selected = package.DefaultInstallVersion;
                            try
                            {
                                if (selected is null || selected.PackageCatalog.Info.Id != StorePreferencePolicy.StoreCatalogId
                                    || !StorePreferencePolicy.IsProductId(selected.Id) || package.Id != selected.Id
                                    || installed.PackageFamilyNames.Count != 0) continue;
                                var scope = installed.GetMetadata(PackageVersionMetadataField.InstalledScope).ToLowerInvariant() switch
                                {
                                    "user" => "user", "system" or "machine" => "machine", _ => "unknown"
                                };
                                string name;
                                try
                                {
                                    name = selected.Id == PowerToysStore.Sku ? PowerToysStore.StoreName
                                        : selected.GetCatalogPackageMetadata().PackageName;
                                }
                                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidCastException)
                                {
                                    // Keep the SKU for duplicate detection but never query it without a name.
                                    name = "";
                                }
                                var productCodes = installed.ProductCodes;
                                for (var i = 0; i < productCodes.Count; i++)
                                    if (Guid.TryParse(productCodes[i], out var code) && chunk.Contains(code))
                                        records.Add(new(selected.Id, code.ToString("B").ToUpperInvariant(), installed.Version,
                                            productCodes.Count == 1 ? scope : "ambiguous", name, StorePreferencePolicy.StoreCatalogId));
                            }
                            finally { GC.KeepAlive(selected); GC.KeepAlive(installed); GC.KeepAlive(package); }
                        }
                    }
                    finally { GC.KeepAlive(found); GC.KeepAlive(search); }
                }
                return records;
            }
            finally { GC.KeepAlive(connected); }
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or DesktopCatalogException))
        { throw DesktopCatalogException.Failure(stage, ex.HResult); }
        finally { GC.KeepAlive(composite); GC.KeepAlive(options); GC.KeepAlive(reference); GC.KeepAlive(manager); }
    }
}
