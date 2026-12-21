using System.IO;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Updates;

namespace Upracadabra.App.Updates;

// Use the running desktop copy's Setup identity, never a display name alone.
// The Store edition uses its existing package-family check and Store action.
internal sealed class OwnReleaseScanner(OwnUpdateController controller, string directory, bool preview)
{
    internal const string SetupKey = "{D7A67FE3-EC90-4F6C-9E39-27EA940C0197}_is1";
    private readonly string root = Path.TrimEndingDirectorySeparator(directory);
    internal sealed record Result(OwnReleaseObservation Observation, AppStatus Status);

    internal bool Matches(InstalledApp app)
    {
        if (UpdateDistribution.IsStore || app is not { Scope: "machine", Publisher: "JRFworks",
            ConflictingVersions: false, HasConflictingKnownChannels: false, IdentityEvidenceIncomplete: false,
            PackageFamilyName: null, InstallerType: null or "exe", Architecture: null or "x64" }
            || app.ProductCode is not null && !string.Equals(app.ProductCode, SetupKey, StringComparison.OrdinalIgnoreCase)
            || app.InstalledVersion != controller.CurrentVersion) return false;
        var version = app.InstalledVersion;
        if (preview ? app.Name != $"Upracadabra! {version} preview" :
            app.Name != "Upracadabra!" && app.Name != $"Upracadabra! version {version}" && app.Name != $"Upracadabra! {version}")
            return false;
        var witnesses = app.IdentityEvidence.Where(w => w.Kind == "registry").Take(2).ToArray();
        return witnesses is [{ Scope: "machine", View: "64", PayloadRoot: { Length: > 0 } location } witness]
            && string.Equals(witness.Key, SetupKey, StringComparison.OrdinalIgnoreCase)
            && witness.Name == app.Name && witness.Version == version && witness.Publisher == app.Publisher
            && Path.IsPathFullyQualified(location)
            && string.Equals(Path.TrimEndingDirectorySeparator(location), root, StringComparison.OrdinalIgnoreCase);
    }

    internal async Task<Result?> CheckAsync(TimeProvider clock, CancellationToken token)
    {
        if (UpdateDistribution.IsStore) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        await controller.CheckAsync(cancellationToken: deadline.Token);
        token.ThrowIfCancellationRequested();
        var now = clock.GetUtcNow();
        if (deadline.IsCancellationRequested || controller.IsBusy || controller.CheckFailed)
            return new(new(null, now, null), AppStatus.CheckFailed);
        var published = controller.PublishedVersion;
        if (controller.Offer is { } offer)
            return new(new(offer.Version, now, offer.Token), AppStatus.UpdateAvailable);
        if (published is null) return new(new(null, now, null), AppStatus.Unmatched);
        if (!Version.TryParse(published, out var listed) || !Version.TryParse(controller.CurrentVersion, out var local)
            || listed > local) return new(new(null, now, null), AppStatus.CheckFailed);
        return new(new(published, now, null), listed == local ? AppStatus.NoNewerCatalogVersion : AppStatus.InstalledNewer);
    }

    internal AppSnapshot Attach(AppSnapshot fresh, Result? result)
    {
        if (result is null || UpdateDistribution.IsStore) return fresh;
        var matches = fresh.Rows.Where(r => Matches(r.Installed)).Take(2).ToArray();
        // A failed inventory read may retain the previous registration. Never
        // turn that stale entry into a live, actionable installation.
        if (matches.Length != 1 || matches[0] is { IsStale: true } or { Status: AppStatus.Ambiguous }
            or { Catalog.IdentityConflict: true } or { Catalog.Confidence: MatchConfidence.Ambiguous })
            return fresh;
        var status = result.Status;
        var catalog = new CatalogResult(MatchConfidence.High, status switch
        {
            AppStatus.Unmatched => CheckOutcome.Unmatched,
            AppStatus.CheckFailed => CheckOutcome.Failed,
            _ => CheckOutcome.Success
        }, null, status switch
        {
            AppStatus.InstalledNewer => VersionRelation.Less,
            AppStatus.NoNewerCatalogVersion => VersionRelation.Equal,
            AppStatus.UpdateAvailable => VersionRelation.Greater,
            _ => VersionRelation.Unknown
        }, result.Observation.CheckedAt, "Upracadabra desktop releases on GitHub");
        var owner = new AppRow(matches[0].Installed, catalog, status, false) { OwnRelease = result.Observation };
        return fresh with { Rows = fresh.Rows.Select(row => ReferenceEquals(row, matches[0]) ? owner : row).ToArray() };
    }

    internal bool Authorizes(AppRow row, DateTimeOffset now) =>
        !controller.IsBusy && controller.Offer is { } offer && Matches(row.Installed)
        && RowPresentation.CanReviewOwnUpdate(row, now)
        && row.OwnRelease!.OfferToken == offer.Token && row.OwnRelease.Version == offer.Version;
}
