using System.Net;
using System.Net.Http;
using System.Text;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Xunit;

namespace Upracadabra.Tests;

public sealed class AdobeReleasesTests
{
    private const string Lightroom = "https://helpx.adobe.com/lightroom/desktop/introduction/release-notes.html";
    private static InstalledApp Product(string name = "Adobe Lightroom", string code = "LRCC_10_0_1", string version = "10.0.1") =>
        new("registry:machine:32:" + code, name, "Adobe Inc.", version, null, "machine", null, ["registry"])
        {
            ProductCode = code.ToLowerInvariant(), InstallerType = "exe",
            IdentityEvidence = [new("registry", code, name, "Adobe Inc.", version, "machine", "32")]
        };

    private sealed class Source(string html) : HttpMessageHandler
    {
        public int Calls;
        public Uri? Uri;
        public string? Language;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Uri = request.RequestUri;
            Language = request.Headers.AcceptLanguage.FirstOrDefault()?.Value;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { RequestMessage = request, Content = new StringContent(html, Encoding.UTF8, "text/html") });
        }
    }

    private static string Notes(string headings, string endpoint = Lightroom, string title = "Adobe Lightroom desktop") =>
        $"""
        <html><link rel="canonical" href="{endpoint}"/>
        <meta name="lastModifiedDate" content="{DateTime.UtcNow:yyyy-MM-dd}T00:00:00.000Z"/>
        <h1 class="page-title">{title} release notes</h1>
        {headings}
        </html>
        """;
    private static async Task<AppRow> Resolve(InstalledApp app, Source source)
    {
        using var client = new BoundedMetadataClient(source);
        var resolver = new ProviderCatalogResolver(new IndependentInventoryBindingTests.EmptyCatalog(), [new AdobeReleases(client)], []);
        return AppStatusEvaluator.Evaluate(app, await resolver.ResolveAsync(app, default), DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task GetsOnlyPublicNotesForInstalledMajorWithoutGrantingAnInstall()
    {
        var source = new Source(Notes("""
            <h2>April 2025 (version 11.0)</h2>
            <h2>March 2025 (version 10.1)</h2>
            <h2>February 2025 (version 10.0)</h2>
            <script>"<h2>June 2025 (version 10.99)</h2>"</script>
            <!-- <h2>June 2025 (version 10.8)</h2> -->
            <a href="https://example.org/setup.exe">Download 10.9</a>
            """));
        var row = await Resolve(Product(), source);
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(1, source.Calls);
        Assert.Equal(Lightroom, source.Uri?.AbsoluteUri);
        Assert.Equal("en-US", source.Language);
        Assert.Equal("10.1", RowPresentation.AvailableVersion(row, now));
        Assert.Equal(Lightroom, row.Catalog.DisplayLatest?.OfficialPage?.AbsoluteUri);
        Assert.Equal(AppStatus.UpdateAvailable, row.Status);
        Assert.False(AppUpdateEligibility.CanReview(row, now));
        Assert.True(RowPresentation.UsesCreativeCloud(row, now));
        Assert.Equal("Open Creative Cloud", RowPresentation.PageActionLabel(row, now));
        Assert.False(RowPresentation.UsesCreativeCloud(row with { IsStale = true }, now));
        Assert.False(RowPresentation.UsesCreativeCloud(row with { Catalog = row.Catalog with { IdentityConflict = true } }, now));
        Assert.False(RowPresentation.UsesCreativeCloud(row, now.AddHours(25)));
    }

    [Theory]
    [InlineData("wrong page")]
    [InlineData("other product")]
    [InlineData("wrong major")]
    [InlineData("invalid version")]
    [InlineData("truncated")]
    [InlineData("undated")]
    public async Task RejectedPageLeavesOnlyCreativeCloud(string error)
    {
        var body = Notes("<h2>May 2025 (version 10.1)</h2>");
        var source = new Source(error switch
        {
            "wrong page" => body.Replace(Lightroom, "https://example.org/"),
            "other product" => body.Replace("Lightroom", "Photoshop"),
            "wrong major" => body.Replace("10.1", "11.1"),
            "invalid version" => body.Replace("10.1", "10.01"),
            "truncated" => body.Replace("</html>", ""),
            _ => body.Replace("lastModifiedDate", "notADate")
        });
        var row = await Resolve(Product(), source);
        Assert.Null(row.Catalog.DisplayLatest);
        Assert.True(RowPresentation.UsesCreativeCloud(row, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.HasNewerObservation(row, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task NeverComparesBetaToStableAndRejectsConflictingIdentity()
    {
        var source = new Source(Notes("<h2>March 2025 (version 28.8)</h2>"));
        var beta = await Resolve(Product("Adobe Photoshop (Beta)", "PHSPBETA_28_2","28.2.0.3777"), source);
        Assert.True(RowPresentation.UsesCreativeCloud(beta, DateTimeOffset.UtcNow));
        Assert.Null(beta.Catalog.DisplayLatest);
        var product = Product();
        foreach (var untrusted in new[] {
            product with { Publisher = "Unknown" }, product with { ProductCode = "ILST_10_0_1" },
            product with { IdentityEvidenceIncomplete = true }, product with { ConflictingVersions = true },
            product with { ObservedChannels = ["beta"] }, product with { InstalledVersion = "10.2" },
            product with { IdentityEvidence = [product.IdentityEvidence[0] with { View = "64" }] } })
        {
            Assert.Null(AdobeReleases.ProductCode(untrusted));
            Assert.False(RowPresentation.UsesCreativeCloud(await Resolve(untrusted, source), DateTimeOffset.UtcNow));
        }
        Assert.Equal(0, source.Calls);
    }

    [Theory]
    [InlineData("1527c705-839a-4832-9118-54d4Bd6a0c89","cw5n1h2txyewy","CN=Microsoft Windows, O=Microsoft Corporation, L=Redmond, S=Washington, C=US","Windows File Picker")]
    [InlineData("AdobeAcrobatDCCoreApp","33qsgwvbcw8mw","CN=Adobe Inc., OU=Acrobat DC, O=Adobe Inc., C=US","Adobe Acrobat integration")]
    public void PackageNamesRequireMatchingFamilyPublisherAndVersion(string name, string suffix, string publisher, string title)
    {
        var key = name + "_" + suffix;
        var witness = new InstalledIdentityEvidence("msix",key,name,"","1.0.0.0","user",
            PublisherIdentity: publisher, FullName: name + "_1.0.0.0_neutral__" + suffix);
        var app = new InstalledApp("msix:" + key,name,"","1.0.0.0",null,"user",null,["msix"])
        { InstallerType="msix", PackageFamilyName=key.ToLowerInvariant(), IdentityEvidence=[witness] };
        Assert.Equal(title, InstalledComponent.Identify(app)?.Title);
        var now = DateTimeOffset.UtcNow;
        var row = new AppRow(app, new(MatchConfidence.None, CheckOutcome.Unmatched, null,
            VersionRelation.Unknown, now, "fixture"), AppStatus.Unmatched, false);
        var action = AppDetailsAction.For(row, now);
        if (title == "Windows File Picker")
        {
            Assert.Equal("Windows Update", action.Label);
            Assert.Null(action.Page);
        }
        Assert.NotEqual("Windows Update", AppDetailsAction.For(row with { IsStale = true }, now).Label);
        Assert.NotEqual("Windows Update", AppDetailsAction.For(row with
            { Installed = app with { IdentityEvidenceIncomplete = true } }, now).Label);
        Assert.Null(InstalledComponent.Identify(app with { InstalledVersion = "2.0.0.0" }));
        Assert.Null(InstalledComponent.Identify(app with { PackageFamilyName = "different" }));
        Assert.Null(InstalledComponent.Identify(app with { IdentityEvidence = [witness with { PublisherIdentity = "unknown" }] }));
        Assert.Null(InstalledComponent.Identify(app with { IdentityEvidenceIncomplete = true }));
    }
}
