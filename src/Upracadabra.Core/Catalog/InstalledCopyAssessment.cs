using System.Text.Json.Serialization;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.Catalog;

public enum InstalledCopyState { Exact, DifferentCopy, Missing, Ambiguous, Unknown, Failed }

/// <summary>Read-only scan evidence, never execution authority or an installation merger.</summary>
public sealed record InstalledCopyAssessment(InstalledCopyState State, string InstalledIdentity,
    string SourceId, string PackageId, string? RawInstalledVersion, string? RawLocalVersion,
    string? MappedInstalledVersion, string Reason)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InstalledUpdateAssessment? UpdateAssessment { get; init; }
    public bool Binds(InstalledApp app, ReleaseMetadata release) => InstalledIdentity == app.Identity
        && RawInstalledVersion == app.InstalledVersion && SourceId == release.SourceId && PackageId == release.PackageId;
}

// Only a restriction on the exact native default. It cannot select a version,
// grant administrator access, or substitute for a fresh installer review.
public enum InstallerAccess { Unconfirmed, Standard, SelfElevating, CallerElevation, SignIn, ProhibitedElevation }
public sealed record InstallerCheck(string PackageId, string Version, string Channel, InstallerAccess Access)
{
    public bool Matches(ReleaseMetadata? selected) => selected is { SourceId: ManifestResolver.PublicSourceId }
        && PackageId == selected.PackageId && Version == selected.Version && Channel == selected.Channel
        && Enum.IsDefined(Access);
}

/// <summary>Copied installed-aware observations only. These never authorize execution.</summary>
public sealed record InstalledUpdateAssessment(string InstalledFingerprint, string SourceId, string PackageId,
    string MappedInstalledVersion, string Scope, string Channel, bool? IsUpdateAvailable,
    ReleaseMetadata? DefaultRelease, VersionRelation DefaultRelation, DateTimeOffset ObservedAt,
    DateTimeOffset? SourceUpdatedAt)
{
    public IReadOnlyList<InstalledVersionComparison> VersionComparisons { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InstallerCheck? Installer { get; init; }
    [JsonIgnore]
    public InstallerAccess Access => Installer?.Matches(DefaultRelease) == true ? Installer.Access : InstallerAccess.Unconfirmed;
    public bool Binds(InstalledApp app, InstalledCopyAssessment copy, ReleaseMetadata catalog, DateTimeOffset now) =>
        copy.State == InstalledCopyState.Exact && copy.Binds(app, catalog)
        && copy.RawLocalVersion == app.InstalledVersion && copy.MappedInstalledVersion == MappedInstalledVersion
        && InstalledFingerprint == UpdatePlanningRequest.Fingerprint(app)
        && SourceId == ManifestResolver.PublicSourceId && SourceId == catalog.SourceId && PackageId == catalog.PackageId
        && Channel == app.Channel && Channel == catalog.Channel
        && (Scope == app.Scope && Scope is "user" or "machine" || Scope == "user" && app.Scope is null && app.InstallerType == "msix" && !string.IsNullOrWhiteSpace(app.PackageFamilyName))
        && !string.IsNullOrWhiteSpace(MappedInstalledVersion) && !MappedInstalledVersion.Equals("unknown", StringComparison.OrdinalIgnoreCase)
        && ObservedAt <= now.AddMinutes(1) && now - ObservedAt <= TimeSpan.FromHours(24)
        && SourceUpdatedAt is {} source && source <= now.AddMinutes(1) && now - source <= TimeSpan.FromHours(24);
    public bool CanOffer(InstalledApp app, InstalledCopyAssessment copy, ReleaseMetadata catalog, DateTimeOffset now) =>
        Binds(app, copy, catalog, now) && IsUpdateAvailable == true && DefaultRelation == VersionRelation.Greater
        && DefaultRelease is {} selected && selected.SourceId == SourceId && selected.PackageId == PackageId && selected.Channel == Channel
        && !string.IsNullOrWhiteSpace(selected.Version) && !selected.Version.Equals("unknown", StringComparison.OrdinalIgnoreCase)
        && selected.Version != MappedInstalledVersion && selected.Version != app.InstalledVersion;
    public bool InstalledAtOrBeyond(ReleaseMetadata target) => target.SourceId == SourceId && target.PackageId == PackageId && target.Channel == Channel
        && VersionComparisons.Count(x => x.Version == target.Version) == 1
        && VersionComparisons.Single(x => x.Version == target.Version).Relation is VersionRelation.Equal or VersionRelation.Greater;
}
public sealed record InstalledVersionComparison(string Version, VersionRelation Relation);
