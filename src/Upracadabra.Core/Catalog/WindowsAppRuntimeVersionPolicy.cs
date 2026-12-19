using System.Text.RegularExpressions;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;

namespace Upracadabra.Core.Catalog;

/// <summary>Version comparison rules for the different Windows App Runtime release lines.</summary>
public static class WindowsAppRuntimeVersionPolicy
{
    private const string RuntimeTwo = "Microsoft.WindowsAppRuntime.2";
    private const string PublisherId = "8wekyb3d8bbwe";

    // Runtime 2 uses comparable release numbers. This key groups catalog suggestions,
    // never packages or native installer identities. The 1.x lines have different rules.
    public static (string Architecture, Version Installed)? SharedFramework(AppRow row, DateTimeOffset now)
    {
        var app = row.Installed;
        if (!string.Equals(app.PackageFamilyName, RuntimeTwo + "_" + PublisherId, StringComparison.OrdinalIgnoreCase)
            || app.InstallerType != "msix" || app.ProductCode is not null || app.Channel != ""
            || app.HasConflictingKnownChannels || app.ConflictingVersions || app.IdentityEvidenceIncomplete
            || app.IdentityEvidence is not [{ FullName: { } full } proof]
            || full.Split('_') is not [var name, var version, var arch, "", var publisher]
            || !name.Equals(RuntimeTwo, StringComparison.OrdinalIgnoreCase)
            || !publisher.Equals(PublisherId, StringComparison.OrdinalIgnoreCase)
            || arch is not ("x64" or "x86" or "arm64")
            || app.Architecture is not null && app.Architecture != arch
            || proof.Architecture is not null && proof.Architecture != arch
            || proof.Scope != (app.Scope ?? "unknown")
            || version != app.InstalledVersion || version != proof.Version
            || !Version.TryParse(version, out var installed) || installed.Major != 2 || installed.Revision < 0
            || installed.ToString() != version || installed.Minor > ushort.MaxValue
            || installed.Build > ushort.MaxValue || installed.Revision > ushort.MaxValue) return null;

        var registered = proof.Kind switch
        {
            "winget-msix" => proof.Key.Equals(@"MSIX\" + full, StringComparison.OrdinalIgnoreCase)
                && proof.Key == app.CatalogPackageId && app.Scope is null or "user",
            "msix" => proof.Key.Equals(app.PackageFamilyName, StringComparison.OrdinalIgnoreCase) && app.Scope == "user",
            _ => false
        };
        if (!registered || !HasMatchingObservation(row, arch, now)) return null;
        return (arch, installed);
    }

    private static bool HasMatchingObservation(AppRow row, string arch, DateTimeOffset now)
    {
        var catalog = row.Catalog;
        if (row.IsStale || AppStatusEvaluator.IsStale(catalog, now) || catalog.IdentityConflict
            || catalog.Confidence != MatchConfidence.High || catalog.Outcome != CheckOutcome.Success
            || !catalog.CandidatesComparable || catalog.NativeTargetProof is not null || catalog.VendorTarget is not null
            || catalog.InstalledCopy is { State: InstalledCopyState.Exact or InstalledCopyState.Failed }
            || catalog.Latest is not { SourceId: ManifestResolver.PublicSourceId, PackageId: RuntimeTwo, Channel: "" } release
            || catalog.InstalledCopy is { } copy && (!copy.Binds(row.Installed, release) || copy.UpdateAssessment is not null)
            || release.Architecture != "unknown" && release.Architecture != arch
            || !NumericReleaseVersion.TryParse(release.Version, false, out var target) || target[0] != 2
            || catalog.Relation != NumericReleaseVersion.Compare(release.Version, row.Installed.InstalledVersion))
            return false;
        return catalog.Observations is [{ Binding: { ProviderId: "winget", SourceId: ManifestResolver.PublicSourceId,
                PackageId: RuntimeTwo, IndependentIdentity: false } binding } observation]
            && binding.ReleaseChannel is null or "" && binding.Binds(row.Installed) && observation.IsFresh(now)
            && observation.Version == release.Version && observation.Relation == catalog.Relation;
    }

    public static string? RequiredSeries(InstalledApp installed)
    {
        var match = Regex.Match(installed.PackageFamilyName ?? "",
            @"\AMicrosoft\.WindowsAppRuntime\.(1\.[0-9]+)_8wekyb3d8bbwe\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static bool CanCompare(InstalledApp installed, string? version)
    {
        var series = RequiredSeries(installed);
        if (series is null) return true;
        return NumericReleaseVersion.TryParse(version, false, out var parts)
            && NumericReleaseVersion.TryParse(series, false, out var expected)
            && parts[0] == expected[0] && parts[1] == expected[1];
    }
}
