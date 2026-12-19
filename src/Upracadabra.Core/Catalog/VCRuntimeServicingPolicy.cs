using Upracadabra.Core.Inventory;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Providers;
using System.Text.RegularExpressions;

namespace Upracadabra.Core.Catalog;

public static class VCRuntimeServicingPolicy
{
    public const string RuleId = "microsoft-vc14-owned-components-v1";
    public static string? ArchitectureFor(string source, string package) => source != ManifestResolver.PublicSourceId ? null
        : package switch { "Microsoft.VCRedist.2015+.x64" => "x64", "Microsoft.VCRedist.2015+.x86" => "x86", _ => null };
    public static string UpgradeCode(string architecture) => architecture == "x64"
        ? "{C146EF48-4D31-3C3D-A2C5-1E91AF8A0A9B}" : "{F899BAD3-98ED-308E-A905-56B5338963FF}";
    public static bool MayApply(InstalledApp app, string source, string package) => ArchitectureFor(source, package) is not null
        && app.Scope == "machine" && app.Channel == "" && app.PackageFamilyName is null
        && app.Publisher == "Microsoft Corporation" && V14(app.InstalledVersion) && Guid.TryParse(app.ProductCode, out _);

    public static string? ComparisonVersion(InstalledApp app, ReleaseMetadata? release,
        InstalledServicingAssessment? proof, DateTimeOffset now)
    {
        if (release is null || proof is null || !MayApply(app, release.SourceId, release.PackageId)
            || release.Channel != "" || !V14(release.Version) || proof.RuleId != RuleId
            || proof.InstalledFingerprint != UpdatePlanningRequest.Fingerprint(app)
            || proof.SourceId != release.SourceId || proof.PackageId != release.PackageId
            || proof.Architecture != ArchitectureFor(release.SourceId, release.PackageId)
            || app.Architecture is not null && app.Architecture != proof.Architecture
            || app.ConflictingVersions || app.IdentityEvidenceIncomplete || app.HasConflictingKnownChannels
            || !SameGuid(proof.OwnerProductCode, app.ProductCode) || proof.OwnerVersion != app.InstalledVersion
            || !SameGuid(proof.OwnerUpgradeCode, UpgradeCode(proof.Architecture))
            || proof.ObservedAt > now || now - proof.ObservedAt > TimeSpan.FromHours(6)) return null;
        var registrations = app.IdentityEvidence.Where(x => x.Kind == "registry").ToArray();
        if (registrations.Length != 1 || registrations[0] is not { Scope: "machine", View: "32" or "64", Publisher: "Microsoft Corporation" } registration
            || !SameGuid(registration.Key, proof.OwnerProductCode) || registration.Version != app.InstalledVersion
            || registration.Name != app.Name || !Text(proof.OwnerProvider)) return null;
        var platform = proof.Architecture == "x64" ? "amd64" : "x86";
        var provider = Regex.Match(proof.OwnerProvider, @"\AVC,redist\." + proof.Architecture + "," + platform + @",(14\.[0-9]+),bundle\z", RegexOptions.CultureInvariant);
        if (!provider.Success || !NumericReleaseVersion.TryParse(proof.OwnerVersion, false, out var owner)
            || provider.Groups[1].Value != $"{owner[0]}.{owner[1]}" || proof.Components.Count != 2) return null;
        var codes = new HashSet<Guid>(); string? floor = null;
        foreach (var role in new[] { "Minimum", "Additional" })
        {
            var key = $"Microsoft.VS.VC_Runtime{role}VSU_{platform},v14";
            var matches = proof.Components.Where(x => x is not null && x.Provider == key).ToArray();
            if (matches.Length != 1) return null;
            var component = matches[0];
            if (!component.OwnerRegistered || component.Scope != "machine" || component.ProductState != 5
                || component.Publisher != "Microsoft Corporation" || !Guid.TryParse(component.ProductCode, out var code) || !codes.Add(code)
                || !V14(component.ProviderVersion) || !V14(component.InstalledVersion)
                || NumericReleaseVersion.Compare(component.ProviderVersion, component.InstalledVersion) != VersionRelation.Equal
                || NumericReleaseVersion.Compare(component.InstalledVersion, proof.OwnerVersion) != VersionRelation.Greater
                || !Text(component.Name)) return null;
            var name = Regex.Match(component.Name, @"\AMicrosoft Visual C\+\+ (?:20[0-9]{2}|v14) " + proof.Architecture + " " + role + @" Runtime - ([0-9.]+)\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!name.Success || NumericReleaseVersion.Compare(name.Groups[1].Value, component.InstalledVersion) != VersionRelation.Equal) return null;
            if (floor is null || NumericReleaseVersion.Compare(component.InstalledVersion, floor) == VersionRelation.Less) floor = component.InstalledVersion;
        }
        return floor;
    }
    public static VersionRelation CompareDownload(InstalledApp app, CatalogResult result, DateTimeOffset now)
    {
        if (result.RuntimeDownload is not { Version: { } version } download || !V14(version)
            || download.CheckedAt > now || now - download.CheckedAt > TimeSpan.FromHours(6)
            || result.Latest is not { Channel: "" } release || !V14(release.Version) || !MayApply(app, release.SourceId, release.PackageId)
            || download.Architecture != ArchitectureFor(release.SourceId, release.PackageId)
            || app.Architecture is { } arch && arch != download.Architecture
            || app.IdentityEvidenceIncomplete || app.ConflictingVersions || app.HasConflictingKnownChannels
            || result.IdentityConflict || result.Confidence != MatchConfidence.High || result.Outcome != CheckOutcome.Success
            || result.NativeBinding is { } binding && !binding.Binds(app)
            || AppStatusEvaluator.IsStale(result, now)) return VersionRelation.Unknown;
        var installed = ComparisonVersion(app, release, result.Servicing, now);
        if (installed is null && result.Servicing is null && result.InstalledCopy is { State: InstalledCopyState.Exact } copy
            && copy.Binds(app, release) && copy.RawLocalVersion == app.InstalledVersion
            && copy.MappedInstalledVersion == app.InstalledVersion) installed = app.InstalledVersion;
        return NumericReleaseVersion.Compare(version, installed);
    }

    // A legacy bundle and the exact active bundle can advertise one shared runtime
    // update. Never merge installed identities or let an old bundle supply a target.
    public static bool SameUpdate(AppRow legacy, AppRow active, DateTimeOffset now)
    {
        if (legacy.Catalog.Latest is not { } release || active.Catalog.Latest is not { } other
            || legacy.Catalog.InstalledCopy is not { State: InstalledCopyState.DifferentCopy } mapped
            || active.Catalog.InstalledCopy is not { State: InstalledCopyState.Exact } exact
            || !mapped.Binds(legacy.Installed, release) || !exact.Binds(active.Installed, other)
            || !MayApply(active.Installed, other.SourceId, other.PackageId)
            || active.Catalog.Servicing is not null || active.Installed.IdentityEvidenceIncomplete
            || active.Installed.HasConflictingKnownChannels || active.Installed.ConflictingVersions
            || SameGuid(legacy.Installed.ProductCode, active.Installed.ProductCode)
            || active.Installed.Architecture is { } arch && arch != ArchitectureFor(other.SourceId, other.PackageId)
            || release.SourceId != other.SourceId || release.PackageId != other.PackageId
            || release.Channel != other.Channel || release.Version != other.Version
            || exact.RawLocalVersion != active.Installed.InstalledVersion
            || exact.MappedInstalledVersion != active.Installed.InstalledVersion
            || mapped.MappedInstalledVersion != exact.MappedInstalledVersion) return false;
        var floor = ComparisonVersion(legacy.Installed, release, legacy.Catalog.Servicing, now);
        return floor is not null && NumericReleaseVersion.Compare(floor, exact.MappedInstalledVersion!) == VersionRelation.Equal
            && legacy.Catalog.Servicing!.Components.All(component =>
                NumericReleaseVersion.Compare(component.InstalledVersion, floor) == VersionRelation.Equal);
    }

    private static bool Text(string? text) => text is { Length: > 0 and <= 512 };
    private static bool V14(string? version) => NumericReleaseVersion.TryParse(version, false, out var parts) && parts[0] == 14;
    private static bool SameGuid(string? left, string? right) => Guid.TryParse(left, out var first) && Guid.TryParse(right, out var second) && first == second;
}
