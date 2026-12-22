using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Store;

namespace Upracadabra.Core.AppUpdates;

// Only WinGet can select or install this update. The evidence below identifies
// the new registration of the same 64-bit CPython maintenance line.
public static class PythonWinGetPolicy
{
    public const string Package = "Python.Python.3.14";
    public const string Selection = "python-passive-v1";
    public const string Busy = "PythonRuntimeBusy";
    public const string BusyMessage = "Close apps using Python 3.14, then try again.";

    public static bool Stable(string? version) => Version.TryParse(version, out var parsed)
        && parsed is { Major: 3, Minor: 14, Build: >= 0 and <= 65, Revision: -1 } && parsed.ToString() == version;

    public static string RegistrationVersion(string version) => Stable(version)
        ? $"3.14.{Version.Parse(version).Build * 1000 + 150}.0" : throw new ArgumentException("Unsupported Python version.");

    public static string? Current(InstalledApp app)
    {
        if (app is not { Scope: "user", InstallerType: "exe", Channel: "", Architecture: null or "x64",
                Publisher: PythonSetupPolicy.Publisher, IdentityEvidenceIncomplete: false, ConflictingVersions: false }
            || app.HasConflictingKnownChannels || !InventoryReader.HasExactSharedUserRegistration(app)
            || !Guid.TryParseExact(app.ProductCode, "B", out var product) || product == Guid.Empty
            || !string.Equals(app.CatalogPackageId, $@"ARP\User\X64\{app.ProductCode}", StringComparison.OrdinalIgnoreCase)
            || WindowsPublisherReleases.PythonVersion(app.Name, app.InstalledVersion) is not { } version
            || !Stable(version) || app.Name != $"Python {version} (64-bit)"
            || app.InstalledVersion != RegistrationVersion(version)) return null;
        return version;
    }

    // Display only. Never grant execution from text or a saved review.
    public static bool ReviewedPatch(AppUpdateReview review) =>
        review is { SelectionMode: NativeSelectionMode.NativeInstalledAwareV1, SourceConsentRequired: false }
        && review.Row.Catalog.Latest is { SourceId: ManifestResolver.PublicSourceId, PackageId: Package } release
        && Stable(release.Version) && Current(review.Row.Installed) is not null
        && review.InstallerSignature.Contains($"|manifest:{Selection}:", StringComparison.Ordinal);

    public static bool Matches(PythonSetupProof proof, InstalledApp original, InstalledApp successor, ReleaseMetadata release) =>
        release is { SourceId: ManifestResolver.PublicSourceId, PackageId: Package, Channel: "" }
        && release.Version == proof.Version && Stable(proof.Version)
        && Current(original) is { } old && Version.Parse(old) < Version.Parse(proof.Version)
        && proof.Original == Guid.Parse(original.ProductCode!) && proof.Product != proof.Original
        && proof.Family != Guid.Empty && proof.Family != proof.Product && proof.Family != proof.Original
        && PythonSetupPolicy.IsHash(proof.Layout) && PythonSetupPolicy.IsHash(proof.Registration) && PythonSetupPolicy.IsHash(proof.Sha256)
        && Current(successor) == proof.Version && Guid.Parse(successor.ProductCode!) == proof.Product;

    public static AppRow? Project(BatchItemOutcome item, AppRow current, DateTimeOffset now)
    {
        if (item is not { Disposition: BatchItemDisposition.Updated, ConfirmedRow: { } review,
            NativeResult: { VerifiedUpdated: true, ReconciliationRequired: false, NativeStatus: "Ok", HResult: null or 0,
                InstallerCode: 0, RestartReported: false, CompletionEvidence: UpdateCompletionEvidence.NativeOperationCompleted,
                PythonCompletion: { } completion } }
            || review.Catalog.Latest is not { } release || current.IsStale || current.Catalog.IdentityConflict
            || current.Catalog.Store?.Outcome == StoreCheckOutcome.UpdateAvailable
            || current.Catalog.Observations.Any(o => o.Relation == VersionRelation.Greater && o.Version != release.Version)
            || !NativeUpdatePolicy.SameTarget(release, current.Catalog.Latest)
            || !Matches(completion.Proof, review.Installed, completion.Successor, release)
            || completion.ObservedAt > now || now - completion.ObservedAt > TimeSpan.FromMinutes(5)
            || completion.Before != UpdatePlanningRequest.Fingerprint(review.Installed)
            || completion.Before != UpdatePlanningRequest.Fingerprint(current.Installed)
            || completion.Before != UpdatePlanningRequest.Fingerprint(item.Row.Installed)) return null;
        return new(completion.Successor, new(MatchConfidence.High, CheckOutcome.Success, release with { InstallerUri = null },
            VersionRelation.Equal, completion.ObservedAt, "Verified the signed Python installation after setup."),
            AppStatus.NoNewerCatalogVersion, false);
    }
}
