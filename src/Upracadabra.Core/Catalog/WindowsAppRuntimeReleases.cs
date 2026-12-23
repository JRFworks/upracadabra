using Upracadabra.Core.Providers;
using Upracadabra.Core.Store;

namespace Upracadabra.Core.Catalog;

// The framework's package build is not the SDK version. These are exact
// stable release pairs, not a rule for interpreting unknown build numbers.
// Sources: https://github.com/microsoft/WindowsAppSDK/wiki/WinAppSDK-Released-Artifacts
// For missing cells and later releases use Microsoft's NuGet package
// tools/MSIX/win10-*/MSIX.inventory (Microsoft.WindowsAppSDK, or
// Microsoft.WindowsAppSDK.Runtime for 1.8), checking all three architectures.
// Use the framework line only, not Main, DDLM or Singleton.
public static class WindowsAppRuntimeReleases
{
    private static readonly Dictionary<string, string> Releases = new(StringComparer.Ordinal)
    {
        ["0.319.455.0"] = "1.0.0",
        ["1.440.209.0"] = "1.0.1",
        ["2.460.358.0"] = "1.0.2",
        ["3.469.1654.0"] = "1.0.3",
        ["4.528.1755.0"] = "1.0.4",
        ["1000.516.2156.0"] = "1.1.0",
        ["1001.524.1918.0"] = "1.1.1",
        ["1002.543.1943.0"] = "1.1.2",
        ["1003.565.600.0"] = "1.1.3",
        ["1004.584.2120.0"] = "1.1.4",
        ["1005.616.1651.0"] = "1.1.5",
        ["2000.677.1750.0"] = "1.2.0",
        ["2000.684.1510.0"] = "1.2.1",
        ["2000.707.2303.0"] = "1.2.2",
        ["2000.747.1945.0"] = "1.2.3",
        ["2000.777.2143.0"] = "1.2.4",
        ["2000.802.31.0"] = "1.2.5",
        ["3000.820.152.0"] = "1.3.0",
        ["3000.851.1712.0"] = "1.3.1",
        ["3000.882.2207.0"] = "1.3.2",
        ["3000.934.1904.0"] = "1.3.3",
        ["4000.964.11.0"] = "1.4.0",
        ["4000.986.611.0"] = "1.4.1",
        ["4000.1010.1349.0"] = "1.4.2",
        ["4000.1049.117.0"] = "1.4.3",
        ["4000.1082.2259.0"] = "1.4.4",
        ["4000.1136.2333.0"] = "1.4.5",
        ["4000.1227.1637.0"] = "1.4.6",
        ["4000.1309.2056.0"] = "1.4.7",
        ["5001.58.448.0"] = "1.5.0",
        ["5001.70.1338.0"] = "1.5.1",
        ["5001.95.533.0"] = "1.5.2",
        ["5001.119.156.0"] = "1.5.3",
        ["5001.159.55.0"] = "1.5.4",
        ["5001.178.1908.0"] = "1.5.5",
        ["5001.214.1843.0"] = "1.5.6",
        ["5001.275.500.0"] = "1.5.7",
        ["5001.311.2039.0"] = "1.5.8",
        ["5001.373.1736.0"] = "1.5.9",
        ["6000.242.101.0"] = "1.6.0",
        ["6000.266.2241.0"] = "1.6.1",
        ["6000.311.13.0"] = "1.6.2",
        ["6000.318.2304.0"] = "1.6.3",
        ["6000.373.1641.0"] = "1.6.4",
        ["6000.401.2352.0"] = "1.6.5",
        ["6000.424.1611.0"] = "1.6.6",
        ["6000.457.2140.0"] = "1.6.7",
        ["6000.486.517.0"] = "1.6.8",
        ["6000.519.329.0"] = "1.6.9",
        ["7000.435.154.0"] = "1.7.0",
        ["7000.456.1632.0"] = "1.7.1",
        ["7000.498.2246.0"] = "1.7.2",
        ["7000.522.1444.0"] = "1.7.3",
        ["7000.617.2103.0"] = "1.7.4",
        ["7000.652.1806.0"] = "1.7.5",
        ["7000.676.1651.0"] = "1.7.6",
        ["7000.744.1258.0"] = "1.7.7",
        ["7000.770.750.0"] = "1.7.8",
        ["7000.785.2325.0"] = "1.7.9",
        ["8000.616.304.0"] = "1.8.0",
        ["8000.625.330.0"] = "1.8.1",
        ["8000.642.119.0"] = "1.8.2",
        ["8000.675.1142.0"] = "1.8.3",
        ["8000.731.1532.0"] = "1.8.4",
        ["8000.770.947.0"] = "1.8.5",
        ["8000.806.2252.0"] = "1.8.6",
        ["8000.836.2153.0"] = "1.8.7",
        ["8000.859.21.0"] = "1.8.8",
        ["8000.879.2017.0"] = "1.8.9",
        ["8000.921.1539.0"] = "1.8.10",
        ["8000.946.1701.0"] = "1.8.11",
        ["8000.994.2142.0"] = "1.8.12",
    };

    // This only explains an existing installation in All apps. Never feed a
    // translated version into WinGet, create an offer or change a target.
    public static void DescribeInstalled(AppRow[] rows, DateTimeOffset now)
    {
        var groups = from index in Enumerable.Range(0, rows.Length)
                     let match = Match(rows[index], now)
                     where match.HasValue
                     group (Index: index, Release: match.Value.Release)
                        by (match.Value.Architecture, rows[index].Installed.Scope, match.Value.Target);
        foreach (var group in groups)
        {
            // If the exact target isn't installed, leave the comparison
            // unresolved. A match for another architecture is insufficient.
            if (group.Count(entry => entry.Release == group.Key.Target) != 1) continue;
            foreach (var (index, release) in group)
            {
                if (release > group.Key.Target) continue;
                rows[index] = rows[index] with
                {
                    FrameworkRelease = release.ToString(),
                    SharedRuntimeReason = release == group.Key.Target ? null :
                        $"Version {group.Key.Target} ({group.Key.Architecture}) is installed. Windows keeps this earlier version for apps that use it."
                };
            }
        }
    }

    private static (string Architecture, Version Release, Version Target)? Match(AppRow row, DateTimeOffset now)
    {
        var app = row.Installed;
        var catalog = row.Catalog;
        if (row is not { Status: AppStatus.UnknownVersion, IsStale: false, FollowUp: PreviousUpdate.None } ||
            catalog is not { Confidence: MatchConfidence.High, Outcome: CheckOutcome.Success,
                IdentityConflict: false, CandidatesComparable: false, Relation: VersionRelation.Unknown,
                VendorTarget: null, NativeTargetProof: null, DisplayLatest: null,
                Latest: { SourceId: ManifestResolver.PublicSourceId, Channel: "" } latest } ||
            AppStatusEvaluator.IsStale(catalog, now) || StorePreferencePolicy.GetOpinion(row, now) != StoreCheckOutcome.Unknown ||
            catalog.Store is { Outcome: StoreCheckOutcome.Failed } ||
            WindowsAppRuntimeVersionPolicy.RequiredSeries(app) is not { } series ||
            latest.PackageId != "Microsoft.WindowsAppRuntime." + series ||
            app is not { InstallerType: "msix", ProductCode: null, Channel: "", InstalledVersion: { } build,
                HasConflictingKnownChannels: false, ConflictingVersions: false, IdentityEvidenceIncomplete: false,
                IdentityEvidence: [{ Kind: "winget-msix", FullName: { } full } proof] } ||
            app.Scope is not (null or "user") || proof.Scope != (app.Scope ?? "unknown") ||
            proof.Version != build || proof.Key != app.CatalogPackageId ||
            !proof.Key.Equals(@"MSIX\" + full, StringComparison.OrdinalIgnoreCase) ||
            full.Split('_') is not [var name, var version, var arch, "", "8wekyb3d8bbwe"] ||
            name != latest.PackageId || version != build || arch is not ("x64" or "x86" or "arm64") ||
            app.Architecture is not null && app.Architecture != arch ||
            proof.Architecture is not null && proof.Architecture != arch ||
            latest.Architecture != "unknown" && latest.Architecture != arch ||
            !Releases.TryGetValue(build, out var mapped) || !mapped.StartsWith(series + ".", StringComparison.Ordinal) ||
            !latest.Version.StartsWith(series + ".", StringComparison.Ordinal) || !Releases.ContainsValue(latest.Version))
            return null;

        if (catalog.InstalledCopy is not { State: InstalledCopyState.Missing or InstalledCopyState.Ambiguous or InstalledCopyState.Unknown,
                UpdateAssessment: null, MappedInstalledVersion: null, RawLocalVersion: null } copy || !copy.Binds(app, latest) ||
            catalog.Observations is not [{ State: ObservationState.Fresh, Relation: VersionRelation.Unknown,
                Binding: { ProviderId: "winget", SourceId: ManifestResolver.PublicSourceId,
                    IndependentIdentity: false, BindIdentityEvidence: true } binding } observation] ||
            !observation.IsFresh(now) || observation.Version != latest.Version || binding.PackageId != latest.PackageId ||
            binding.ReleaseChannel is not (null or "") || !binding.Binds(app) ||
            catalog.NativeBinding is not { } native || native.ProviderId != binding.ProviderId ||
            native.PackageId != binding.PackageId || native.SourceId != binding.SourceId || !native.Binds(app))
            return null;
        return (arch, Version.Parse(mapped), Version.Parse(latest.Version));
    }
}
