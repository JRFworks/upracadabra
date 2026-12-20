using Microsoft.Management.Deployment;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;

namespace Upracadabra.Platform.Windows;

/// <summary>Read-only native queries. All weakly-owned version facts are copied before their catalogs leave scope.</summary>
internal sealed class WinGetInstalledCopyCatalog : IInstalledCopyCatalog
{
    public Task<IReadOnlyList<CurrentUserMsixRegistration>> FindCurrentUserMsixAsync(string packageFamilyName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(packageFamilyName)) throw new InvalidOperationException("Exact current-user package family is missing.");
        var registrations = new List<CurrentUserMsixRegistration>();
        // Empty SID means current user only. Do not derive user scope from inventory
        // fields or local WinGet metadata, or query provisioned/all-user packages.
        foreach (var package in new global::Windows.Management.Deployment.PackageManager().FindPackagesForUser("", packageFamilyName))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (package.IsFramework || package.IsResourcePackage
                || !package.Id.FamilyName.Equals(packageFamilyName, StringComparison.OrdinalIgnoreCase)) continue;
            var id = package.Id; var version = id.Version;
            registrations.Add(new(id.FamilyName, id.FullName, $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}"));
        }
        return Task.FromResult<IReadOnlyList<CurrentUserMsixRegistration>>(registrations);
    }

    public async Task<InstalledCopySearch> FindLocalAsync(InstalledApp app, CancellationToken cancellationToken)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        var manager = new PackageManager();
        var reference = manager.GetLocalPackageCatalog(LocalPackageCatalog.InstalledPackages);
        Configure(reference);
        var connection = await reference.ConnectAsync().AsTask(); cancellationToken.ThrowIfCancellationRequested();
        RequireConnection(connection);
        var options = new FindPackagesOptions { ResultLimit = 2 };
        if (!string.IsNullOrWhiteSpace(app.ProductCode)) options.Filters.Add(new PackageMatchFilter
        { Field = PackageMatchField.ProductCode, Option = PackageFieldMatchOption.EqualsCaseInsensitive, Value = Upracadabra.Core.AppUpdates.DesktopUpgrade.NativeCode(app)! });
        if (!string.IsNullOrWhiteSpace(app.PackageFamilyName)) options.Filters.Add(new PackageMatchFilter
        { Field = PackageMatchField.PackageFamilyName, Option = PackageFieldMatchOption.EqualsCaseInsensitive, Value = app.PackageFamilyName });
        try { return await SearchAsync(connection.PackageCatalog, options, cancellationToken); }
        finally { GC.KeepAlive(connection); GC.KeepAlive(reference); GC.KeepAlive(manager); }
    }

    public async Task<InstalledCopySearch> FindScopedAsync(InstalledApp app, string sourceId, string packageId, string scope, CancellationToken cancellationToken)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        if (sourceId != ManifestResolver.PublicSourceId) throw new InvalidOperationException("Unexpected native source.");
        var manager = new PackageManager();
        var reference = manager.GetPredefinedPackageCatalog(PredefinedPackageCatalog.OpenWindowsCatalog);
        if (reference.Info.Id != sourceId || reference.Info.Origin != PackageCatalogOrigin.Predefined)
            throw new InvalidOperationException("The predefined public catalog is unavailable.");
        Configure(reference);
        var sourceConnection = await reference.ConnectAsync().AsTask(); cancellationToken.ThrowIfCancellationRequested();
        RequireConnection(sourceConnection);
        var options = new CreateCompositePackageCatalogOptions
        {
            CompositeSearchBehavior = CompositeSearchBehavior.RemotePackagesFromAllCatalogs,
            InstalledScope = scope switch { "user" => PackageInstallScope.User, "machine" => PackageInstallScope.System,
                _ => throw new InvalidOperationException("Exact installed scope is unresolved.") }
        };
        options.Catalogs.Add(reference);
        var composite = manager.CreateCompositePackageCatalog(options);
        // WinGet forbids source-option setters on composites; the constituent above
        // already retains no agreement acceptance and no background refresh.
        var connection = await composite.ConnectAsync().AsTask(); cancellationToken.ThrowIfCancellationRequested();
        RequireConnection(connection);
        var search = new FindPackagesOptions { ResultLimit = 2 };
        search.Filters.Add(new PackageMatchFilter { Field = PackageMatchField.Id, Option = PackageFieldMatchOption.Equals, Value = packageId });
        try { return await SearchAsync(connection.PackageCatalog, search, cancellationToken, app, sourceId, scope, reference.Info.LastUpdateTime); }
        finally
        {
            GC.KeepAlive(connection); GC.KeepAlive(composite); GC.KeepAlive(sourceConnection);
            GC.KeepAlive(options); GC.KeepAlive(reference); GC.KeepAlive(manager);
        }
    }

    private static void Configure(PackageCatalogReference reference)
    {
        reference.AcceptSourceAgreements = false;
        reference.PackageCatalogBackgroundUpdateInterval = TimeSpan.Zero;
    }
    private static void RequireConnection(ConnectResult connection)
    {
        if (connection.Status != ConnectResultStatus.Ok)
            throw new InvalidOperationException($"Read-only installed catalog connection: {connection.Status} (0x{connection.ExtendedErrorCode?.HResult:X8}).");
    }
    private static async Task<InstalledCopySearch> SearchAsync(PackageCatalog catalog, FindPackagesOptions options, CancellationToken cancellationToken,
        InstalledApp? app = null, string? sourceId = null, string? scope = null, DateTimeOffset? sourceUpdatedAt = null)
    {
        var found = await catalog.FindPackagesAsync(options).AsTask(); cancellationToken.ThrowIfCancellationRequested();
        if (found.Status != FindPackagesResultStatus.Ok) throw new InvalidOperationException($"Read-only installed lookup: {found.Status}.");
        try
        {
            var matches = new List<InstalledCopySnapshot>();
            for (var i = 0; i < found.Matches.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var package = found.Matches[i].CatalogPackage;
                var version = package.InstalledVersion;
                try
                {
                    var snapshot = version is null ? new InstalledCopySnapshot(package.Id, "", "", "unknown", "unknown", [], [])
                        : new(package.Id, version.Version, version.Channel, NormalizeScope(version.GetMetadata(PackageVersionMetadataField.InstalledScope)),
                            version.GetMetadata(PackageVersionMetadataField.InstallerType).ToLowerInvariant(), Copy(version.ProductCodes), Copy(version.PackageFamilyNames));
                    if (app is not null && version is not null)
                    {
                        // Every weakly-owned default/version/source fact is copied inside the
                        // package/catalog lifetime. Only a complete default-target read can
                        // support review. Historical comparisons are for post-install checks.
                        try
                        {
                            var available = package.IsUpdateAvailable;
                            var selected = package.DefaultInstallVersion;
                            try
                            {
                                var release = selected is null ? null : new ReleaseMetadata(selected.PackageCatalog.Info.Id,
                                    selected.Id, selected.Version, selected.Channel, "unknown", "unknown", null) { SourceUpdatedAt = sourceUpdatedAt };
                                snapshot = snapshot with { UpdateAssessment = new(Upracadabra.Core.AppUpdates.UpdatePlanningRequest.Fingerprint(app),
                                    sourceId!, package.Id, version.Version, scope!, version.Channel, available, release,
                                    selected is null ? VersionRelation.Unknown : Relation(selected.CompareToVersion(version.Version)), DateTimeOffset.UtcNow, sourceUpdatedAt)
                                {
                                    Installer = available && selected is not null && release is not null && release.PackageId == package.Id
                                        && release.SourceId == sourceId && release.Channel == version.Channel
                                        ? NativeInstallerAccess.Inspect(selected, release, scope!).Check : null
                                } };
                            }
                            finally { GC.KeepAlive(selected); }
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                        catch (Exception error)
                        {
                            snapshot = snapshot with { AssessmentIssue = $"WinGet availability check failed (0x{error.HResult:X8})." };
                        }
                        if (snapshot.UpdateAssessment is not null)
                            snapshot = WithVersionHistory(snapshot, () =>
                            {
                                var comparisons = new List<InstalledVersionComparison>();
                                foreach (var key in package.AvailableVersions)
                                {
                                    cancellationToken.ThrowIfCancellationRequested();
                                    if (key.PackageCatalogId == sourceId && key.Channel == version.Channel)
                                        comparisons.Add(new(key.Version, Relation(version.CompareToVersion(key.Version))));
                                }
                                return comparisons.ToArray();
                            }, cancellationToken);
                    }
                    matches.Add(snapshot);
                }
                finally { GC.KeepAlive(version); GC.KeepAlive(package); }
            }
            return new(matches, found.WasLimitExceeded);
        }
        finally { GC.KeepAlive(found); GC.KeepAlive(catalog); }
    }
    internal static InstalledCopySnapshot WithVersionHistory(InstalledCopySnapshot snapshot,
        Func<IReadOnlyList<InstalledVersionComparison>> read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (snapshot.UpdateAssessment is not { } assessment) return snapshot;
        try
        {
            var history = read();
            token.ThrowIfCancellationRequested();
            return snapshot with { UpdateAssessment = assessment with { VersionComparisons = history } };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            token.ThrowIfCancellationRequested();
            // Discard the entire history on error. Partial evidence must never prove completion.
            return snapshot with { UpdateAssessment = assessment with { VersionComparisons = [] },
                AssessmentIssue = $"WinGet version history unavailable (0x{error.HResult:X8})." };
        }
    }

    private static VersionRelation Relation(CompareResult result) => result switch
    { CompareResult.Lesser => VersionRelation.Less, CompareResult.Equal => VersionRelation.Equal, CompareResult.Greater => VersionRelation.Greater, _ => VersionRelation.Unknown };
    private static string NormalizeScope(string scope) => scope.ToLowerInvariant() switch
    { "user" => "user", "system" or "machine" => "machine", _ => "unknown" };
    private static string[] Copy(IReadOnlyList<string> values)
    {
        var copy = new string[values.Count]; for (var i = 0; i < copy.Length; i++) copy[i] = values[i]; return copy;
    }
}
