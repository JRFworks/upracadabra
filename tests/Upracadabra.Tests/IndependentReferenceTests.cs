using System.Net;
using System.Text;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Xunit;

namespace Upracadabra.Tests;

// The production adapters consume synthetic, fixed HTTP payloads. No network is used.
public sealed class IndependentReferenceTests
{
    [Theory] [InlineData("KeePassXC", "KeePassXC Team", false)] [InlineData("KeePassXC", "Other publisher", true)] [InlineData("Other product", "KeePassXC Team", true)]
    public async Task CrossKindRegistryMsiJoinControlsReferenceAndPageAuthority(string name, string publisher, bool conflict)
    {
        var app = Assert.Single(InventoryReader.Merge([IndependentInventoryBindingTests.KeePass(), IndependentInventoryBindingTests.KeePassRegistration(name, publisher)]));
        using var client = new BoundedMetadataClient(new FeedHandler());
        var result = await new ProviderCatalogResolver(new IndependentInventoryBindingTests.EmptyCatalog(), [new GitHubReleaseProvider(client)], DefaultMetadataProviders.Mappings).ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
        Assert.Equal(conflict, result.IdentityConflict);
        if (conflict) { Assert.Null(result.DisplayLatest); Assert.Null(ProviderPagePolicy.GetAction(row, DateTimeOffset.UtcNow)); Assert.Equal(AppStatus.Ambiguous, row.Status); }
        else { Assert.Equal("2.7.12", result.DisplayLatest?.Version); Assert.Equal(VersionRelation.Unknown, result.DisplayLatest?.Relation); Assert.NotNull(ProviderPagePolicy.GetAction(row, DateTimeOffset.UtcNow)); }
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task ExactNativeMappingCannotTurnProductOnlyReferenceIntoStableComparison(bool keepass)
    {
        var app = keepass ? IndependentInventoryBindingTests.KeePass() with { Channel = "" }
            : IndependentInventoryBindingTests.Firefox(false) with { ProductCode = "Mozilla Firefox 128.10.0 (x64 en-US)", Channel = "" };
        var package = keepass ? "KeePassXCTeam.KeePassXC" : "Mozilla.Firefox";
        using var client = new BoundedMetadataClient(new FeedHandler());
        var resolver = new ProviderCatalogResolver(new MatchingCatalog(package), [new MozillaReleaseProvider(client), new GitHubReleaseProvider(client)], DefaultMetadataProviders.Mappings);
        var result = await resolver.ResolveAfterSourceFailureAsync(app, default);
        var vendor = Assert.Single(result.Observations, x => x.Binding.ProviderId != "winget");
        Assert.Equal(VersionRelation.Unknown, vendor.Relation);
        Assert.False(vendor.Binding.ComparisonSupported);
        Assert.Equal(package, result.NativeBinding?.PackageId);
        Assert.Null(result.Latest); Assert.Equal(CheckOutcome.Failed, result.Outcome);
    }
    private sealed class MatchingCatalog(string package) : IndependentInventoryBindingTests.EmptyCatalog
    { public override Task<IReadOnlyList<string>> FindIdentityAsync(string? code, string? family, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([package]); }
    [Theory] [InlineData("128.10.0", VersionRelation.Equal, AppStatus.UnknownVersion)] [InlineData("130.0", VersionRelation.Greater, AppStatus.UpdateAvailable)]
    public async Task NewerStableReferenceStaysVisibleAlongsideLaggingNativeTarget(string nativeVersion, VersionRelation nativeRelation, AppStatus status)
    {
        var app = IndependentInventoryBindingTests.Firefox(false) with { ProductCode = "Mozilla Firefox 128.10.0 (x64 en-US)", Channel = "" };
        using var client = new BoundedMetadataClient(new FeedHandler());
        var result = await new ProviderCatalogResolver(new ReleaseCatalog(nativeVersion), [new MozillaReleaseProvider(client)], DefaultMetadataProviders.Mappings).ResolveAsync(app, default);
        Assert.Equal(nativeVersion, result.Latest?.Version); Assert.Equal(nativeRelation, result.Relation);
        Assert.Equal("141.0", result.DisplayLatest?.Version); Assert.Equal(VersionRelation.Unknown, result.DisplayLatest?.Relation);
        var row = NativeScanFixture.Available(AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow)); Assert.Equal(status, row.Status);
        Assert.Equal(nativeRelation == VersionRelation.Greater, Upracadabra.Core.AppUpdates.AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
    }
    private sealed class ReleaseCatalog(string version) : IndependentInventoryBindingTests.EmptyCatalog
    {
        public override Task<IReadOnlyList<string>> FindIdentityAsync(string? code, string? family, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>(["Mozilla.Firefox"]);
        public override Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source, string id, string architecture, CancellationToken token) => Task.FromResult<IReadOnlyList<ReleaseMetadata>>([new(source, id, version, "", "unknown", "exe", null)]);
        public override VersionRelation CompareVersions(ReleaseMetadata release, string installed) => NumericReleaseVersion.Compare(release.Version, installed);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task FirefoxEsrComparesButReleaseBetaOnlyProvidesStableReference(bool esr)
    {
        var app = IndependentInventoryBindingTests.Firefox(esr);
        using var client = new BoundedMetadataClient(new FeedHandler());
        var resolver = new ProviderCatalogResolver(new IndependentInventoryBindingTests.EmptyCatalog(), [new MozillaReleaseProvider(client)], DefaultMetadataProviders.Mappings);
        var result = await resolver.ResolveAsync(app, default); var display = result.DisplayLatest!;
        Assert.Equal(esr ? "140.2.0esr" : "141.0", display.Version);
        Assert.Equal(esr ? VersionRelation.Greater : VersionRelation.Unknown, display.Relation);
        Assert.Equal(esr, display.Binding.ComparisonSupported); Assert.Null(display.Binding.Channel);
        Assert.Null(result.Latest); Assert.Equal(VersionRelation.Unknown, result.Relation); Assert.Equal(MatchConfidence.None, result.Confidence);
        Assert.NotNull(ProviderPagePolicy.GetAction(AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow), DateTimeOffset.UtcNow));
    }
    [Fact] public async Task KeePassSnapshotVersionIsOnlyAStableReferenceInAdapterAndResolver()
    {
        var app = IndependentInventoryBindingTests.KeePass(); var proof = IndependentIdentityRules.Resolve(app).Proof!;
        using var client = new BoundedMetadataClient(new FeedHandler()); var provider = new GitHubReleaseProvider(client);
        var mapping = DefaultMetadataProviders.Mappings.Single(x => x.NativePackageId == proof.NativePackageId);
        var binding = IndependentIdentityRules.Bind(app, proof, mapping);
        var direct = await provider.ObserveAsync(binding, app.InstalledVersion, default);
        Assert.Equal(VersionRelation.Unknown, direct.Relation);
        var result = await new ProviderCatalogResolver(new IndependentInventoryBindingTests.EmptyCatalog(), [provider], DefaultMetadataProviders.Mappings).ResolveAsync(app, default);
        Assert.Equal("2.7.12", result.DisplayLatest?.Version); Assert.Equal(VersionRelation.Unknown, result.DisplayLatest?.Relation);
        Assert.Equal(AppStatus.UnknownVersion, AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow).Status);
    }
    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("8")] [InlineData("8.7.9.1.2")]
    [InlineData("version 8.7")] [InlineData("8,7")] [InlineData("٨.٧")] [InlineData("8.7\n")]
    public async Task MalformedRawVersionKeepsProductReferenceButNeverComparable(string? raw)
    {
        var app = IndependentInventoryBindingTests.Notepad(raw);
        var result = await IndependentInventoryBindingTests.Resolver().ResolveAsync(app, default);
        Assert.Equal("9.0", result.DisplayLatest?.Version); Assert.Equal(VersionRelation.Unknown, result.DisplayLatest?.Relation);
        Assert.Equal(raw, result.DisplayLatest?.Binding.InstalledVersion);
    }
    [Fact] public void WitnessFromAnotherCopyAndConflictingChannelFailClosed()
    {
        var app = IndependentInventoryBindingTests.Notepad();
        Assert.True(IndependentIdentityRules.Resolve(app with { Identity = "registry:machine:64:other-key" }).Ambiguous);
        Assert.True(IndependentIdentityRules.Resolve(app with { Channel = "beta" }).Ambiguous);
        Assert.True(IndependentIdentityRules.Resolve(IndependentInventoryBindingTests.Firefox(true) with { Channel = "beta" }).Ambiguous);
    }
    [Fact] public void CurrentUserMsixIssuerIsPreservedButNoProductionRuleIsGuessed()
    {
        var app = new InstalledApp("family:synthetic:user", "Notepad++", "Notepad++ Team", "8.7.9.0", "x64", "user", null, ["synthetic"])
            { PackageFamilyName = "synthetic", IdentityEvidence = [new("msix", "synthetic", "Notepad++", "Notepad++ Team", "8.7.9.0", "user", PublisherIdentity: "CN=Synthetic issuer")] };
        Assert.Null(IndependentIdentityRules.Resolve(app).Proof);
        Assert.Equal("CN=Synthetic issuer", app.IdentityEvidence[0].PublisherIdentity);
    }
    private sealed class FeedHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var payload = request.RequestUri!.Host == "product-details.mozilla.org"
                ? """{"LATEST_FIREFOX_VERSION":"141.0","FIREFOX_ESR":"140.2.0esr"}"""
                : """{"id":123,"url":"https://api.github.com/repos/keepassxreboot/keepassxc/releases/123","html_url":"https://github.com/keepassxreboot/keepassxc/releases/tag/2.7.12","tag_name":"2.7.12","draft":false,"prerelease":false,"published_at":"2020-01-01T00:00:00Z"}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(payload, Encoding.UTF8, "application/json") });
        }
    }
}
