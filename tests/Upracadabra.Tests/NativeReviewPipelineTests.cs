using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Xunit;

namespace Upracadabra.Tests;

public sealed class NativeReviewPipelineTests
{
    [Theory]
    [InlineData("x86", "exe", "inno")]
    [InlineData("arm64", "exe", "nullsoft")]
    [InlineData("x64", "msi", "wix")]
    public async Task GenericExactTypeRejectionStillReachesInstalledAwarePreparation(string architecture, string installedType, string updateType)
    {
        var installed = Installed(architecture, installedType);
        var catalog = new GenericPreviewCatalog(updateType);
        var result = await new CatalogResolver(catalog).ResolveAsync(installed, CancellationToken.None);
        Assert.Equal(installedType, catalog.RequestedType);
        Assert.Equal(architecture, catalog.RequestedArchitecture);
        Assert.Equal("user", catalog.RequestedScope);
        Assert.False(result.Latest!.IsApplicable);
        Assert.True(AppUpdateGuards.InstallerTypesCompatible(installedType, updateType));
        var row = AppStatusEvaluator.Evaluate(installed, result, result.CheckedAt);
        Assert.Equal(AppStatus.UpdateAvailable, row.Status);
        var backend = new ReviewOnlyBackend();
        var review = await new AppUpdateCoordinator(backend).PrepareAsync(row, null, CancellationToken.None);
        Assert.Equal(1, backend.PrepareCalls);
        Assert.Equal(installed, review.Row.Installed);
        Assert.Equal("Example.App", review.Row.Catalog.Latest!.PackageId);
        Assert.Equal("2.0", review.Row.Catalog.Latest.Version);
        Assert.Equal(NativeSelectionMode.NativeInstalledAwareV1, review.SelectionMode);
        Assert.Equal("unknown", review.Row.Catalog.Latest.InstallerType);
    }

    [Theory]
    [InlineData("architecture")]
    [InlineData("scope")]
    [InlineData("technology")]
    public async Task GenericVariantCannotOverrideIndependentInstalledFacts(string preview)
    {
        var installed = Installed("x64", "exe");
        var result = await new CatalogResolver(new GenericPreviewCatalog("exe", preview)).ResolveAsync(installed, CancellationToken.None);
        Assert.True(result.Latest!.IsApplicable);
        Assert.Equal(preview == "architecture" ? "neutral" : "x64", result.Latest.Architecture);
        Assert.Equal(preview == "scope" ? "machine" : "unknown", result.Latest.Scope);
        Assert.Equal(preview == "technology" ? "msi" : "unknown", result.Latest.InstallerType);
        var row = AppStatusEvaluator.Evaluate(installed, result, result.CheckedAt);
        var backend = new ReviewOnlyBackend();
        var review = await new AppUpdateCoordinator(backend).PrepareAsync(row, null, CancellationToken.None);
        Assert.Equal(1, backend.PrepareCalls);
        Assert.Equal(installed, review.Row.Installed);
        Assert.Equal("user", review.Row.Catalog.Latest!.Scope);
        Assert.Equal("unknown", review.Row.Catalog.Latest.Architecture);
        Assert.Equal("unknown", review.Row.Catalog.Latest.InstallerType);
    }

    [Fact]
    public async Task UnsupportedIndependentInstalledTechnologyCannotReachPreparation()
    {
        var installed = Installed("x64", "zip");
        var result = await new CatalogResolver(new GenericPreviewCatalog("zip")).ResolveAsync(installed, CancellationToken.None);
        var row = AppStatusEvaluator.Evaluate(installed, result, result.CheckedAt);
        var backend = new ReviewOnlyBackend();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new AppUpdateCoordinator(backend).PrepareAsync(row, null, CancellationToken.None));
        Assert.Equal(0, backend.PrepareCalls);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("package")]
    [InlineData("channel")]
    [InlineData("ambiguous")]
    [InlineData("stale")]
    public async Task GenericPreviewCannotBypassIdentityOrFreshnessGates(string failure)
    {
        var installed = Installed("x86", "exe");
        var result = await new CatalogResolver(new GenericPreviewCatalog("inno", failure)).ResolveAsync(installed, CancellationToken.None);
        if (failure == "stale") result = result with { CheckedAt = result.CheckedAt.AddDays(-2) };
        var row = AppStatusEvaluator.Evaluate(installed, result, DateTimeOffset.UtcNow);
        var backend = new ReviewOnlyBackend();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new AppUpdateCoordinator(backend).PrepareAsync(row, null, CancellationToken.None));
        Assert.Equal(0, backend.PrepareCalls);
    }

    private static InstalledApp Installed(string architecture, string type) =>
        new("product:fixture:user", "Example", "Publisher", "1.0", architecture, "user", "", ["fixture"])
        { ProductCode = "fixture", InstallerType = type };

    // Models WinGet's generic inspector with an exact installer-type override:
    // an inno-only release rejects Exe, while native update compatibility accepts it.
    private sealed class GenericPreviewCatalog(string updateType, string? failure = null) : IReadOnlyCatalog
    {
        public string? RequestedType, RequestedScope, RequestedArchitecture;
        // This fixture pairs the adverse generic preview with a separately affirmative native scan.
        public Task<InstalledCopyAssessment?> AssessInstalledCopyAsync(InstalledApp app,string source,string id,CancellationToken ct)
            => Task.FromResult<InstalledCopyAssessment?>(NativeScanFixture.Copy(app,new(source,id,"2.0","","unknown","unknown",null)));
        public Task<IReadOnlyList<string>> FindIdentityAsync(string? productCode, string? family, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>(failure == "ambiguous" ? ["Example.App", "Other.App"] : ["Example.App"]);
        public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source, string id, string arch, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ReleaseMetadata>>([new(failure == "source" ? "other" : source,
                failure == "package" ? "Other.App" : id, "2.0", failure == "channel" ? "beta" : "", arch, "unknown", null)]);
        public VersionRelation CompareVersions(ReleaseMetadata candidate, string version) => candidate.Version == version ? VersionRelation.Equal : VersionRelation.Greater;
        public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata candidate, string scope, string type, CancellationToken ct)
        {
            RequestedArchitecture = candidate.Architecture; RequestedScope = scope; RequestedType = type;
            return Task.FromResult(candidate with { IsApplicable = type == updateType,
                Architecture = failure == "architecture" ? "neutral" : candidate.Architecture,
                Scope = failure == "scope" ? "machine" : candidate.Scope,
                InstallerType = failure == "technology" ? "msi" : candidate.InstallerType });
        }
    }

    private sealed class ReviewOnlyBackend : IAppUpdateBackend
    {
        public int PrepareCalls;
        public Task<AppUpdateReview> PrepareAsync(AppRow row, IReadOnlyList<UpdateAgreement>? terms, CancellationToken ct)
        {
            PrepareCalls++;
            var nativeRow = row with { Catalog = row.Catalog with { Latest = NativeUpdatePolicy.ForNativeSelection(row.Catalog.Latest!, row.Installed.Scope!) } };
            return Task.FromResult(new AppUpdateReview(nativeRow, "Publisher", [], [], false, DateTimeOffset.UtcNow)
            { SelectionMode = NativeSelectionMode.NativeInstalledAwareV1 });
        }
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken ct) =>
            throw new InvalidOperationException("This fixture must never execute an update.");
    }
}
