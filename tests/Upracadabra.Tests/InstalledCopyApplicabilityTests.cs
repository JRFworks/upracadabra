using System.Globalization;
using System.Windows;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Xunit;

namespace Upracadabra.Tests;

public sealed class InstalledCopyApplicabilityTests
{
    private static InstalledApp Copy(string code = "old-copy", string raw = "8.0.6.33720") =>
        new($"ARP/Machine/X86/{code}", "Example shared runtime", "Example", raw, "x64", "machine", "", ["fixture"])
        { ProductCode = code, InstallerType = "exe" };

    [Fact]
    public async Task OlderSideBySideCopyKeepsLatestAndPageButCannotReviewAnotherCopy()
    {
        var app = Copy();
        var row = await Resolve(app, new Catalog { State = InstalledCopyState.DifferentCopy });
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        Assert.Equal("8.0.33", row.Catalog.Latest?.Version);
        Assert.Equal("8.0.6.33720", row.Installed.InstalledVersion);
        Assert.Equal("x64", row.Installed.Architecture);
        Assert.Equal("Newer release", RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.True(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
        Assert.Contains("another installed copy (8.0.32)", RowPresentation.VersionTip(row));
        Assert.Contains("another installed copy (8.0.32)", RowDetailsFormatter.Format(row));
        Assert.Contains("Native update target: unavailable", RowPresentation.VersionTip(row));
        Assert.Contains("Native update target: unavailable", RowDetailsFormatter.Format(row));
        var converter = new RowConverter();
        Assert.Equal(Visibility.Collapsed, converter.Convert(row, typeof(Visibility), "ApplyVisible", CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Visible, converter.Convert(row, typeof(Visibility), "PageActionVisible", CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task ExactNewerCopyUsesMappedVersionAndRetainsRawRegistration()
    {
        var app = Copy("new-copy", "8.0.32.12345");
        var row = await Resolve(app, new Catalog { State = InstalledCopyState.Exact, LatestVersion = "8.0.32" });
        Assert.Equal(VersionRelation.Equal, row.Catalog.Relation);
        Assert.Equal(AppStatus.NoNewerCatalogVersion, row.Status);
        Assert.Equal("8.0.32.12345", row.Installed.InstalledVersion);
        Assert.Contains("8.0.32.12345", RowDetailsFormatter.Format(row));
    }

    [Theory]
    [InlineData(InstalledCopyState.Missing)]
    [InlineData(InstalledCopyState.Ambiguous)]
    [InlineData(InstalledCopyState.Unknown)]
    [InlineData(InstalledCopyState.Failed)]
    public async Task UnresolvedTargetingRetainsLatestPageAndExplicitReason(InstalledCopyState state)
    {
        var row = await Resolve(Copy(), new Catalog { State = state });
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        Assert.Equal("8.0.33", RowPresentation.AvailableVersion(row));
        Assert.True(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
        Assert.Contains($"Target assessment: {state}", RowDetailsFormatter.Format(row));
    }

    [Fact]
    public async Task FailedTargetReadRetainsLatestMetadataAndOfficialRoute()
    {
        var row = await Resolve(Copy(), new Catalog { ThrowAssessment = true });
        Assert.Equal("8.0.33", row.Catalog.Latest?.Version);
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        Assert.True(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
        Assert.Contains("Target assessment: Failed", RowDetailsFormatter.Format(row));
    }

    [Fact]
    public async Task SequentialDifferentAppsAssessEachOriginalRegistration()
    {
        var catalog = new Catalog { State = InstalledCopyState.DifferentCopy };
        var resolver = new ProviderCatalogResolver(catalog, [], []);
        var first = Copy(); var second = Copy("terminal", "1.0") with { Name = "Example terminal" };
        var a = AppStatusEvaluator.Evaluate(first, await resolver.ResolveAsync(first, default), DateTimeOffset.UtcNow);
        catalog.State = InstalledCopyState.Exact;
        var b = AppStatusEvaluator.Evaluate(second, await resolver.ResolveAsync(second, default), DateTimeOffset.UtcNow);
        Assert.False(AppUpdateEligibility.CanReview(a, DateTimeOffset.UtcNow));
        Assert.True(AppUpdateEligibility.CanReview(b, DateTimeOffset.UtcNow));
        Assert.Equal("Example.Runtime", a.Catalog.Latest?.PackageId);
        Assert.Equal("Example.Terminal", b.Catalog.Latest?.PackageId);
        Assert.Equal(new[] { first.Identity, second.Identity }, catalog.Assessed);
    }

    [Theory]
    [InlineData("8.0.33")]
    [InlineData("unmapped-raw")]
    public async Task UnresolvedTargetingKeepsRawEvidenceWithoutAnUpdateActionWhenComparisonIsEqualOrUnknown(string raw)
    {
        var row = await Resolve(Copy(raw: raw), new Catalog { State = InstalledCopyState.Failed });
        Assert.False(RowPresentation.CanSayUpToDate(row, DateTimeOffset.UtcNow));
        Assert.False(CatalogStatusPresentation.CanSayUpToDate(row, DateTimeOffset.UtcNow));
        Assert.Equal("Check failed", RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.HasVisibleAvailableVersion(row));
        Assert.False(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
        Assert.Contains(raw, RowDetailsFormatter.Format(row));
        Assert.Contains(row.Catalog.Latest!.Version, RowDetailsFormatter.Format(row));
        Assert.Contains("https://example.invalid/runtime", RowDetailsFormatter.Format(row));
    }
    [Fact]
    public async Task AssessmentForAnotherRegistrationCannotBeReusedForThisRow()
    {
        var row = await Resolve(Copy(), new Catalog { State = InstalledCopyState.Exact, WrongBinding = true });
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        Assert.Equal(InstalledCopyState.Unknown, row.Catalog.InstalledCopy?.State);
        Assert.True(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task TargetReadBudgetExpiryRetainsAlreadyObservedLatestAndOfficialPage()
    {
        var pending = new TaskCompletionSource<InstalledCopyAssessment?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var catalog = new Catalog { PendingAssessment = pending.Task };
        var app = Copy();
        var resolver = new ProviderCatalogResolver(catalog, [], [], metadataBudget: TimeSpan.FromMilliseconds(250));
        try
        {
            var result = await resolver.ResolveAsync(app, default);
            var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
            Assert.Equal("8.0.33", result.Latest?.Version);
            Assert.Equal(InstalledCopyState.Failed, result.InstalledCopy?.State);
            Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
            Assert.True(RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
        }
        finally { pending.TrySetResult(null); }
    }

    [Theory]
    [InlineData("user", true)]
    [InlineData(null, true)]
    [InlineData("user", false)]
    [InlineData(null, false)]
    public async Task CurrentUserMsixNeedsOsProofBeforeOfferingUpdateFromUnknownNativeScope(string? scope, bool osPresent)
    {
        var app = InstalledCopyTargetingTests.Msix(scope);
        var catalog = new Catalog { InstalledCatalog = new MsixCatalog(osPresent) };
        var row = await Resolve(app, catalog);
        Assert.Equal(osPresent, AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        Assert.Equal(osPresent ? InstalledCopyState.Exact : InstalledCopyState.Missing, row.Catalog.InstalledCopy?.State);
        Assert.Equal(scope, row.Installed.Scope);
        Assert.Equal("1.2.3.4", row.Installed.InstalledVersion);
        Assert.Equal("8.0.33", row.Catalog.Latest?.Version);
        Assert.Equal(osPresent ? "Update" : "Newer release", RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.Equal(!osPresent, RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
    }
    private sealed class MsixCatalog(bool osPresent) : IInstalledCopyCatalog
    {
        public Task<InstalledCopySearch> FindLocalAsync(InstalledApp app, CancellationToken ct) => Task.FromResult(new InstalledCopySearch([InstalledCopyTargetingTests.MsixLocal]));
        public Task<InstalledCopySearch> FindScopedAsync(InstalledApp app, string source, string id, string scope, CancellationToken ct) =>
            Task.FromResult(new InstalledCopySearch([InstalledCopyTargetingTests.MsixLocal with { PackageId = id, UpdateAssessment = NativeScanFixture.Copy(app,new(source,id,"8.0.33","","unknown","unknown",null)).UpdateAssessment }]));
        public Task<IReadOnlyList<CurrentUserMsixRegistration>> FindCurrentUserMsixAsync(string family, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CurrentUserMsixRegistration>>(osPresent ? [InstalledCopyTargetingTests.OsMsix] : []);
    }

    private static async Task<AppRow> Resolve(InstalledApp app, Catalog catalog) =>
        AppStatusEvaluator.Evaluate(app, await new ProviderCatalogResolver(catalog, [], []).ResolveAsync(app, default), DateTimeOffset.UtcNow);

    private sealed class Catalog : IReadOnlyCatalog
    {
        public InstalledCopyState State { get; set; }
        public IInstalledCopyCatalog? InstalledCatalog { get; init; }
        public string LatestVersion { get; init; } = "8.0.33";
        public bool ThrowAssessment { get; init; }
        public bool WrongBinding { get; init; }
        public Task<InstalledCopyAssessment?>? PendingAssessment { get; init; }
        public List<string> Assessed { get; } = [];
        public Task<InstalledCopyAssessment?> AssessInstalledCopyAsync(InstalledApp app, string source, string id, CancellationToken ct)
        {
            Assessed.Add(app.Identity);
            if (InstalledCatalog is not null) return new Upracadabra.Platform.Windows.WinGetClient(InstalledCatalog).AssessInstalledCopyAsync(app, source, id, ct);
            if (PendingAssessment is not null) return PendingAssessment;
            if (ThrowAssessment) throw new InvalidOperationException("inert catalog failure");
            return Task.FromResult<InstalledCopyAssessment?>(new(State, WrongBinding ? "another-registration" : app.Identity, source, id, app.InstalledVersion,
                app.InstalledVersion, "8.0.32", State == InstalledCopyState.DifferentCopy
                    ? "WinGet targets another installed copy (8.0.32). Use the official page."
                    : $"Target assessment: {State}. Use the official page if targeting is unresolved.") { UpdateAssessment = State == InstalledCopyState.Exact ? NativeScanFixture.Copy(app,new(source,id,LatestVersion,"","unknown","unknown",null),mappedVersion:"8.0.32").UpdateAssessment : null });
        }
        public Task<IReadOnlyList<string>> FindIdentityAsync(string? code, string? family, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([code == "terminal" ? "Example.Terminal" : "Example.Runtime"]);
        public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source, string id, string arch, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ReleaseMetadata>>([new(source, id, LatestVersion, "", arch, "exe", null) { SourceUpdatedAt = DateTimeOffset.UtcNow }]);
        public VersionRelation CompareVersions(ReleaseMetadata release, string raw) => release.Version == raw ? VersionRelation.Equal : NumericReleaseVersion.Compare(release.Version, raw);
        public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata release, string scope, string type, CancellationToken ct) => Task.FromResult(release with { Scope = scope, IsApplicable = true });
        public Task<Uri?> GetOfficialPageAsync(ReleaseMetadata release, CancellationToken ct) => Task.FromResult<Uri?>(new("https://example.invalid/runtime"));
    }
}
