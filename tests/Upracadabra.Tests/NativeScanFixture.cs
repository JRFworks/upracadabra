using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
namespace Upracadabra.Tests;
// Explicit opt-in for scenarios that include an affirmative fresh installed-aware scan.
// Identity-only, stale-cache, unknown/failed and negative fixtures must not call this implicitly.
internal static class NativeScanFixture
{
    internal static AppRow Available(AppRow row, string? selectedVersion = null, string? mappedVersion = null)
        => row with { Catalog = row.Catalog with { InstalledCopy = Copy(row.Installed, row.Catalog.Latest!, selectedVersion, mappedVersion, row.Catalog.CheckedAt) } };
    internal static AppUpdateReview Prepared(AppRow row)
    {
        var now = DateTimeOffset.UtcNow;
        var target = row.Catalog.InstalledCopy!.UpdateAssessment!.DefaultRelease! with { SourceUpdatedAt = now };
        var app = row.Installed;
        var proof = new NativeUpdateTargetProof(row.Catalog.Latest!, target, app.Identity, app.InstalledVersion!,
            app.InstalledVersion!, app.Scope!, true, VersionRelation.Greater, now, now);
        var prepared = row with { Catalog = row.Catalog with { Latest = target, NativeTargetProof = proof } };
        return new(prepared, app.Publisher, [], [], false, now) { SelectionMode = NativeSelectionMode.NativeInstalledAwareV1 };
    }

    internal static InstalledCopyAssessment Copy(InstalledApp app, ReleaseMetadata greatest, string? selectedVersion = null, string? mappedVersion = null, DateTimeOffset? observedAt = null)
    {
        var mapped = mappedVersion ?? app.InstalledVersion!;
        var selected = greatest with { Version = selectedVersion ?? greatest.Version };
        var now = observedAt ?? DateTimeOffset.UtcNow;
        return new(InstalledCopyState.Exact, app.Identity, greatest.SourceId, greatest.PackageId, app.InstalledVersion, app.InstalledVersion, mapped, "Synthetic exact installed-aware observation")
        { UpdateAssessment = new(UpdatePlanningRequest.Fingerprint(app), greatest.SourceId, greatest.PackageId, mapped, app.Scope ?? "user", app.Channel!, true,
            selected, NumericReleaseVersion.Compare(selected.Version, mapped), now, greatest.SourceUpdatedAt ?? now)
            { Installer = new(selected.PackageId, selected.Version, selected.Channel, InstallerAccess.Standard),
                VersionComparisons = new[] { "2.0", selected.Version, greatest.Version }.Distinct().Select(v => new InstalledVersionComparison(v, NumericReleaseVersion.Compare(mapped,v))).ToArray() } };
    }
}
