using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Store;
using Xunit;

namespace Upracadabra.Tests;

public sealed class DesktopReleaseTests
{
    private const string BwKey = "173a9bac-6f0d-50c4-8202-4744c69d091a";
    private const string SampleCode = "{6F59D020-8088-4D90-A5FB-5C5ACF195C56}";
    private static InstalledApp Product(string name, string publisher, string key, string version,
        string view = "64", string? installer = "exe", bool includeArp = true)
    {
        var registration = new InstalledIdentityEvidence("registry",key,name,publisher,version,"machine",view);
        var code = Guid.TryParse(key, out var guid) ? guid.ToString("B").ToUpperInvariant() : key.ToLowerInvariant();
        var arp = $@"ARP\Machine\{(view == "64" ? "X64" : "X86")}\{key}";
        return new($"product:{code}:machine",name,publisher,version,null,"machine",null,["registry"])
        {
            ProductCode = code, InstallerType = installer, CatalogPackageId = includeArp ? arp : null,
            IdentityEvidence = includeArp ? [registration, new("winget-arp",arp,name,publisher,version,"machine")] : [registration]
        };
    }
    private static InstalledApp Git => Product("Git","The Git Development Community","Git_is1","2.40.0");
    private static InstalledApp Bitwarden => Product("Bitwarden","Bitwarden Inc.",BwKey,"2025.1.0",installer:null,includeArp:false);
    private static InstalledApp Edge => Product("Microsoft Edge","Microsoft Corporation","Microsoft Edge","150.0.1000.10","32");
    private static InstalledApp PowerShell => Product("PowerShell 7.6.10.0-x64","Microsoft Corporation",SampleCode,"7.6.10.0","32");

    private sealed class Source(string body, string type = "application/json") : HttpMessageHandler
    {
        public readonly List<string> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add(request.Method + " " + request.RequestUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { RequestMessage = request, Content = new StringContent(body,Encoding.UTF8,type) });
        }
    }
    private sealed class Catalog(string? braced = null, string? bare = null) : IndependentInventoryBindingTests.EmptyCatalog
    {
        public readonly List<string?> Codes = [];
        public override Task<IReadOnlyList<string>> FindIdentityAsync(string? code,string? family,CancellationToken token)
        {
            Codes.Add(code);
            var package = code == BwKey ? bare : braced;
            return Task.FromResult<IReadOnlyList<string>>(package is null ? [] : [package]);
        }
    }

    private sealed class GitInventory : IInventoryReader
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken token)
            => Task.FromResult(new InventorySnapshot([Git], [], DateTimeOffset.UtcNow));
    }
    private sealed class StoreProbe : IStoreUpdateProvider
    {
        public int Calls;
        public void Reset(CancellationToken token = default) { }
        public Task<StoreAssessment> CheckAsync(InstalledApp app, CancellationToken token)
        {
            Calls++;
            throw new NotSupportedException();
        }
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LegacySettingsKeepTheStoreChoiceAndAlwaysCheckPublishers(bool checkStore)
    {
        var folder = Directory.CreateTempSubdirectory("scan-migration-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "scan-settings.json"),
                JsonSerializer.Serialize(new { CheckPublishers = false, CheckStore = checkStore, AtStartup = false, Animations = false }));
            var preferences = new ScanPreferences(folder.FullName);
            Assert.Equal(checkStore, preferences.Current.CheckStore);
            await ScanWithLegacyOptions(preferences);
        }
        finally { folder.Delete(true); }
    }

    private static async Task ScanWithLegacyOptions(ScanPreferences preferences)
    {
        var source = new Source(GitFeed("1","2.41.1"));
        using var client = new BoundedMetadataClient(source);
        var catalog = new Catalog();
        var resolver = new ProviderCatalogResolver(catalog, [new DesktopReleases(client)], DefaultMetadataProviders.Mappings);
        Assert.False(preferences.Current.AtStartup);
        Assert.False(preferences.Current.Animations);
        var store = new StoreProbe();
        var coordinator = new RefreshCoordinator(new GitInventory(), new StoreSupplementingResolver(resolver, store), preferences: preferences);
        await coordinator.RefreshAsync(default);
        Assert.NotEmpty(catalog.Codes);
        Assert.Single(source.Requests);
        Assert.Equal(preferences.Current.CheckStore ? 1 : 0, store.Calls);
    }

    private static async Task<AppRow> Resolve(InstalledApp app, Source source, Catalog? catalog = null)
    {
        using var client = new BoundedMetadataClient(source);
        var resolver = new ProviderCatalogResolver(catalog ?? new Catalog(),[new DesktopReleases(client)],DefaultMetadataProviders.Mappings);
        var result = await resolver.ResolveAsync(app,default);
        return AppStatusEvaluator.Evaluate(app,result,DateTimeOffset.UtcNow);
    }
    private static string Release(string repo, string tag, params string[] names) => JsonSerializer.Serialize(new
    {
        id = 73, url = $"https://api.github.com/repos/{repo}/releases/73",
        html_url = $"https://github.com/{repo}/releases/tag/{tag}", tag_name = tag, published_at = "2025-01-01T12:00:00Z",
        draft = false, prerelease = false, assets = names.Select(name => new
        {
            name, state = "uploaded", size = 250, browser_download_url = $"https://github.com/{repo}/releases/download/{tag}/{name}"
        })
    });
    private static string GitFeed(string iteration, string version) => Release("git-for-windows/git",
        "v2.41.1.windows." + iteration,$"Git-{version}-64-bit.exe",$"Git-{version}-arm64.exe");

    [Theory]
    [InlineData("1","2.41.1")]
    [InlineData("2","2.41.1.2")]
    public async Task GitWindowsIterationIsComparedUsingTheInstallerNumber(string iteration,string version)
    {
        var row = await Resolve(Git,new(GitFeed(iteration,version)));
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(version,RowPresentation.AvailableVersion(row,now));
        Assert.Equal(AppStatus.UpdateAvailable,row.Status);
        Assert.Equal("https://gitforwindows.org/",RowPresentation.GetPageUri(row,now)?.AbsoluteUri);
        Assert.False(AppUpdateEligibility.CanReview(row,now));
        Assert.False(RowPresentation.HasPageAction(row,now.AddHours(7)));
        Assert.Null(RowPresentation.GetPageUri(row with { Installed = Git with { InstalledVersion="3.0.0" } },now));
    }

    [Theory]
    [InlineData("wrong product")]
    [InlineData("future")]
    [InlineData("bad asset")]
    [InlineData("wrong iteration")]
    [InlineData("preview")]
    [InlineData("draft")]
    [InlineData("duplicate")]
    public async Task UnreliableReleaseCannotOfferAnUpdate(string reason)
    {
        var feed = GitFeed("2","2.41.1.2");
        var row = await Resolve(Git,new(reason switch
        {
            "wrong product" => feed.Replace("git-for-windows/git","someone/git"),
            "future" => feed.Replace("2025-","2099-"),
            "bad asset" => feed.Replace("https://github.com/git-for-windows/git/releases/download","https://example.org/download"),
            "wrong iteration" => GitFeed("2","2.41.1"),
            "preview" => feed.Replace("\"prerelease\":false","\"prerelease\":true"),
            "draft" => feed.Replace("\"draft\":false","\"draft\":true"),
            _ => feed.Replace("\"id\":73","\"id\":73,\"id\":74")
        }));
        Assert.Null(row.Catalog.DisplayLatest);
        Assert.False(RowPresentation.HasPageAction(row,DateTimeOffset.UtcNow));
        Assert.False(AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task RegistryAndArpEvidenceMustAgreeBeforeNetworkAccess()
    {
        var source = new Source(GitFeed("1","2.41.1"));
        var git = Git;
        foreach (var app in new[] {
            git with { Publisher="Other" }, git with { ProductCode="another_is1" }, git with { Channel="beta" },
            git with { PackageFamilyName="example" }, git with { ObservedVersions=["2.40.0","3.0.0"] },
            git with { IdentityEvidenceIncomplete=true }, git with { ConflictingVersions=true },
            git with { IdentityEvidence=[git.IdentityEvidence[0],git.IdentityEvidence[1] with { Key="ARP\\Machine\\X86\\Git_is1" }] },
            git with { IdentityEvidence=[] }, Product("Git","Other","Git_is1","2.40.0"),
            Product("Bitwarden","Bitwarden Inc.",SampleCode,"2025.1.0"), Edge with { Name="Microsoft Edge Beta" } })
            Assert.Null((await Resolve(app,source)).Catalog.DisplayLatest);
        Assert.Empty(source.Requests);
    }

    [Fact]
    public async Task BitwardenSelectsTheDesktopInstallerOnlyAndUsesFixedPage()
    {
        var web = Release("bitwarden/clients","web-v2099.1.1");
        var desktop = Release("bitwarden/clients","desktop-v2025.2.2","bit-Bitwarden-Installer-2025.2.2.exe");
        var previous = Release("bitwarden/clients","desktop-v2025.2.1","Bitwarden-Installer-2025.2.1.exe");
        var beta = Release("bitwarden/clients","desktop-v2025.3.0","Bitwarden-Installer-2025.3.0.exe")
            .Replace("\"prerelease\":false","\"prerelease\":true");
        var source = new Source($"[{web},{beta},{desktop},{previous}]");
        var row = await Resolve(Bitwarden,source);
        Assert.Equal("GET https://api.github.com/repos/bitwarden/clients/releases?per_page=10",Assert.Single(source.Requests));
        Assert.Equal("2025.2.2",row.Catalog.DisplayLatest?.Version);
        Assert.Equal("https://bitwarden.com/download/",RowPresentation.GetPageUri(row,DateTimeOffset.UtcNow)?.AbsoluteUri);
        Assert.False(AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow));
        Assert.Null((await Resolve(Bitwarden,new($"[{web},{beta}]"))).Catalog.DisplayLatest);
    }

    [Fact]
    public async Task NativeLookupUsesOnlyWitnessedGuidFormsAndRejectsCollisions()
    {
        var native = new Catalog(bare:"Bitwarden.Bitwarden");
        var result = await new CatalogResolver(native).ResolveAsync(Bitwarden,default);
        Assert.Equal([Bitwarden.ProductCode,BwKey],native.Codes);
        Assert.Equal("Bitwarden.Bitwarden",result.NativeBinding?.PackageId);
        Assert.True(result.NativeBinding?.Binds(Bitwarden));
        var conflict = new Catalog("Other.Product","Bitwarden.Bitwarden");
        Assert.Equal(CheckOutcome.Ambiguous,(await new CatalogResolver(conflict).ResolveAsync(Bitwarden,default)).Outcome);
        var bit = Release("bitwarden/clients","desktop-v2025.2.2","bit-Bitwarden-Installer-2025.2.2.exe");
        var disputed = await Resolve(Bitwarden,new($"[{bit}]"),conflict);
        Assert.True(disputed.Catalog.IdentityConflict);
        Assert.False(RowPresentation.HasPageAction(disputed,DateTimeOffset.UtcNow));
        var partial = new Catalog();
        await new CatalogResolver(partial).ResolveAsync(Bitwarden with { IdentityEvidenceIncomplete=true },default);
        Assert.Single(partial.Codes);
        var wrong = await Resolve(Git,new(GitFeed("1","2.41.1")),new Catalog("Other.Git"));
        Assert.True(wrong.Catalog.IdentityConflict);
        Assert.Null(wrong.Catalog.DisplayLatest);
        Assert.False(RowPresentation.HasPageAction(wrong,DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task BareGuidMatchWithoutNativeVersionDoesNotEraseAValidPublisherComparison()
    {
        var signed = Release("bitwarden/clients","desktop-v2025.1.0","bit-Bitwarden-Installer-2025.1.0.exe");
        var row = await Resolve(Bitwarden,new($"[{signed}]"),new Catalog(bare:"Bitwarden.Bitwarden"));
        Assert.Equal("Bitwarden.Bitwarden",row.Catalog.NativeBinding?.PackageId);
        Assert.Null(row.Catalog.Latest);
        Assert.Equal(AppStatus.NoNewerCatalogVersion,row.Status);
        Assert.Equal("No update available",RowPresentation.Status(row,DateTimeOffset.UtcNow));
        Assert.False(AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task CurrentStoreDecisionTakesPrecedenceAndFeedFailureDoesNotRemoveStoreEligibility()
    {
        var app = Product("PowerToys (Preview) x64","Microsoft Corporation",SampleCode,"0.102.3101.0","32",null,false);
        var row = await Resolve(app,new(Release("microsoft/PowerToys","v0.102.3290",
            "PowerToysSetup-0.102.3290.0-x64.exe","PowerToysSetup-0.102.3290.0-arm64.exe",
            "PowerToysUserSetup-0.102.3290.0-x64.exe","PowerToysUserSetup-0.102.3290.0-arm64.exe")));
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(AppStatus.UpdateAvailable,row.Status);
        Assert.True(RowPresentation.HasNewerObservation(row,now));
        var store = new StoreAssessment(StoreCheckOutcome.Current,StorePreferencePolicy.RuleId,"22611.1401.10.0",
            UpdatePlanningRequest.Fingerprint(app),StoreIdentityKind.DesktopProduct,PowerToysStore.Sku,SampleCode,
            app.InstalledVersion!,"machine","unknown",now,"Fixture") { CatalogSourceId=StorePreferencePolicy.StoreCatalogId };
        var current = AppStatusEvaluator.Evaluate(app,row.Catalog with { Store=store },now);
        Assert.Equal("No update available",RowPresentation.Status(current,now));
        Assert.False(RowPresentation.HasPageAction(current,now));
        Assert.False(RowPresentation.HasNewerObservation(current,now));
        var offer = AppStatusEvaluator.Evaluate(app,row.Catalog with { Store=store with { Outcome=StoreCheckOutcome.UpdateAvailable } },now);
        Assert.True(RowPresentation.OpensStore(offer,now));
        Assert.False(RowPresentation.HasVisibleAvailableVersion(offer,now));
        var offline = await Resolve(app,new("{}"));
        var pending = DesktopStorePolicy.Unverified(store,DesktopCatalogIssue.TermsRequired,"Approval needed.");
        var eligible = AppStatusEvaluator.Evaluate(app,offline.Catalog with { Store=pending },DateTimeOffset.UtcNow);
        Assert.Single(DesktopStorePolicy.Candidates(new([eligible],[],now,now,true),DateTimeOffset.UtcNow));
    }

    private static string EdgeFeed(string x64, string other) => JsonSerializer.Serialize(new object[]
    {
        new { Product="Beta", Releases=Array.Empty<object>() },
        new { Product="Stable", Releases=new[] { "arm64","x86","x64" }.Select(arch => new
        {
            Platform="Windows", Architecture=arch, ProductVersion=arch=="x64" ? x64 : other,
            PublishedTime="2025-01-01T00:00:00",ExpectedExpiryDate="2099-01-01T00:00:00"
        }) }
    });

    [Fact]
    public async Task EdgeNeedsOneStableWindowsVersionAndTreatsMajorChangesAsReferences()
    {
        var equal = await Resolve(Edge,new(EdgeFeed("150.0.1000.10","150.0.1000.10")));
        Assert.Equal(AppStatus.NoNewerCatalogVersion,equal.Status);
        Assert.Null((await Resolve(Edge,new(EdgeFeed("150.0.1000.11","150.0.1000.10")))).Catalog.DisplayLatest);
        var patch = await Resolve(Edge,new(EdgeFeed("150.0.1000.11","150.0.1000.11")));
        Assert.Equal(AppStatus.UpdateAvailable,patch.Status);
        Assert.Equal("Update guide",RowPresentation.PageActionLabel(patch));
        var local = patch with { Catalog = patch.Catalog with { LocalAppVerified = true } };
        Assert.Equal("Open Edge", RowPresentation.PageActionLabel(local));
        Assert.Equal(DetailRoute.OpenApp, AppDetailsAction.For(local, DateTimeOffset.UtcNow).Route);
        var major = await Resolve(Edge,new(EdgeFeed("160.0.0.1","160.0.0.1")));
        Assert.True(RowPresentation.IsIndependentReference(major));
        Assert.False(RowPresentation.HasNewerObservation(major,DateTimeOffset.UtcNow));
        Assert.False(AppUpdateEligibility.CanReview(major,DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task PowerShellPrefersTheInstalledLtsLineAndVirtualBoxRejectsHtml()
    {
        const string json = """{"StableReleaseTag":"v7.7.1","LTSReleaseTag":["v7.6.11"],"PreviewReleaseTag":"v7.8.0-preview.1"}""";
        var ps = await Resolve(PowerShell,new(json,"text/plain"));
        Assert.Equal("7.6.11",ps.Catalog.DisplayLatest?.Version);
        var box = Product("Oracle VirtualBox 7.2.2","Oracle and/or its affiliates",SampleCode,"7.2.2",installer:"msi");
        var row = await Resolve(box,new("7.2.4\n","text/plain"));
        Assert.Equal("7.2.4",row.Catalog.DisplayLatest?.Version);
        Assert.Equal(AppStatus.UpdateAvailable,row.Status);
        Assert.Null((await Resolve(box,new("7.2.4","text/html"))).Catalog.DisplayLatest);
        Assert.Null((await Resolve(box,new("7.2.4\nrun","text/plain"))).Catalog.DisplayLatest);
        Assert.True(RowPresentation.IsIndependentReference(await Resolve(box,new("7.3.0","text/plain"))));
    }
}
