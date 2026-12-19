using Upracadabra.Core.Inventory;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Providers;

namespace Upracadabra.Core.Catalog;

public sealed class CatalogResolver(IReadOnlyCatalog catalog, bool checkPublishers = true) : ICatalogResolver
{
    public async Task<CatalogResult> ResolveAsync(InstalledApp installed, CancellationToken cancellationToken)
    {
        var identity = await CorrelateAsync(installed, cancellationToken);
        return identity.NativeBinding is { } binding ? await ObserveNativeAsync(installed, binding, cancellationToken,
            exactCopy: identity.InstalledCopy) : identity;
    }

    internal async Task<CatalogResult> CorrelateAsync(InstalledApp installed, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(installed.ProductCode) && string.IsNullOrWhiteSpace(installed.PackageFamilyName))
            return Result(CheckOutcome.Unmatched, MatchConfidence.None, null, VersionRelation.Unknown, "No corroborating installation identifier.");
        var ids = await catalog.FindIdentityAsync(installed.ProductCode, installed.PackageFamilyName, cancellationToken);
        // WinGet indexes NSIS registrations using the original GUID spelling. Inventory
        // normalizes to braces. Only retry a spelling witnessed on this installation.
        if (installed.PackageFamilyName is null && !installed.IdentityEvidenceIncomplete &&
            !installed.ConflictingVersions && !installed.HasConflictingKnownChannels &&
            Guid.TryParseExact(installed.ProductCode, "B", out var normalized) && normalized != Guid.Empty &&
            installed.UniqueRegistration() is { } registration &&
            registration.Scope == installed.Scope && registration.Name == installed.Name &&
            registration.Publisher == installed.Publisher && registration.Version == installed.InstalledVersion &&
            Guid.TryParseExact(registration.Key, "D", out var raw) && raw == normalized &&
            registration.Key.Length == 36)
        {
            var original = await catalog.FindIdentityAsync(registration.Key, null, cancellationToken);
            ids = ids.Concat(original).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        // Git manifests can omit ProductCode. VirtualBox changes MSI product
        // codes on upgrade. A reviewed ID may probe the scoped catalog, but
        // must never override competing hits or bind on a display name alone.
        InstalledCopyAssessment? exactCopy = null;
        if (ids.Count == 0 && DesktopUpgrade.Candidate(installed) is { } candidate)
        {
            var probe = await catalog.AssessInstalledCopyAsync(installed, ManifestResolver.PublicSourceId, candidate, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (probe is { State: InstalledCopyState.Exact, SourceId: ManifestResolver.PublicSourceId }
                && probe.PackageId == candidate && probe.InstalledIdentity == installed.Identity
                && probe.RawInstalledVersion == installed.InstalledVersion && probe.RawLocalVersion == installed.InstalledVersion)
            {
                exactCopy = probe;
                ids = [candidate];
            }
        }
        if (ids.Count != 1) return Result(ids.Count == 0 ? CheckOutcome.Unmatched : CheckOutcome.Ambiguous,
            ids.Count == 0 ? MatchConfidence.None : MatchConfidence.Ambiguous, null, VersionRelation.Unknown, "Exact installation identifier search.");
        var binding = new ProviderBinding("winget", ManifestResolver.PublicSourceId, ids[0], installed.Channel,
            installed.Identity, installed.Scope, installed.Architecture, installed.ProductCode, installed.PackageFamilyName)
        { InstalledVersion = installed.InstalledVersion,
            BindIdentityEvidence = installed.IdentityEvidence.Count > 0 || installed.InstanceCorrelation is not null,
            IdentityEvidence = installed.IdentityEvidence, ObservedChannels = installed.ObservedChannels,
            InstalledName = installed.Name, InstalledPublisher = installed.Publisher,
            InstanceCorrelation = installed.InstanceCorrelation };
        cancellationToken.ThrowIfCancellationRequested();
        return Result(CheckOutcome.NotChecked, MatchConfidence.High, null, VersionRelation.Unknown,
            "Exact installation in predefined WinGet source; release observation pending.") with { NativeBinding = binding, InstalledCopy = exactCopy };
    }

    internal async Task<CatalogResult> ObserveNativeAsync(InstalledApp installed, ProviderBinding binding, CancellationToken cancellationToken,
        Action<CatalogResult>? metadataObserved = null, InstalledCopyAssessment? exactCopy = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!binding.Binds(installed) || binding.ProviderId != "winget" || binding.SourceId != ManifestResolver.PublicSourceId)
            throw new InvalidOperationException("Native observation requires the unchanged exact installation binding.");
        try
        {
            var result = await ResolveCorrelatedAsync(installed, binding.PackageId, cancellationToken, exactCopy,
                metadata => metadataObserved?.Invoke(metadata with { NativeBinding = binding }));
            cancellationToken.ThrowIfCancellationRequested(); return result with { NativeBinding = binding };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) { return Result(CheckOutcome.Failed, MatchConfidence.High, null, VersionRelation.Unknown,
            $"Exact identity established; native metadata check failed (0x{error.HResult:X8}).") with { NativeBinding = binding }; }
    }

    private async Task<CatalogResult> ResolveCorrelatedAsync(InstalledApp installed, string packageId, CancellationToken cancellationToken,
        InstalledCopyAssessment? exactCopy, Action<CatalogResult>? metadataObserved = null)
    {
        // The current OfficeHub registration can be a migration alias of the Copilot
        // 155.x payload. The unrelated 19.x Microsoft.365Copilot catalog lineage
        // is not an installed-version comparison or an executable update target.
        if ((installed.InstanceCorrelation is { Kind: "copilot-migration-v1" }
                || installed.PackageFamilyName?.Equals("Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase) == true)
            && packageId.Equals("Microsoft.365Copilot", StringComparison.OrdinalIgnoreCase))
            return Result(CheckOutcome.Success, MatchConfidence.High, null, VersionRelation.Unknown,
                "OfficeHub package alias has no reviewed version-lineage mapping to Microsoft.365Copilot.") with { CandidatesComparable = false };
        var originalInstalled = installed;
        var releases = await catalog.GetVersionCandidatesAsync(ManifestResolver.PublicSourceId, packageId, installed.Architecture ?? "unknown", cancellationToken);
        var greatest = VersionSelection.Greatest(releases, installed.Channel, catalog.CompareVersions);
        if (greatest is null) return Result(CheckOutcome.Success, MatchConfidence.High, null, VersionRelation.Unknown, "Unique exact installation identifier; channel or greatest version unresolved.") with { CandidatesComparable = false };
        if (greatest.SourceId != ManifestResolver.PublicSourceId || greatest.PackageId != packageId)
            return Result(CheckOutcome.Failed, MatchConfidence.High, null, VersionRelation.Unknown, "Native candidates did not describe the exact correlated source/package.");
        greatest = greatest with { InstallerUri = null };
        var comparable = WindowsAppRuntimeVersionPolicy.CanCompare(installed, installed.InstalledVersion) && WindowsAppRuntimeVersionPolicy.CanCompare(installed, greatest.Version);
        var relation = comparable ? catalog.CompareVersions(greatest, installed.InstalledVersion ?? "") : VersionRelation.Unknown;
        var evidence = exactCopy is null ? "Unique exact product code/package family match in predefined WinGet source."
            : "Reviewed product ID confirmed by local and scoped WinGet registrations.";
        if (!comparable) evidence += " Raw MSIX framework builds and Windows App SDK releases use different version series; an exact native mapped version is required for comparison.";
        // A manifest cannot establish the architecture of an installed desktop
        // copy. Keep the actual inventory fingerprint for its native assessment.
        if (!DesktopUpgrade.Applies(packageId) &&
            (installed.Architecture is null || installed.Scope is null || string.IsNullOrWhiteSpace(installed.InstallerType)))
        {
            var facts = await catalog.ResolveInstallationFactsAsync(installed, releases, cancellationToken);
            if (facts is not null)
            {
                installed = installed with { Architecture = installed.Architecture ?? facts.Architecture, Scope = installed.Scope ?? facts.Scope, InstallerType = string.IsNullOrWhiteSpace(installed.InstallerType) ? facts.InstallerType : installed.InstallerType };
                greatest = greatest with { Architecture = installed.Architecture! }; evidence += " " + facts.Evidence;
            }
        }
        greatest = greatest with { OfficialPage = await catalog.GetOfficialPageAsync(greatest, cancellationToken) };
        if (installed.Architecture is not null && installed.Scope is not null && installed.InstallerType is { Length: > 0 })
        {
            var selected = greatest;
            var enriched = await catalog.EnrichAsync(selected, installed.Scope, installed.InstallerType, cancellationToken);
            if (enriched.SourceId != selected.SourceId || enriched.PackageId != selected.PackageId || enriched.Version != selected.Version || enriched.Channel != selected.Channel)
                return Result(CheckOutcome.Failed, MatchConfidence.High, selected, relation, "Installer metadata did not describe the selected release.");
            greatest = enriched with { InstallerUri = null, OfficialPage = selected.OfficialPage };
        }
        greatest = greatest with { InstallerUri = null };
        var link = OfficialPagePolicy.IsPageUri(greatest.OfficialPage)
            ? new DownloadLink(DownloadKind.OfficialPage, greatest.OfficialPage, "Official vendor acquisition page from exact product metadata; choose the installer on the vendor site.")
            : new(DownloadKind.Unavailable, null, "An official vendor page has not been verified for this product.");
        var productPage = await catalog.GetProductPageAsync(greatest, cancellationToken);
        // Packaged apps may be serviced by an app updater or a store. Their exact
        // catalog page is a source of update options, not proof of a download route.
        if (installed.InstallerType == "msix" && !string.IsNullOrWhiteSpace(installed.PackageFamilyName)
            && OfficialPagePolicy.IsPageUri(productPage))
        {
            greatest = greatest with { OfficialPage = productPage };
            link = new(DownloadKind.OfficialPage, productPage,
                "Publisher package page; review supported update options. A newer catalog package does not confirm delivery through this installation's update channel.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        var pending = new InstalledCopyAssessment(InstalledCopyState.Unknown, installed.Identity, greatest.SourceId,
            greatest.PackageId, installed.InstalledVersion, null, null, "Installed-copy targeting check is pending. Use the official page until exact targeting is established.");
        // Publish metadata before entering the additional native read. A target-read
        // timeout must not erase an already observed release or briefly offer Update.
        var mayService = VCRuntimeServicingPolicy.MayApply(originalInstalled, greatest.SourceId, greatest.PackageId);
        metadataObserved?.Invoke(Result(CheckOutcome.Success, MatchConfidence.High, greatest, mayService ? VersionRelation.Unknown : relation,
            evidence + "\nTarget assessment: Unknown. " + pending.Reason) with
            { Link = link, ProductPage = productPage, InstalledCopy = pending, CandidatesComparable = !mayService && comparable });
        InstalledServicingAssessment? servicing = null; string? servicingVersion = null; var servicingFailed = false;
        if (mayService)
        {
            try
            {
                var observed = await catalog.AssessServicingAsync(originalInstalled, greatest.SourceId, greatest.PackageId, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                servicingVersion = VCRuntimeServicingPolicy.ComparisonVersion(originalInstalled, greatest, observed, DateTimeOffset.UtcNow);
                if (servicingVersion is not null)
                {
                    servicing = observed; comparable = true; relation = catalog.CompareVersions(greatest, servicingVersion);
                    evidence += $"\nOwned runtime components are installed and serviced beyond this bundle. Comparison version: {servicingVersion}; raw bundle registration: {originalInstalled.InstalledVersion}.";
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                servicingFailed = true; comparable = false; relation = VersionRelation.Unknown;
                evidence += $"\nRuntime component check unavailable (0x{error.HResult:X8}); no adjusted comparison established.";
            }
            metadataObserved?.Invoke(Result(CheckOutcome.Success, MatchConfidence.High, greatest, relation,
                evidence + "\nTarget assessment: Unknown. " + pending.Reason) with
                { Link = link, ProductPage = productPage, InstalledCopy = pending, CandidatesComparable = comparable, Servicing = servicing,
                    RuntimeDownload = catalog is IRuntimeDownloadSource && relation == VersionRelation.Greater
                        ? new(VCRuntimeServicingPolicy.ArchitectureFor(greatest.SourceId, greatest.PackageId)!, null, DateTimeOffset.UtcNow) : null });
        }
        InstalledCopyAssessment? copy;
        try { copy = exactCopy ?? await catalog.AssessInstalledCopyAsync(installed, greatest.SourceId, greatest.PackageId, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            copy = new(InstalledCopyState.Failed, installed.Identity, greatest.SourceId, greatest.PackageId,
                installed.InstalledVersion, null, null, $"Installed-copy targeting check failed (0x{error.HResult:X8}). Refresh or use the official page.");
        }
        if (copy is not null)
        {
            if (!copy.Binds(installed, greatest))
                copy = new(InstalledCopyState.Unknown, installed.Identity, greatest.SourceId, greatest.PackageId,
                    installed.InstalledVersion, null, null, "Installed-copy assessment did not bind this registration. Refresh or use the official page.");
            if (copy.State == InstalledCopyState.Exact && servicingVersion is null && !servicingFailed)
            {
                comparable = WindowsAppRuntimeVersionPolicy.CanCompare(installed, copy.MappedInstalledVersion) && WindowsAppRuntimeVersionPolicy.CanCompare(installed, greatest.Version);
                relation = comparable ? catalog.CompareVersions(greatest, copy.MappedInstalledVersion ?? "") : VersionRelation.Unknown;
            }
            evidence += $"\nTarget assessment: {copy.State}. {copy.Reason}\nRaw registration version: {copy.RawInstalledVersion ?? "unknown"}; raw local version: {copy.RawLocalVersion ?? "unknown"}; mapped native installed version: {copy.MappedInstalledVersion ?? "unknown"}.";
            if (copy.State != InstalledCopyState.Exact) link = link with { Reason = copy.Reason };
            if (copy.UpdateAssessment is {} assessment)
                evidence += $"\nInstalled-aware availability: {assessment.IsUpdateAvailable?.ToString() ?? "unknown"}; selected default: {assessment.DefaultRelease?.Version ?? "unknown"}; comparison to mapped installed version: {assessment.DefaultRelation}; observed: {assessment.ObservedAt:O}; source updated: {assessment.SourceUpdatedAt:O}.";
        }
        // Review uses the original installed identity, including unknown fields.
        // Manifest-enriched facts alone cannot replace it.
        var nativeOffer = copy?.UpdateAssessment?.CanOffer(originalInstalled, copy, greatest, DateTimeOffset.UtcNow) == true;
        if (!nativeOffer)
            link = link with { Reason = "WinGet has not confirmed an available update for this exact installation. The catalog version is a reference; refresh or use the official page." };
        var resolved = Result(CheckOutcome.Success, MatchConfidence.High, greatest, relation, evidence) with
        { Link = link, ProductPage = productPage, InstalledCopy = copy, CandidatesComparable = comparable, Servicing = servicing };
        if (!mayService || relation != VersionRelation.Greater || catalog is not IRuntimeDownloadSource microsoft
            || VCRuntimeServicingPolicy.ArchitectureFor(greatest.SourceId, greatest.PackageId) is not { } arch)
            return resolved;

        // A positive WinGet offer can still be ineligible for execution. Only skip
        // the manual check for a reviewable target, and keep its fallback unverified.
        var now = DateTimeOffset.UtcNow;
        var download = new RuntimeDownload(arch, null, now);
        if (!checkPublishers || AppUpdates.AppUpdateEligibility.CanReview(new(originalInstalled, resolved, AppStatus.UpdateAvailable, false), now))
            return resolved with { RuntimeDownload = download };
        try
        {
            download = await microsoft.ReadRuntimeDownloadAsync(arch, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) { evidence += $"\nMicrosoft download check failed (0x{error.HResult:X8})."; }
        evidence += $"\nMicrosoft v14 {arch} download version: {download.Version ?? "unverified"}. WinGet catalog: {greatest.Version}.";
        return resolved with { Evidence = evidence, RuntimeDownload = download };
    }

    private static CatalogResult Result(CheckOutcome outcome, MatchConfidence confidence, ReleaseMetadata? latest, VersionRelation relation, string evidence) =>
        new(confidence, outcome, latest, relation, DateTimeOffset.UtcNow, evidence);
}
