using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Xunit;

namespace Upracadabra.Tests;

public class CatalogResolverTests
{
    private static InstalledApp App => new("a", "Name", "Publisher", "1.0", "x86", "user", "", ["fixture"]) { ProductCode = "exact-product-code", InstallerType = "msi" };
    [Fact] public async Task NameOnlyNeverMatches()
    {
        var fake = new Catalog(); var result = await new CatalogResolver(fake).ResolveAsync(App with { ProductCode = null }, CancellationToken.None);
        Assert.Equal(CheckOutcome.Unmatched, result.Outcome); Assert.Equal(0, fake.IdentityCalls);
    }
    [Fact] public async Task MultipleIdentityCandidatesAreAmbiguous()
    {
        var result = await new CatalogResolver(new Catalog { Ids = ["A.App", "B.App"] }).ResolveAsync(App, CancellationToken.None);
        Assert.Equal(CheckOutcome.Ambiguous, result.Outcome); Assert.Null(result.Latest);
    }
    [Fact] public async Task KnownX86ScopeAndTypeArePreserved()
    {
        var fake = new Catalog(); var result = await new CatalogResolver(fake).ResolveAsync(App, CancellationToken.None);
        Assert.Equal("x86", result.Latest?.Architecture); Assert.Equal("user", fake.Scope); Assert.Equal("msi", fake.InstallerType); Assert.Equal(VersionRelation.Greater, result.Relation);
    }
    [Fact] public async Task UnknownArchitectureDoesNotChooseOperatingSystemArchitecture()
    {
        var fake = new Catalog(); var result = await new CatalogResolver(fake).ResolveAsync(App with { Architecture = null }, CancellationToken.None);
        Assert.Equal(0, fake.EnrichCalls); Assert.Equal("2.0", result.Latest?.Version); Assert.Equal(DownloadKind.Unavailable, result.Link.Kind);
    }
    [Fact] public async Task EnrichmentCannotReplaceTheSelectedVersion()
    {
        var fake = new Catalog { WrongVersion = true }; var result = await new CatalogResolver(fake).ResolveAsync(App, CancellationToken.None);
        Assert.Equal("2.0", result.Latest?.Version); Assert.Equal(CheckOutcome.Failed, result.Outcome); Assert.Equal(DownloadKind.Unavailable, result.Link.Kind);
    }
    [Fact] public async Task WrongInstalledScopeCannotOfferAnInstaller()
    {
        var fake = new Catalog { WrongScope = true }; var result = await new CatalogResolver(fake).ResolveAsync(App, CancellationToken.None);
        Assert.Equal(DownloadKind.Unavailable, result.Link.Kind);
    }
    [Fact] public async Task DesktopTupleCanUseExactInstalledVersionManifestEvidence()
    {
        var fake = new Catalog { Facts = new("x86", "user", "msi", "Exact product code in installed-version manifest."), Direct = true };
        var result = await new CatalogResolver(fake).ResolveAsync(App with { Architecture = null, InstallerType = null }, CancellationToken.None);
        Assert.Equal(DownloadKind.Unavailable, result.Link.Kind); Assert.Null(result.Latest?.InstallerUri); Assert.Equal("x86", result.Latest?.Architecture);
    }
    [Fact] public async Task OfficialPageDoesNotRequireInstalledArchitecture()
    {
        var fake = new Catalog { Page = new("https://example.invalid/product") };
        var result = await new CatalogResolver(fake).ResolveAsync(App with { Architecture = null }, CancellationToken.None);
        Assert.Equal(DownloadKind.OfficialPage, result.Link.Kind); Assert.Equal(0, fake.EnrichCalls);
    }
    [Fact] public async Task OfficeHubAliasCannotCompareCopilotPayloadAgainstUnrelated365ReleaseLineage()
    {
        var app = App with { Identity = "family:microsoft.microsoftofficehub_8wekyb3d8bbwe:user", ProductCode = null,
            PackageFamilyName = "Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe", InstalledVersion = "155.0.4283.45", InstallerType = "msix" };
        var result = await new CatalogResolver(new Catalog { Ids = ["Microsoft.365Copilot"] }).ResolveAsync(app, CancellationToken.None);
        Assert.Equal(CheckOutcome.Success, result.Outcome);
        Assert.False(result.CandidatesComparable);
        Assert.Null(result.Latest);
        Assert.Equal(VersionRelation.Unknown, result.Relation);
        Assert.Equal(AppStatus.UnknownVersion, AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow).Status);
    }
    private sealed class Catalog : IReadOnlyCatalog
    {
        public IReadOnlyList<string> Ids { get; init; } = ["A.App"];
        public int IdentityCalls, EnrichCalls; public string? Scope, InstallerType;
        public bool WrongVersion { get; init; }
        public bool WrongScope { get; init; }
        public InstallationFacts? Facts { get; init; }
        public Uri? Page { get; init; }
        public bool Direct { get; init; }
        public Task<InstallationFacts?> ResolveInstallationFactsAsync(InstalledApp app, IReadOnlyList<ReleaseMetadata> releases, CancellationToken ct) => Task.FromResult(Facts);
        public Task<Uri?> GetOfficialPageAsync(ReleaseMetadata release, CancellationToken ct) => Task.FromResult(Page);
        public Task<IReadOnlyList<string>> FindIdentityAsync(string? productCode, string? family, CancellationToken ct) { IdentityCalls++; return Task.FromResult(Ids); }
        public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source, string id, string arch, CancellationToken ct) => Task.FromResult<IReadOnlyList<ReleaseMetadata>>([new(source, id, "2.0", "", arch, "msi", null)]);
        public VersionRelation CompareVersions(ReleaseMetadata candidate, string version) => candidate.Version == version ? VersionRelation.Equal : VersionRelation.Greater;
        public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata candidate, string scope, string type, CancellationToken ct)
        {
            EnrichCalls++; Scope = scope; InstallerType = type;
            return Task.FromResult(candidate with { IsApplicable = true, Scope = WrongScope ? "machine" : scope, Version = WrongVersion ? "9.0" : candidate.Version,
                InstallerUri = WrongScope || WrongVersion || Direct ? new("https://example.invalid/installer.exe") : null });
        }
    }
}
