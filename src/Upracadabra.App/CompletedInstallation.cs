using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Store;
using Upracadabra.Core.Providers;

namespace Upracadabra.App;

internal static class CompletedInstallation
{
    public static bool Confirmed(AppRow current, AppRow approved, DateTimeOffset startedAt, DateTimeOffset now)
    {
        var installed = current.Installed;
        if (current.IsStale || installed.InstalledVersion == approved.Installed.InstalledVersion
            || installed.ConflictingVersions || installed.IdentityEvidenceIncomplete || installed.HasConflictingKnownChannels
            || installed.InstanceCorrelation is { IsBounded: false } || current.Catalog.IdentityConflict
            || current.Catalog.Outcome != CheckOutcome.Success) return false;

        if (approved.Catalog.VendorTarget is { } vendor)
            return installed.FirefoxInstallation is { } proof && proof.Root == approved.Installed.FirefoxInstallation?.Root
                && NumericReleaseVersion.Compare(proof.Version, vendor.Version) is VersionRelation.Equal or VersionRelation.Greater;

        // Only a fresh, bound WinGet comparison can compare the native package
        // target. A product or MSIX display version may use a different scheme.
        return current.Catalog.Latest is { } native && approved.Catalog.Latest is { } target
            && current.Catalog.Confidence == MatchConfidence.High && !AppStatusEvaluator.IsStale(current.Catalog, now)
            && installed.Channel == approved.Installed.Channel
            && installed.ProductCode == approved.Installed.ProductCode
            && installed.PackageFamilyName == approved.Installed.PackageFamilyName
            && current.Catalog.InstalledCopy is { } copy && copy.UpdateAssessment is { } assessment
            // MSIX user scope can be proven at preparation even if raw inventory retains null.
            && assessment.Scope == approved.Installed.Scope
            && assessment.ObservedAt >= startedAt && current.Catalog.CheckedAt >= startedAt
            && assessment.Binds(installed, copy, native, now) && assessment.InstalledAtOrBeyond(target);
    }

    public static bool CanReplace(IReadOnlyList<AppRow> rows, int index, AppRow replacement)
    {
        var next = replacement.Installed;
        if (InstalledInstanceKey.For(next) == InstalledInstanceKey.For(rows[index].Installed)) return true;
        if (!Guid.TryParse(next.ProductCode, out var id) || id == Guid.Empty) return false;
        return !rows.Where((_, i) => i != index).Any(other =>
            string.Equals(other.Installed.Identity, next.Identity, StringComparison.OrdinalIgnoreCase)
            || Guid.TryParse(other.Installed.ProductCode, out var product) && id == product
            || other.Installed.IdentityEvidence.Any(w => w.Kind is "registry" or "winget-arp" or "msi"
                && Guid.TryParse(w.Key.Split('\\').Last(), out var key) && id == key));
    }

    // Only replace the exact reviewed offer. A second installation, new offer,
    // unproven successor or competing update needs independent reconciliation.
    public static AppRow? Project(BatchItemOutcome item, AppRow current)
    {
        if (item.Row.Catalog.PythonSetup is not null)
            return PythonSetupPolicy.Project(item, current, DateTimeOffset.UtcNow);
        var review = item.ConfirmedRow ?? item.Row;
        var original = item.Row.Installed;
        var target = review.Catalog.Latest;
        if (item.NativeResult is not { CompletionEvidence: UpdateCompletionEvidence.NativeOperationCompleted } result
            || target is not { SourceId: ManifestResolver.PublicSourceId }
            || review.Catalog.VendorTarget is not null
            || InstalledInstanceKey.For(current.Installed) != InstalledInstanceKey.For(original)
            || current.IsStale || current.Catalog.IdentityConflict || current.Installed.ConflictingVersions
            || current.Installed.IdentityEvidenceIncomplete || current.Installed.HasConflictingKnownChannels
            || current.Installed.InstanceCorrelation is { IsBounded: false }
            || current.Installed.InstalledVersion != original.InstalledVersion
            || current.Installed.ProductCode != original.ProductCode || current.Installed.PackageFamilyName != original.PackageFamilyName
            || review.Installed.Identity != original.Identity || review.Installed.InstalledVersion != original.InstalledVersion
            || review.Installed.ProductCode != original.ProductCode || review.Installed.PackageFamilyName != original.PackageFamilyName
            || (original.Scope is not null && review.Installed.Scope != original.Scope)
            || current.Installed.Channel != review.Installed.Channel
            || !NativeUpdatePolicy.SameTarget(current.Catalog.Latest, item.Row.Catalog.Latest))
            return null;

        if (!result.VerifiedUpdated && result.Status is "NotUpdated" or "VerificationFailed")
        {
            // Do not offer another installer based on the old scan. A user-initiated
            // check can collect new evidence. The held attempt remains intact.
            return current with { IsStale = true, Status = AppStatus.NotChecked };
        }

        if (result.PythonCompletion is not null)
            return PythonWinGetPolicy.Project(item, current, DateTimeOffset.UtcNow);

        if (result is not { VerifiedUpdated: true, ReconciliationRequired: false, Installation: { } observed }
            || item.Disposition != BatchItemDisposition.Updated
            || observed.InstalledFingerprint != UpdatePlanningRequest.Fingerprint(review.Installed)
            || observed.PackageId != target.PackageId || observed.TargetVersion != target.Version
            || observed.ComparedToTarget is not (VersionRelation.Equal or VersionRelation.Greater)
            || string.IsNullOrWhiteSpace(observed.InstalledVersion) || observed.InstalledVersion.Length > 512
            || observed.InstalledVersion.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            || observed.InstalledVersion == original.InstalledVersion
            || !NativeUpdatePolicy.SameTarget(target, current.Catalog.Latest)
            || current.Catalog.Store?.Outcome == StoreCheckOutcome.UpdateAvailable
            || current.Catalog.Observations.Any(o => o.Relation == VersionRelation.Greater && o.Version != target.Version))
            return null;

        InstalledApp installed;
        if (observed.Replacement is { } replacement)
        {
            if (replacement.Project(review) is not { } successor
                || observed.InstalledVersion != successor.InstalledVersion
                || observed.ComparedToTarget != replacement.After.ComparedToTarget
                || UpdatePlanningRequest.Fingerprint(current.Installed) != UpdatePlanningRequest.Fingerprint(original))
                return null;
            installed = successor;
        }
        else
        {
            // Keep historical witnesses unchanged for an in-place update only.
            installed = current.Installed with { InstalledVersion = observed.InstalledVersion,
                ObservedVersions = [observed.InstalledVersion], InstallerType = review.Installed.InstallerType };
            if (InstalledInstanceKey.For(installed) != InstalledInstanceKey.For(original)) return null;
        }
        var equal = observed.ComparedToTarget == VersionRelation.Equal;
        return new(installed, new(MatchConfidence.High, CheckOutcome.Success, target with { InstallerUri = null },
            equal ? VersionRelation.Equal : VersionRelation.Less, current.Catalog.CheckedAt,
            "WinGet verified the installed version after the update."),
            equal ? AppStatus.NoNewerCatalogVersion : AppStatus.InstalledNewer, false);
    }
}
