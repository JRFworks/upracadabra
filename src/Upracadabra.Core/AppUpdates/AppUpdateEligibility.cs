using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;

namespace Upracadabra.Core.AppUpdates;

public static class AppUpdateEligibility
{
    public static bool CanBatch(AppRow row, DateTimeOffset now)
    {
        if (row.Catalog.PythonSetup is not null || row.FollowUp != PreviousUpdate.None || !CanReview(row, now)) return false;
        if (row.Catalog.VendorTarget is not null) return !UpdateDistribution.IsStore;
        var assessed = row.Catalog.InstalledCopy?.UpdateAssessment;
        if (assessed is null || assessed.Access is InstallerAccess.Unconfirmed or InstallerAccess.SignIn) return false;
        return !UpdateDistribution.IsStore || (assessed.Access != InstallerAccess.CallerElevation
            && !NativeElevationPolicy.NeedsWindowsServicing(assessed.DefaultRelease));
    }

    public static string? InstallerRestriction(AppRow row)
    {
        if (row.FollowUp == PreviousUpdate.Restart) return "Restart Windows before retrying this installation.";
        if (row.Catalog.VendorTarget is not null) return null;
        return row.Catalog.InstalledCopy?.UpdateAssessment?.Access switch
        {
            InstallerAccess.SignIn => "This installer needs a sign-in. Use the publisher’s update instructions.",
            InstallerAccess.CallerElevation when UpdateDistribution.IsStore =>
                "This installer needs an administrator to start it. Use the publisher’s update instructions.",
            _ => null
        };
    }

    public static string? ReviewBlockReason(AppRow row)
    {
        var store = Upracadabra.Core.Store.StorePreferencePolicy.GetOpinion(row, DateTimeOffset.UtcNow);
        if (store == Upracadabra.Core.Store.StoreCheckOutcome.Current) return Upracadabra.Core.Store.StorePreferencePolicy.CurrentReason;
        if (store == Upracadabra.Core.Store.StoreCheckOutcome.UpdateAvailable) return Upracadabra.Core.Store.StorePreferencePolicy.OfferReason;
        if (InstallerRestriction(row) is { } restriction) return restriction;
        if (row.Catalog.VendorTarget is not null) return null;
        if (FirefoxPrivacyPolicy.BlocksNative(row)) return FirefoxPrivacyPolicy.BlockedReason;
        if (row.Catalog.Latest is not {} release) return null;
        var copy = row.Catalog.InstalledCopy;
        if (copy is null || copy.UpdateAssessment?.CanOffer(row.Installed, copy, release, DateTimeOffset.UtcNow) != true)
            return "WinGet has not confirmed an available update for this exact installation. The catalog version is a reference. Select Check now to try again.";
        return null;
    }
    public static bool CanReview(AppRow row, DateTimeOffset now) =>
        InstallerRestriction(row) is null && HasReviewEvidence(row, now);
    public static bool HasReviewEvidence(AppRow row, DateTimeOffset now)
    {
        if (Upracadabra.Core.Store.StorePreferencePolicy.GetOpinion(row, now) is Upracadabra.Core.Store.StoreCheckOutcome.Current or Upracadabra.Core.Store.StoreCheckOutcome.UpdateAvailable) return false;
        if (row.Catalog.PythonSetup is not null)
            return row is { IsStale: false, Status: AppStatus.UpdateAvailable, OwnRelease: null }
                && PythonSetupPolicy.Binds(row.Installed, row.Catalog, now);
        if (row.Catalog.VendorTarget is { } vendor) return !row.IsStale && !row.Catalog.IdentityConflict && vendor.Binds(row.Installed, now);
        if (FirefoxPrivacyPolicy.BlocksNative(row) || row.Catalog.Servicing is not null) return false;
        var app = row.Installed;
        var release = row.Catalog.Latest;
        return !row.IsStale && !AppStatusEvaluator.IsStale(row.Catalog, now) && DesktopUpgrade.Allows(row)
            && release is not null && row.Catalog.InstalledCopy is {} copy && copy.UpdateAssessment?.CanOffer(app, copy, release, now) == true
            && !row.Catalog.IdentityConflict && !IndependentIdentityRules.ConflictsWithNative(app, release?.PackageId ?? "")
            && row.Status == AppStatus.UpdateAvailable && row.Catalog.Confidence == MatchConfidence.High
            && row.Catalog.Outcome == CheckOutcome.Success && row.Catalog.CandidatesComparable
            && row.Catalog.Relation == VersionRelation.Greater && !app.ConflictingVersions && !app.IdentityEvidenceIncomplete
            && !app.HasConflictingKnownChannels
            && (app.InstanceCorrelation is null || app.InstanceCorrelation.IsBounded)
            // Generic IsApplicable and release variant scope/architecture/type are advisory
            // scan previews. Native review re-establishes independent installed facts and
            // exact correlation, then checks the pin-aware default and update availability.
            && release is not null && release.SourceId == ManifestResolver.PublicSourceId
            && !string.IsNullOrWhiteSpace(release.PackageId) && !string.IsNullOrWhiteSpace(release.Version)
            && !string.IsNullOrWhiteSpace(app.InstalledVersion) && !app.InstalledVersion.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            && app.Channel is not null && app.Channel == release.Channel
            && (app.Scope is "user" or "machine" || app.Scope is null && app.InstallerType == "msix" && !string.IsNullOrWhiteSpace(app.PackageFamilyName))
            && (string.IsNullOrWhiteSpace(app.InstallerType) || AppUpdateGuards.IsSupportedInstallerType(app.InstallerType))
            && (!string.IsNullOrWhiteSpace(app.ProductCode) || !string.IsNullOrWhiteSpace(app.PackageFamilyName))
            && !release.PackageId.Equals("JRF.Upracadabra", StringComparison.OrdinalIgnoreCase)
            && !app.Name.StartsWith("Upracadabra", StringComparison.OrdinalIgnoreCase);
    }
}
