using Microsoft.Management.Deployment;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Platform.Windows.AppUpdates;
using Windows.System;
using Xunit;

namespace Upracadabra.Tests;

// These run managed production policies with inert copied facts. They do not emulate
// the native COM selector or establish any real package's installer applicability.
public sealed class Task11SelectionTests
{
    private static InstalledApp App => new("fixture-major-copy", "Fixture editor", "Fixture publisher", "2.0.9", "x64", "machine", "", ["Synthetic exact registration"])
        { ProductCode = "fixture_is1", InstallerType = "inno" };
    private static ReleaseMetadata Release(string version, string channel = "") => new(ManifestResolver.PublicSourceId, "Fixture.Editor", version, channel, "unknown", "unknown", null)
        { Scope = "unknown", SourceUpdatedAt = DateTimeOffset.UtcNow };

    [Theory]
    [InlineData("2.0.30", "2.0.9", VersionRelation.Greater)]
    [InlineData("2.0.9", "2.0.30", VersionRelation.Less)]
    [InlineData("2.0.30", "2.0.30.0", VersionRelation.Equal)]
    [InlineData("2.0.30.0", "2.0.30", VersionRelation.Equal)]
    public void ProductionNumericComparisonUsesComponentsAndTrailingZeroEquality(string release, string installed, VersionRelation expected)
        => Assert.Equal(expected, NumericReleaseVersion.Compare(release, installed));

    public static IEnumerable<object[]> Permutations()
    {
        var versions = new[] { "2.0.9", "2.0.30", "2.0.30.0" };
        foreach (var a in versions) foreach (var b in versions.Where(v => v != a))
            yield return new object[] { new[] { a, b, versions.Single(v => v != a && v != b) } };
    }
    [Theory] [MemberData(nameof(Permutations))]
    public async Task UnsortedRealSelectionAndResolverAgreeOnNumericGreatestAcrossPermutations(string[] order)
    {
        var candidates = order.Select(v => Release(v)).ToArray();
        var greatest = VersionSelection.Greatest(candidates, "", (release, version) => NumericReleaseVersion.Compare(release.Version, version));
        Assert.NotNull(greatest); Assert.Equal(VersionRelation.Equal, NumericReleaseVersion.Compare(greatest.Version, "2.0.30"));
        var result = await new CatalogResolver(new Catalog(candidates)).ResolveAsync(App with { InstalledVersion = "2.0.30" }, default);
        Assert.Equal(greatest.Version, result.Latest!.Version); Assert.Equal(VersionRelation.Equal, result.Relation);
        var row = AppStatusEvaluator.Evaluate(App with { InstalledVersion = "2.0.30" }, result, DateTimeOffset.UtcNow);
        Assert.Equal(AppStatus.NoNewerCatalogVersion, row.Status); Assert.False(RowPresentation.HasNewerObservation(row)); Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
    }

    [Theory] [InlineData(null)] [InlineData("")] [InlineData("stable")] [InlineData("beta")]
    public async Task ExactKnownDefaultAndNullChannelsRemainDistinctThroughResolver(string? channel)
    {
        var candidates = new[] { Release("99.0", "beta"), Release("2.0.30", ""), Release("3.0", "stable") };
        var result = await new CatalogResolver(new Catalog(candidates)).ResolveAsync(App with { Channel = channel }, default);
        if (channel is null) { Assert.Null(result.Latest); Assert.False(result.CandidatesComparable); }
        else { Assert.Equal(channel, result.Latest!.Channel); Assert.Equal(channel switch { "beta" => "99.0", "stable" => "3.0", _ => "2.0.30" }, result.Latest.Version); }
        var binding = result.NativeBinding!; Assert.True(binding.Binds(App with { Channel = channel })); Assert.False(binding.Binds(App with { Channel = channel == "beta" ? "" : "beta" }));
        var separateBeta = Release("99.0", "beta") with { PackageId = "Fixture.Editor.Beta" };
        Assert.Equal("2.0.30", VersionSelection.Greatest([Release("2.0.30"), separateBeta], "", (r, v) => NumericReleaseVersion.Compare(r.Version, v))!.Version);
        Assert.Null(VersionSelection.Greatest([Release("2.0.30"), separateBeta with { Channel = "" }], "", (r, v) => NumericReleaseVersion.Compare(r.Version, v)));
    }

    [Fact]
    public async Task OrdinaryMajorUpdateAndLowerInstalledAwareTargetRemainEligibleWithoutCompatibilityGuess()
    {
        var app = App; var greatest = Release("10.0");
        var result = await new CatalogResolver(new Catalog([Release("4.0"), greatest, Release("3.0")], selected: "4.0", available: true)).ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
        Assert.Equal("10.0", row.Catalog.Latest!.Version); Assert.True(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        Assert.Equal("4.0", RowPresentation.AvailableVersion(row)); Assert.Equal("Update", RowPresentation.NativeActionLabel(row));
        Assert.Equal("Catalog latest: 10.0", RowPresentation.SecondaryVersion(row));
        var goal = new UpdateProductGoal("Fixture.Editor", "10.0", "", ReleaseAuthority.CommunityCatalog) { VersionKind = UpdateVersionKind.NativePackage };
        Assert.Null(new CompatibilityDecisionPolicy().Assess(row, goal, null, [], DateTimeOffset.UtcNow));
    }

    [Theory] [InlineData("machine", PackageInstallScope.SystemOrUnknown)] [InlineData("user", PackageInstallScope.UserOrUnknown)]
    public async Task UnknownManifestScopeKeepsProductionOptionsAndExactBoundManagedEligibility(string scope, PackageInstallScope expected)
    {
        var app = App with { Scope = scope }; var target = Release("4.0");
        var options = new Options(); NativeUpdateOptions.Configure(options, scope);
        Assert.Equal(expected, options.PackageInstallScope); Assert.Equal(PackageInstallerType.Unknown, options.InstallerType); Assert.Empty(options.AllowedArchitectures);
        Assert.False(options.Force); Assert.False(options.AllowHashMismatch); Assert.False(options.AllowUpgradeToUnknownVersion);
        var result = await new CatalogResolver(new Catalog([target], "4.0", true)).ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
        var targeting = new CopyCatalog(app, result.InstalledCopy!.UpdateAssessment!);
        var assessed = await new InstalledCopyTargeting(targeting).AssessAsync(app, target.SourceId, target.PackageId, default);
        Assert.Equal(InstalledCopyState.Exact, assessed.State); Assert.Equal(scope, targeting.RequestedScope);
        row = row with { Catalog = row.Catalog with { InstalledCopy = assessed } };
        targeting.NativeScope = scope == "machine" ? "user" : "machine";
        Assert.Equal(InstalledCopyState.Unknown, (await new InstalledCopyTargeting(targeting).AssessAsync(app, target.SourceId, target.PackageId, default)).State);
        Assert.Equal("unknown", row.Catalog.Latest!.Scope); Assert.Equal(scope, row.Catalog.InstalledCopy!.UpdateAssessment!.Scope);
        Assert.True(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow)); Assert.Equal("4.0", RowPresentation.AvailableVersion(row));
        foreach (var changed in new[] { app with { ProductCode = "another-copy" }, app with { Scope = scope == "machine" ? "user" : "machine" }, app with { InstalledVersion = "2.0.9.12345" } })
            Assert.False(AppUpdateEligibility.CanReview(row with { Installed = changed }, DateTimeOffset.UtcNow));
        var copy = row.Catalog.InstalledCopy;
        Assert.False(AppUpdateEligibility.CanReview(row with { Catalog = row.Catalog with { InstalledCopy = copy with { MappedInstalledVersion = "other" } } }, DateTimeOffset.UtcNow));
    }

    [Theory] [InlineData(false)] [InlineData(null)]
    public async Task CatalogDefaultWithoutAffirmativeNativeAvailabilityRemainsPageReference(bool? available)
    {
        var target = Release("4.0") with { InstallerType = "wix", IsApplicable = true };
        var result = await new ProviderCatalogResolver(new Catalog([target], "4.0", available), [], []).ResolveAsync(App, default);
        var row = AppStatusEvaluator.Evaluate(App, result, DateTimeOffset.UtcNow);
        Assert.Equal("4.0", row.Catalog.InstalledCopy!.UpdateAssessment!.DefaultRelease!.Version);
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow)); Assert.True(RowPresentation.HasNewerObservation(row));
        Assert.Equal("Newer release", RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.Equal(new Uri("https://example.test/editor/"), result.Link.Uri); Assert.Contains("catalog version is a reference", result.Link.Reason);
        Assert.True(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
        Assert.Equal(result.Link.Uri, RowPresentation.GetPageAction(row, DateTimeOffset.UtcNow)!.Page);
        Assert.False(NativeUpdatePolicy.MatchesPinAwareTarget(target, false, target));
    }

    [Theory] [InlineData("exe")] [InlineData("inno")]
    public void ExeToMsiCannotAcquireSuccessorAuthorityByNameOrCatalogIdentity(string installerType)
    {
        const string family = "{11111111-2222-3333-4444-555555555555}";
        const string next = "{4EF7967E-A6AE-4EA6-80F8-448F03B4C0B4}";
        var app = App with { InstallerType = installerType }; var target = Release("4.0") with { Scope = "machine" };
        var row = AppStatusEvaluator.Evaluate(app, new(MatchConfidence.High, CheckOutcome.Success, target, VersionRelation.Greater, DateTimeOffset.UtcNow, "Catalog correlation alone"), DateTimeOffset.UtcNow);
        var before = new MsiUpgradeIdentity(app.ProductCode!, family, app.Name, app.Publisher!, app.InstalledVersion!, "x64", "machine");
        var current = new MsiUpgradeIdentity(next, family, app.Name, app.Publisher!, "4.0", "x64", "machine");
        var after = new NativeSuccessorObservation(target.SourceId, target.PackageId, next, new("4.0", "", "machine", "x64", "wix", true), current, 1, 1, false, false, VersionRelation.Equal, VersionRelation.Greater);
        Assert.False(AppUpdateGuards.InstallerTypesCompatible(installerType, "wix"));
        Assert.False(NativeSuccessorPolicy.Verify(row, before, after));
        Assert.False(NativeSuccessorPolicy.Verify(row, null, after));
        Assert.False(NativeSuccessorPolicy.Verify(row, before, after with { OriginalRegistrationPresent = true, RelatedInstalledProducts = 2 }));
        // Even a GUID-shaped EXE identity cannot become an MSI family proof by relabelling it.
        var guidApp = app with { ProductCode = "{52413A09-ACA4-4371-A35E-8BB58BC2E13A}" };
        Assert.False(NativeSuccessorPolicy.Verify(row with { Installed = guidApp }, before with { ProductCode = guidApp.ProductCode }, after));
    }

    private sealed class Catalog(IReadOnlyList<ReleaseMetadata> candidates, string? selected = null, bool? available = false) : IReadOnlyCatalog
    {
        public Task<IReadOnlyList<string>> FindIdentityAsync(string? code, string? family, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(["Fixture.Editor"]);
        public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source, string id, string architecture, CancellationToken ct) => Task.FromResult(candidates);
        public VersionRelation CompareVersions(ReleaseMetadata release, string installed) => NumericReleaseVersion.Compare(release.Version, installed);
        public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata release, string scope, string type, CancellationToken ct) => Task.FromResult(release);
        public Task<Uri?> GetOfficialPageAsync(ReleaseMetadata release, CancellationToken ct) => Task.FromResult<Uri?>(new("https://example.test/editor/"));
        public Task<InstalledCopyAssessment?> AssessInstalledCopyAsync(InstalledApp app, string source, string id, CancellationToken ct)
        {
            var greatest = VersionSelection.Greatest(candidates, app.Channel, CompareVersions)!;
            var copy = NativeScanFixture.Copy(app, greatest, selected);
            return Task.FromResult<InstalledCopyAssessment?>(copy with { UpdateAssessment = copy.UpdateAssessment! with { IsUpdateAvailable = available } });
        }
    }
    private sealed class CopyCatalog(InstalledApp app, InstalledUpdateAssessment assessment) : IInstalledCopyCatalog
    {
        public string NativeScope = "unknown"; public string? RequestedScope;
        public Task<InstalledCopySearch> FindLocalAsync(InstalledApp installed, CancellationToken ct) => Task.FromResult(new InstalledCopySearch(
            [new("ARP", app.InstalledVersion!, app.Channel!, app.Scope!, app.InstallerType!, [app.ProductCode!], [])]));
        public Task<InstalledCopySearch> FindScopedAsync(InstalledApp installed, string source, string id, string scope, CancellationToken ct)
        {
            RequestedScope = scope;
            return Task.FromResult(new InstalledCopySearch([new(id, app.InstalledVersion!, app.Channel!, NativeScope, app.InstallerType!, [app.ProductCode!], []) { UpdateAssessment = assessment }]));
        }
    }    private sealed class Options : INativeUpdateOptions
    {
        public IList<ProcessorArchitecture> AllowedArchitectures { get; } = new List<ProcessorArchitecture>();
        public PackageInstallerType InstallerType { get; set; }
        public PackageInstallScope PackageInstallScope { get; set; }
        public PackageInstallMode PackageInstallMode { get; set; }
        public bool AcceptPackageAgreements { get; set; }
        public bool Force { get; set; }
        public bool AllowHashMismatch { get; set; }
        public bool AllowUpgradeToUnknownVersion { get; set; }
        public bool BypassIsStoreClientBlockedPolicyCheck { get; set; }
        public bool SkipDependencies { get; set; }
    }
}
