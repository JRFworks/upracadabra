using System.Net;
using System.Net.Http;
using System.Text;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Upracadabra.Platform.Windows;
using Xunit;

namespace Upracadabra.Tests;

public sealed partial class WindowsPublisherTests
{
    private const string Channel = "12345678-1234-4234-8234-123456789abc";
    private const string Cdn = "http://officecdn.microsoft.com/pr/" + Channel;
    private const string Current = """
        {"name":"Current","baseUrl":"http://officecdn.microsoft.com/pr/12345678-1234-4234-8234-123456789abc",
         "updates":[{"legacyVersion":"16.0.5000.100","build":"5000.100"}],"latestUpdateVersion":"16.0.5000.100"}
        """;
    private const string Python = """
        {"schema":1,"id":"pythoncore-3.12-64","company":"PythonCore","tag":"3.12-64",
         "sort-version":"3.12.8","executable":".\\python.exe","url":"https://example.invalid/inert"}
        """;
    private static InstalledApp Registration(string name, string publisher, string version, string key)
    {
        var arp = @"ARP\Machine\X64\" + key;
        return new("product:" + key, name, publisher, version, null, "machine", null, ["registry"])
        {
            ProductCode = key.ToLowerInvariant(), InstallerType = "exe", CatalogPackageId = arp,
            IdentityEvidence = [new("registry", key, name, publisher, version, "machine", "64"),
                new("winget-arp", arp, name, publisher, version, "machine")]
        };
    }
    private static InstalledApp Runtime => Registration("Python 3.12.7 (64-bit)", "Python Software Foundation",
        "3.12.7150.0", "{CAFE0000-1111-4222-8333-ABCDEF000000}");
    private static InstalledApp Office => Registration("Microsoft 365 Apps for business - en-us",
        "Microsoft Corporation", "16.0.4000.100", "O365BusinessRetail - en-us");

    private sealed class Feed(string body, string mediaType = "application/json") : HttpMessageHandler
    {
        public List<Uri> Visits = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Visits.Add(request.RequestUri!);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { RequestMessage = request, Content = new StringContent(body, Encoding.UTF8, mediaType) });
        }
    }

    private static ProviderCatalogResolver Resolver(BoundedMetadataClient http, Func<string,string,string?>? channel = null)
        => new(new IndependentInventoryBindingTests.EmptyCatalog(), [new WindowsPublisherReleases(http, channel)], []);

    [Theory]
    [InlineData(false, "3.12-64")]
    [InlineData(true, "click-to-run")]
    public async Task PublisherChannelsSurviveRestartWithoutGrantingAuthority(bool office, string channel)
    {
        var app = office ? Office : Runtime;
        using var http = new BoundedMetadataClient(new Feed(office ? "[" + Current + "]" : "{\"versions\":[" + Python + "]}"));
        var result = await Resolver(http, (_, _) => Channel).ResolveAsync(app, default);
        var now = DateTimeOffset.UtcNow;
        var row = AppStatusEvaluator.Evaluate(app, result, now);
        Assert.Equal(channel, row.Catalog.DisplayLatest!.Binding.ReleaseChannel);
        var directory = Directory.CreateTempSubdirectory("publisher-cache-");
        try
        {
            var cache = new SnapshotCache(directory.FullName);
            await cache.SaveAsync(new([row], ["Other source unavailable"], now, now, false), default);
            var saved = Assert.Single(Assert.IsType<AppSnapshot>(await cache.LoadAsync(default)).Rows);
            Assert.Null(cache.LastLoadIssue);
            Assert.True(saved.IsStale);
            Assert.Equal(ObservationState.Stale, saved.Catalog.DisplayLatest!.State);
            Assert.Equal(channel, saved.Catalog.DisplayLatest.Binding.ReleaseChannel);
            Assert.Null(ProviderPagePolicy.GetAction(saved, now));
            Assert.Empty(saved.Catalog.OfficialPageActions);
            Assert.False(AppUpdateEligibility.CanReview(saved, now));

            foreach (var invalid in new[] { "stable", "3.12-32", "3.13-64", office ? "3.12-64" : "click-to-run" })
            {
                var bad = row.Catalog.DisplayLatest with { Binding = row.Catalog.DisplayLatest.Binding with { ReleaseChannel = invalid } };
                await cache.SaveAsync(new([row with { Catalog = row.Catalog with { DisplayLatest = bad } }], [], now, now, true), default);
                Assert.Null(await cache.LoadAsync(default));
                Assert.NotNull(cache.LastLoadIssue);
            }
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task PythonUsesVisiblePatchAndStableVariantWithoutFollowingPayloadLinks()
    {
        string extras = Python.Replace("3.12-64", "3.12t-64").Replace("3.12.8", "3.12.20") + "," +
            Python.Replace("3.12-64", "3.15-dev-64").Replace("3.12.8", "3.15.0a1");
        var feed = new Feed("{\"versions\":[" + extras + "," + Python + "]}");
        using var client = new BoundedMetadataClient(feed);
        var app = Runtime;
        var result = await Resolver(client).ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
        Assert.Equal(AppStatus.UpdateAvailable, row.Status);
        Assert.Equal("3.12.7", RowPresentation.InstalledVersion(row));
        Assert.Equal("3.12.8", RowPresentation.AvailableVersion(row));
        var expected = new Uri("https://www.python.org/downloads/release/python-3128/");
        Assert.Equal(expected, RowPresentation.GetPageUri(row, DateTimeOffset.UtcNow));
        var action = AppDetailsAction.For(row, DateTimeOffset.UtcNow);
        Assert.Equal(DetailRoute.Page, action.Route);
        Assert.Equal(expected, action.Page);
        Assert.Contains("Release page", action.Label);
        Assert.Null(RowPresentation.GetPageUri(row with { IsStale = true }, DateTimeOffset.UtcNow));
        Assert.Null(RowPresentation.GetPageUri(row with { Installed = app with { Scope = "user" } }, DateTimeOffset.UtcNow));
        var summary = RowDetailsFormatter.NextStep(row, DateTimeOffset.UtcNow);
        Assert.Contains("WinGet couldn’t verify an update for Python 3.12.7", summary);
        Assert.Contains("python.org", summary);
        Assert.Contains("3.12.8", summary);
        Assert.DoesNotContain("3.12.7150", summary);
        Assert.Contains(summary, RowDetailsFormatter.Summary(row, DateTimeOffset.UtcNow));
        Assert.Contains("Windows installer (64-bit)", summary);
        Assert.DoesNotContain("publisher’s site", summary);
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        Assert.Equal("https://www.python.org/ftp/python/index-windows.json", Assert.Single(feed.Visits).AbsoluteUri);
    }

    [Fact]
    public void PythonNativeDisplayUsesThePatchOnlyForTheBoundSeriesAndKeepsTheRegistration()
    {
        var app = Runtime;
        var native = new ProviderBinding("winget", ManifestResolver.PublicSourceId, "Python.Python.3.12", app.Channel,
            app.Identity, app.Scope, app.Architecture, app.ProductCode, app.PackageFamilyName)
        {
            BindIdentityEvidence = true, IdentityEvidence = app.IdentityEvidence, InstalledVersion = app.InstalledVersion,
            InstalledPublisher = app.Publisher, InstalledName = app.Name
        };
        var catalog = new CatalogResult(MatchConfidence.High, CheckOutcome.Success, null, VersionRelation.Equal,
            DateTimeOffset.UtcNow, "test") { NativeBinding = native };
        var row = new AppRow(app, catalog, AppStatus.NoNewerCatalogVersion, false);
        Assert.Equal("3.12.7", RowPresentation.InstalledVersion(row));
        Assert.Equal("3.12.7150.0", row.Installed.InstalledVersion);
        foreach (var other in new[] { native with { PackageId = "Python.Python.3.13" }, native with { SourceId = "unreviewed" },
            native with { InstalledVersion = "3.12.7150.1" }, native with { Scope = "user" } })
            Assert.Equal(app.InstalledVersion, RowPresentation.InstalledVersion(row with { Catalog = catalog with { NativeBinding = other } }));
        Assert.Equal(app.InstalledVersion, RowPresentation.InstalledVersion(row with { Installed = app with { ConflictingVersions = true } }));
    }

    [Theory]
    [InlineData("32", "32-bit", "x86")]
    [InlineData("arm64", "ARM64", "arm64")]
    public async Task PythonGuideNamesTheWindowsInstallerForThisVariant(string variant, string label, string arch)
    {
        var payload = Python.Replace("3.12-64", "3.12-" + variant);
        var feed = new Feed("{\"versions\":[" + payload + "]}");
        using var client = new BoundedMetadataClient(feed);
        var app = Registration($"Python 3.12.7 ({label})", Runtime.Publisher, Runtime.InstalledVersion!,
            Runtime.ProductCode!) with { Architecture = arch };
        var result = await Resolver(client).ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
        Assert.Contains($"Windows installer ({label})", RowDetailsFormatter.NextStep(row, DateTimeOffset.UtcNow));
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task PythonIgnoresPreviewsConflictingKeysAndDifferentSeries()
    {
        var feed = new Feed("{\"versions\":[" + Python.Replace("3.12", "3.13") + "]}");
        using var client = new BoundedMetadataClient(feed);
        var resolver = Resolver(client);
        Assert.Null(WindowsPublisherReleases.PythonVersion("Python 3.12.7 (64-bit)", "3.12.7121.0"));
        foreach (var app in new[] { Runtime with { ProductCode = null }, Runtime with { ConflictingVersions = true },
            Runtime with { Architecture = "arm64" }, Runtime with { IdentityEvidenceIncomplete = true },
            Runtime with { Publisher = "Other" }, Runtime with { Channel = "beta" } })
            Assert.Null((await resolver.ResolveAsync(app,default)).DisplayLatest);
        Assert.Empty(feed.Visits);
        Assert.Null((await resolver.ResolveAsync(Runtime, default)).DisplayLatest);
        Assert.Single(feed.Visits);
    }

    [Fact]
    public async Task OneOfficeUpdateRetainsEveryProductAndDoesNotCreateAnExecutablePlan()
    {
        var feed = new Feed("[" + Current + "]");
        using var client = new BoundedMetadataClient(feed);
        var resolver = Resolver(client, (_, _) => Channel);
        var visio = Registration("Microsoft Visio - en-us", "Microsoft Corporation", "16.0.4000.100",
            "VisioProRetail - en-us");
        var products = new[] { Office, visio };
        var rows = await Task.WhenAll(products.Select(async app =>
            AppStatusEvaluator.Evaluate(app, await resolver.ResolveAsync(app, default), DateTimeOffset.UtcNow)));
        Assert.All(rows, r => Assert.Equal(AppStatus.UpdateAvailable, r.Status));
        Assert.Single(feed.Visits);
        var vm = new MainWindowViewModel(new RefreshCoordinator(new Inventory(), resolver));
        vm.SetSnapshot(new(rows, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true));
        Assert.Equal(2, vm.TotalCount);
        Assert.Empty(vm.AutomaticUpdateQueue);
        Assert.Equal(2, Assert.Single(vm.DetectedUpdates).OfficeProducts.Count);
        vm.SearchText = "Visio";
        Assert.Single(vm.VisibleApps);
        Assert.Contains("Update Now", RowDetailsFormatter.NextStep(Assert.Single(vm.DetectedUpdates), DateTimeOffset.UtcNow));
        Assert.Equal(WindowsPublisherReleases.OfficeGuide,
            RowPresentation.GetPageUri(Assert.Single(vm.DetectedUpdates), DateTimeOffset.UtcNow));
    }

    private sealed class Inventory : IInventoryReader
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken token) => throw new NotSupportedException();
    }

    [Fact]
    public async Task NoConfirmedOfficeChannelOrChangedChannelMeansNoComparison()
    {
        var feed = new Feed("[" + Current + "]");
        using var client = new BoundedMetadataClient(feed);
        Assert.Null((await Resolver(client).ResolveAsync(Office, default)).DisplayLatest);
        Assert.Empty(feed.Visits);
        int calls = 0;
        var changing = Resolver(client, (_, _) => ++calls == 1 ? Channel : null);
        Assert.Null((await changing.ResolveAsync(Office, default)).DisplayLatest);
        Assert.Single(feed.Visits);
    }

    [Theory]
    [InlineData("UpdatePath", "custom")]
    [InlineData("UpdatesEnabled", "0")]
    [InlineData("OfficeMgmtCOM", "1")]
    [InlineData("UpdateChannelChanged", "True")]
    [InlineData("TargetVersion", "16.0.4000.100")]
    [InlineData("UpdateChannel", "http://example.invalid/pr/12345678-1234-4234-8234-123456789abc")]
    [InlineData("ProductReleaseIds", "another product")]
    [InlineData("VersionToReport", "16.0.4001.100")]
    public void OfficeRequiresCurrentLocalConfiguration(string key, string wrong)
    {
        var data = new Dictionary<string,string>
        {
            ["CDNBaseUrl"] = Cdn, ["UpdateChannel"] = Cdn, ["ProductReleaseIds"] = "O365BusinessRetail",
            ["UpdatesEnabled"] = "True", ["VersionToReport"] = Office.InstalledVersion!
        };
        string? Check() => OfficeReleaseChannel.Confirm(Office.ProductCode!, Office.InstalledVersion!, k => data.GetValueOrDefault(k));
        Assert.Equal(Channel, Check());
        data[key] = wrong;
        Assert.Null(Check());
    }

    [Fact]
    public async Task ConflictingOrMalformedPublisherMetadataIsNotAnOffer()
    {
        foreach (var body in new[] { "[" + Current + "," + Current + "]", "[" + Current.Replace("\"5000.100\"", "\"42\"") + "]",
            "[" + Current.Replace("\"Current\"", "\"CurrentPreview\"") + "]", "[{\"unexpected\":true}]", "truncated" })
        {
            using var client = new BoundedMetadataClient(new Feed(body));
            var result = await Resolver(client, (_, _) => Channel).ResolveAsync(Office, default);
            Assert.Null(result.DisplayLatest);
            Assert.Empty(result.OfficialPageActions);
        }
    }
}
