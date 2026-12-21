using Upracadabra.Core.Catalog;
namespace Upracadabra.Core.AppUpdates;

public enum NativeSelectionMode { Unspecified, NativeInstalledAwareV1, FirefoxVendorReleaseV1, PythonSetupV1 }
public static class NativeUpdatePolicy
{
    // DefaultInstallVersion alone can fall back to a pinned/inapplicable version.
    // The paired IsUpdateAvailable result is mandatory (SDK 1.29.380).
    public static bool MatchesPinAwareTarget(ReleaseMetadata reviewed,bool updateAvailable,ReleaseMetadata? nativeDefault)
        => updateAvailable && nativeDefault is not null
            && reviewed.SourceId == ManifestResolver.PublicSourceId && nativeDefault.SourceId == reviewed.SourceId
            && nativeDefault.PackageId == reviewed.PackageId && nativeDefault.Version == reviewed.Version
            && nativeDefault.Channel == reviewed.Channel;

    public static void RequirePinAwareTarget(ReleaseMetadata reviewed, bool updateAvailable, ReleaseMetadata? nativeDefault,
        IReadOnlyList<AppUpdatePreparationStep>? steps = null)
    {
        if (MatchesPinAwareTarget(reviewed, updateAvailable, nativeDefault)) return;
        var tuple = new AppUpdatePreparationStep(AppUpdatePreparationStage.NativeApplicability, DateTimeOffset.UtcNow,
            System.Text.Json.JsonSerializer.Serialize(new { Reviewed = reviewed, NativeUpdateAvailable = updateAvailable, NativeDefault = nativeDefault }),
            true, NativeUpdateAvailable: updateAvailable, NativeDefault: nativeDefault);
        var error = new InvalidOperationException("The installed-aware availability or default target differs from the exact reviewed release.");
        var failure = AppUpdatePreparationFailure.FromException(error, AppUpdatePreparationStage.NativeApplicability,
            (steps ?? []).Append(tuple).ToArray());
        throw new AppUpdatePreparationException(failure, error);
    }


    public static bool IsValidInitialSelection(AppRow original, AppUpdateReview review, DateTimeOffset now)
    {
        var proof = review.Row.Catalog.NativeTargetProof;
        return original.Catalog.NativeTargetProof is null && proof is not null
            && AppUpdateEligibility.CanReview(original, now)
            && proof.CatalogGreatest == original.Catalog.Latest
            && SameTarget(original.Catalog.InstalledCopy?.UpdateAssessment?.DefaultRelease, proof.SelectedTarget)
            && review.SelectionMode == NativeSelectionMode.NativeInstalledAwareV1 && !review.SourceConsentRequired
            && ValidSelectionFacts(original, review, proof, now);
    }
    public static bool IsValidSelectionRevalidation(AppRow original, AppUpdateReview review, DateTimeOffset now)
        => original.Catalog.NativeTargetProof is { } prior && review.Row.Catalog.NativeTargetProof is { } fresh
            && prior.SemanticFingerprint == fresh.SemanticFingerprint
            && SameTarget(original.Catalog.Latest, review.Row.Catalog.Latest)
            && ValidSelectionFacts(original, review, fresh, now);
    private static bool ValidSelectionFacts(AppRow original, AppUpdateReview review, NativeUpdateTargetProof proof, DateTimeOffset now)
        => proof.IsFresh(now) && proof.NativeUpdateAvailable && proof.NativeRelation == VersionRelation.Greater
            && proof.InstalledIdentity == original.Installed.Identity && proof.RawInstalledVersion == original.Installed.InstalledVersion
            && !string.IsNullOrWhiteSpace(proof.MappedInstalledVersion) && !proof.MappedInstalledVersion.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            && !proof.SelectedTarget.Version.Equals(proof.RawInstalledVersion, StringComparison.OrdinalIgnoreCase)
            && !proof.SelectedTarget.Version.Equals(proof.MappedInstalledVersion, StringComparison.OrdinalIgnoreCase)
            && proof.Scope is "user" or "machine" && proof.Scope == review.Row.Installed.Scope
            && (original.Installed.Scope is null || proof.Scope == original.Installed.Scope)
            && proof.SelectedTarget == review.Row.Catalog.Latest && proof.SelectedTarget.SourceUpdatedAt == proof.SourceUpdatedAt
            && proof.SelectedTarget.SourceId == ManifestResolver.PublicSourceId
            && proof.SelectedTarget.SourceId == proof.CatalogGreatest.SourceId
            && proof.SelectedTarget.PackageId == proof.CatalogGreatest.PackageId && proof.SelectedTarget.Channel == proof.CatalogGreatest.Channel
            && proof.SelectedTarget.Channel == original.Installed.Channel
            && review.Row.Catalog.Relation == VersionRelation.Greater && review.SelectionMode == NativeSelectionMode.NativeInstalledAwareV1
            && !review.SourceConsentRequired;
    public static bool SameTarget(ReleaseMetadata? left, ReleaseMetadata? right) => left is not null && right is not null
        && left.SourceId == right.SourceId && left.PackageId == right.PackageId && left.Version == right.Version && left.Channel == right.Channel;

    // A successful native exit or a different correlated ProductCode cannot prove
    // the original installation changed. ProductCode migration remains unverified.
    public static bool VerifyUpdatedInstallation(AppRow reviewed,FreshInstalledUpdateFacts current,VersionRelation comparedToTarget)
        => comparedToTarget is VersionRelation.Equal or VersionRelation.Greater
            && !string.IsNullOrWhiteSpace(current.Version) && current.Version != reviewed.Installed.InstalledVersion
            && !current.Version.Equals("unknown",StringComparison.OrdinalIgnoreCase)
            && AppUpdateGuards.MatchesReviewedInstallation(reviewed with {
                Installed = reviewed.Installed with { InstalledVersion = current.Version, InstallerType = current.InstallerType }
            },current)
            && AppUpdateGuards.InstallerTypesCompatible(reviewed.Installed.InstallerType ?? "unknown",current.InstallerType);

    // This receipt authorizes native selection, never a generic inspector variant.
    public static ReleaseMetadata ForNativeSelection(ReleaseMetadata release,string scope)
        => release with { Architecture="unknown",InstallerType="unknown",Scope=scope,IsApplicable=null,InstallerUri=null,Sha256=null };
}
