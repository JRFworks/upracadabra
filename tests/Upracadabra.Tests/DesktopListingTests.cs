using System.Text;
using System.Text.Json;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Upracadabra.Platform.Windows;
using Xunit;
using static Upracadabra.Core.Providers.WindowsPublisherReleases;

namespace Upracadabra.Tests;

public sealed partial class WindowsPublisherTests
{
    private const string SampleCode = "{00000001-BEEF-4123-9001-000000000002}";
    private const string NvidiaButton = """
        <a class="cmp-teaser__action-link nv-teaser-button  " target="_self" href="https://us.download.nvidia.com/nvapp/client/11.1.2.32/x64/NVIDIA_app_v11.1.2.32_x64.exe">Windows</a>
        """;
    private const string NvidiaHtml = """
        <html><head><title>Download NVIDIA App for Gamers and Creators | NVIDIA</title>
        <link rel="canonical" href="https://www.nvidia.com/en-us/software/nvidia-app/"/></head>
        <body>
        """ + NvidiaButton + "</body></html>";
    private const string HistoryRow = """
        <tr><td>Stable</td><td>18.2.3</td><td>January 6, 2026</td>
        <td><a href="https://download.visualstudio.microsoft.com/download/pr/00000000-1111-4111-8111-111111111111/abcd/vs_BuildTools.exe" data-linktype="external">Build Tools</a></td><td>1111.2</td></tr>
        """;
    private const string HistoryHtml = """
        <html><head><link rel="canonical" href="https://learn.microsoft.com/en-us/visualstudio/releases/2026/release-history" /></head>
        <body><strong>Visual Studio Release History</strong>
        """ + HistoryRow + "</body></html>";

    private static string SdkRow(string line, int revision) => $"""
        <tr>
        <td><strong>Windows SDK for Windows 11 (10.0.{line}.{revision})</strong> <br> April 2025 <br> <a href="release-notes#build-100{line}{revision}" data-linktype="relative-path">Release notes</a></td>
        <td><a href="https://go.microsoft.com/fwlink/?linkid=123" data-linktype="external">Installer</a> <br> <a href="//go.microsoft.com/fwlink/?linkid=456" data-linktype="external">ISO</a></td>
        </tr>
        """;
    private static string SdkHtml => $"""
        <html><head><title>Windows SDK downloads - Windows apps | Microsoft Learn</title>
        <link rel="canonical" href="https://learn.microsoft.com/en-us/windows/apps/windows-sdk/downloads" /></head>
        <body><h2 id="windows-11--28000-versions">Windows 11 — 28000 versions</h2>
        <table><tr><th>Release</th></tr>{SdkRow("28000", 4444)}</table>
        <h2 id="windows-11--26100-versions">Windows 11 — 26100 versions</h2>
        <table><tr><th>Release</th></tr>{SdkRow("26100", 2222)}{SdkRow("26100", 1111)}</table>
        <h2 id="preview-releases">Preview releases</h2><table>{SdkRow("26100", 5555)}</table>
        </body></html>
        """;

    private static InstalledApp ListingApp(string id)
    {
        if (id == Resolve) return Registration("DaVinci Resolve", "Blackmagic Design", "19.1.02003", SampleCode)
            with { InstallerType = "msi" };
        if (id == NvidiaApp) return Registration("NVIDIA App 11.1.2.10", "NVIDIA Corporation", "11.1.2.10", SampleCode + "_Display.NvApp");
        if (id == GHub) return Registration("Logitech G HUB", "Logitech", "2024.3.111", SampleCode);
        var app = id == WindowsSdk
            ? Registration("Windows Software Development Kit - Windows 10.0.26100.1111", "Microsoft Corporation", "10.1.26100.1111", SampleCode)
            : Registration("Visual Studio Build Tools 2026", "Microsoft Corporation", "18.2.1", "abcdef01");
        var arp = @"ARP\Machine\X86\" + app.IdentityEvidence[0].Key;
        return app with { CatalogPackageId = arp, IdentityEvidence =
            [app.IdentityEvidence[0] with { View = "32" }, app.IdentityEvidence[1] with { Key = arp }] };
    }

    private static object Entry(bool studio, int patch, int build, int major = 19, int beta = 255)
    {
        var title = (studio ? "DaVinci Resolve Studio " : "DaVinci Resolve ") + $"{major}.1.{patch}";
        var id = Guid.NewGuid().ToString("N");
        var windows = new { releaseId = id, downloadTitle = title, product = studio ? "davinci-resolve-studio" : "davinci-resolve",
            major, minor = 1, releaseNum = patch, buildNum = build, beta };
        return new { id, name = title + " Update", numericDate = 1700000000000L, type = "Product Release",
            typeDisplay = "Software Update", urls = new { Windows = new[] { windows } } };
    }

    private static string Combined(params object[] more) => JsonSerializer.Serialize(new
    {
        downloads = new object[] { Entry(true, 2, 3), Entry(false, 2, 3), Entry(true, 4, 5), Entry(false, 4, 5) }.Concat(more)
    });

    private static string Hub(bool draft = false, string windows = "webos=windows-Windows-11", string? date = null) =>
        JsonSerializer.Serialize(new
        {
            page = 1, sort_by = "created_at", sort_order = "desc",
            articles = new object[] {
                new { label_names = new[] { "webos=mac" }, title = "Other platform" },
                new { label_names = new[] { "websoftware=01M904DJQSPSPDXN7M5ZJEMPZ7", "webcontent=productdownload", "webos=windows-Windows-10", windows },
                    id = 123, title = "Logitech G HUB", locale = "en-us", draft,
                    html_url = "https://support.logi.com/hc/en-us/articles/123-Logitech-G-HUB",
                    body = "<b><span>Software Version: </span></b>2025.4.222</li><li><b><span>Last Update: </span></b>" +
                        (date ?? DateTime.UtcNow.AddDays(-2).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) +
                        "</li><li><b><span>OS: </span></b>Windows 10, Windows 11</li>" }
            }
        });

    private static async Task<string?> ReadVersion(string id, string payload, string? raw = null)
    {
        var app = raw is null ? ListingApp(id) : Registration("DaVinci Resolve", "Blackmagic Design", raw, SampleCode)
            with { InstallerType = "msi" };
        var feed = new Feed(payload, id is NvidiaApp or BuildTools or WindowsSdk ? "text/html" : "application/json");
        using var http = new BoundedMetadataClient(feed, maxBytes: 1048576);
        var catalog = await ListingsResolver(http, (_, _) => true).ResolveAsync(app, default);
        if (catalog.DisplayLatest?.Version is null) Assert.Empty(catalog.OfficialPageActions);
        return catalog.DisplayLatest?.Version;
    }
    private static ProviderCatalogResolver ListingsResolver(BoundedMetadataClient http, Func<string, string, bool>? stable = null)
        => new(new IndependentInventoryBindingTests.EmptyCatalog(), [new WindowsPublisherReleases(http, stableBuildTools: stable)], []);

    [Theory]
    [InlineData(NvidiaApp, "11.1.2.32", "www.nvidia.com", "NVIDIA site")]
    [InlineData(GHub, "2025.4.222", "support.logi.com", "Logitech site")]
    [InlineData(WindowsSdk, "10.0.26100.2222", "learn.microsoft.com", "Downloads")]
    [InlineData(BuildTools, "18.2.3", "learn.microsoft.com", "Update guide")]
    [InlineData(Resolve, "19.1.4", "www.blackmagicdesign.com", "Downloads")]
    public async Task ListingsGiveOnlyFixedPublisherActionsForTheExactProduct(string id, string version, string host, string label)
    {
        var app = ListingApp(id);
        var feed = new Feed(id switch { NvidiaApp => NvidiaHtml, GHub => Hub(), BuildTools => HistoryHtml, WindowsSdk => SdkHtml, _ => Combined() },
            id is NvidiaApp or BuildTools or WindowsSdk ? "text/html" : "application/json");
        using var client = new BoundedMetadataClient(feed);
        var catalog = await ListingsResolver(client, (_, _) => true).ResolveAsync(app, default);
        var now = DateTimeOffset.UtcNow;
        var row = AppStatusEvaluator.Evaluate(app, catalog, now);
        var url = Assert.Single(feed.Visits);
        Assert.Equal(host, url.Host);
        Assert.DoesNotContain(app.ProductCode!, url.AbsoluteUri, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(app.InstalledVersion!, url.AbsoluteUri);
        Assert.Equal(AppStatus.UpdateAvailable, row.Status);
        Assert.Equal(id, catalog.DisplayLatest?.Binding.PackageId);
        Assert.Equal(version, RowPresentation.AvailableVersion(row, now));
        Assert.Equal(label, RowPresentation.PageActionLabel(row, now));
        var action = AppDetailsAction.For(row with { Catalog = catalog with { LocalAppVerified = true } }, now);
        Assert.Equal(id is Resolve or GHub ? DetailRoute.OpenApp : DetailRoute.Page, action.Route);
        if (id == GHub) Assert.Equal("Open G HUB", action.Label);
        var page = RowPresentation.GetPageUri(row, now);
        Assert.Equal(host, page?.Host);
        Assert.False(page!.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        Assert.False(AppUpdateEligibility.CanReview(row, now));
        Assert.Null(catalog.NativeBinding);
        Assert.Null(RowPresentation.GetPageUri(row with { IsStale = true }, now));
        Assert.Null(RowPresentation.GetPageUri(row with { Installed = app with { Scope = "user" } }, now));
        if (id == Resolve)
        {
            Assert.Equal("19.1.2", RowPresentation.InstalledVersion(row));
            Assert.Equal("19.1.02003", row.Installed.InstalledVersion);
            Assert.Contains("Back up", RowDetailsFormatter.NextStep(row, now));
        }
        if (id == WindowsSdk)
        {
            Assert.Equal("10.0.26100.1111", RowPresentation.InstalledVersion(row));
            Assert.Equal("10.1.26100.1111", row.Installed.InstalledVersion);
            Assert.Equal("Windows SDK", RowPresentation.Title(row, now));
        }
        if (id == NvidiaApp) Assert.Equal("NVIDIA App", RowPresentation.Title(row, now));

        var directory = Directory.CreateTempSubdirectory("catalog-");
        try
        {
            var cache = new SnapshotCache(directory.FullName);
            await cache.SaveAsync(new([row], [], now, now, false), default);
            var restored = Assert.Single(Assert.IsType<AppSnapshot>(await cache.LoadAsync(default)).Rows);
            Assert.Null(cache.LastLoadIssue);
            Assert.Equal(id, restored.Catalog.DisplayLatest?.Binding.PackageId);
            Assert.True(restored.IsStale);
            Assert.Null(RowPresentation.GetPageUri(restored, now));
            Assert.False(AppUpdateEligibility.CanReview(restored, now));
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData(NvidiaApp)]
    [InlineData(GHub)]
    [InlineData(WindowsSdk)]
    [InlineData(BuildTools)]
    [InlineData(Resolve)]
    public async Task ConflictsOtherChannelsAndUnboundCopiesNeverQueryListings(string id)
    {
        var app = ListingApp(id);
        var feed = new Feed("{}");
        using var client = new BoundedMetadataClient(feed);
        var resolver = ListingsResolver(client, (_, _) => true);
        foreach (var wrong in new[] { app with { Name = app.Name + " Preview" }, app with { Architecture = "arm64" },
            app with { InstallerType = "msix" }, app with { ProductCode = "other" }, app with { Channel = "beta" },
            app with { IdentityEvidence = [app.IdentityEvidence[0]] }, app with { Scope = "user" },
            app with { Publisher = "Other" }, app with { ConflictingVersions = true },
            app with { InstalledVersion = "0" }, app with { IdentityEvidenceIncomplete = true } })
        {
            Assert.Empty((await resolver.ResolveAsync(wrong, default)).OfficialPageActions);
        }
        Assert.Empty(feed.Visits);
        Assert.Null(await ReadVersion(id, "{}"));
        Assert.Null(await ReadVersion(id, "not a release"));
        Assert.Null(await ReadVersion(id, new string(' ', 1048577)));
    }

    [Fact]
    public async Task ResolveRequiresTheActualWindowsBuildAndBothEditionsInTheSameMajor()
    {
        var releases = Combined(Entry(true, 7, 8, beta: 1), Entry(false, 7, 8, beta: 1),
            Entry(true, 2, 6, 20), Entry(false, 2, 6, 20));
        Assert.Equal("19.1.4", await ReadVersion(Resolve, releases));
        Assert.Equal("20.1.2", await ReadVersion(Resolve, releases, "20.1.02006"));
        Assert.Null(await ReadVersion(Resolve, releases, "19.1.02001"));
        Assert.Null(await ReadVersion(Resolve, Combined(Entry(false, 5, 5))));
        Assert.Null(await ReadVersion(Resolve, Combined(Entry(false, 4, 6))));
        Assert.Null(await ReadVersion(Resolve, Combined().Replace("Windows", "Mac")));
        Assert.Null(await ReadVersion(Resolve, Combined().Replace("Studio 19.1.4 Update", "Studio 19.1.4 Beta")));
        Assert.Equal("19.1.4", await ReadVersion(Resolve, releases, "19.1.20003"));
        Assert.Equal("19.1.4", await ReadVersion(Resolve, releases, "19.1.40005"));
        Assert.Null(await ReadVersion(Resolve, releases, "19.1.20004"));
        Assert.Null(await ReadVersion(Resolve, Combined(Entry(true, 2, 4)), "19.1.20004"));
        Assert.Equal(new Version(19, 1, 2, 3), ResolveBuild("19.1.20003"));
        Assert.Equal("19.1.2", ResolveVersion("19.1.20003"));
        Assert.Equal("19.1.0", ResolveVersion("19.1.00004"));
        Assert.Equal("19.1.12", ResolveVersion("19.1.120003"));
        Assert.Null(ResolveVersion("19.1.20000"));
        Assert.Null(ResolveVersion("19.1.2003"));
    }

    [Fact]
    public async Task GHubNeedsANondraftRecentWindowsListingForBothSupportedWindowsVersions()
    {
        Assert.Equal("2025.4.222", await ReadVersion(GHub, Hub()));
        foreach (var changed in new[] { Hub(true), Hub(windows: "mac"), Hub(date: "2099-01-01"), Hub(date: "2001-01-01"),
            Hub().Replace("websoftware=", "other="), Hub().Replace("support.logi.com", "other.invalid"),
            Hub().Replace("Windows 10, Windows 11", "macOS"), Hub().Replace("2025.4.222", "2025.4.222-beta") })
            Assert.Null(await ReadVersion(GHub, changed));
    }

    [Fact]
    public async Task NvidiaRequiresOneOfficialX64ButtonWithMatchingPathAndFileVersions()
    {
        Assert.Equal("11.1.2.32", await ReadVersion(NvidiaApp, NvidiaHtml));
        foreach (var changed in new[] { NvidiaHtml.Replace("/x64/", "/arm64/"), NvidiaHtml.Replace("v11.1.2.32", "v11.1.2.33"),
            NvidiaHtml.Replace("us.download.nvidia.com", "other.invalid"), NvidiaHtml.Replace(".exe", ".exe?fake"),
            NvidiaHtml.Replace("www.nvidia.com", "other.invalid"), NvidiaHtml.Replace(NvidiaButton, NvidiaButton + NvidiaButton),
            NvidiaHtml.Replace(NvidiaButton, $"<script>{NvidiaButton}</script>"), NvidiaHtml.Replace("</html>", "") })
            Assert.Null(await ReadVersion(NvidiaApp, changed));
    }

    [Fact]
    public async Task SdkRequiresBothExactBuildsInOneSupportedSeriesAndNeverSwitchesToPreview()
    {
        Assert.Equal("10.0.26100.2222", await ReadVersion(WindowsSdk, SdkHtml));
        foreach (var changed in new[] { SdkHtml.Replace("release-notes#build-100261002222", "release-notes#build-100261001111"),
            SdkHtml.Replace("1111", "1010"), SdkHtml.Replace("April 2025", "April 2099"),
            SdkHtml.Replace("go.microsoft.com", "example.invalid"), SdkHtml.Replace("preview-releases", "new-section") })
            Assert.Null(await ReadVersion(WindowsSdk, changed));
    }

    [Fact]
    public async Task EqualAndOlderPublisherVersionsNeverOfferAnUpdate()
    {
        foreach (var version in new[] { "2024.3.111", "2024.2.101" })
        {
            using var client = new BoundedMetadataClient(new Feed(Hub().Replace("2025.4.222", version)));
            var app = ListingApp(GHub);
            var result = await ListingsResolver(client).ResolveAsync(app, default);
            var now = DateTimeOffset.UtcNow;
            var row = AppStatusEvaluator.Evaluate(app, result, now);
            Assert.Equal(version, row.Catalog.DisplayLatest?.Version);
            Assert.NotEqual(AppStatus.UpdateAvailable, row.Status);
            Assert.False(AppUpdateEligibility.CanReview(row, now));
            Assert.False(RowPresentation.HasPageAction(row, now));
        }
    }

    [Fact]
    public async Task BuildToolsRequiresStableBeforeAndAfterTheRequest()
    {
        var app = ListingApp(BuildTools);
        var feed = new Feed(HistoryHtml, "text/html");
        using var client = new BoundedMetadataClient(feed);
        Assert.Empty((await ListingsResolver(client).ResolveAsync(app, default)).OfficialPageActions);
        Assert.Empty(feed.Visits);
        int calls = 0;
        var lost = await ListingsResolver(client, (_, _) => ++calls == 1).ResolveAsync(app, default);
        Assert.Equal(2, calls);
        Assert.Single(feed.Visits);
        Assert.Empty(lost.OfficialPageActions);
        Assert.NotEqual(AppStatus.UpdateAvailable, AppStatusEvaluator.Evaluate(app, lost, DateTimeOffset.UtcNow).Status);
        var latest = HistoryHtml.Replace(HistoryRow, HistoryRow +
            HistoryRow.Replace("Stable", "Insiders").Replace("18.2.3", "18.5.0"));
        Assert.Equal("18.2.3", await ReadVersion(BuildTools, latest));
        Assert.Null(await ReadVersion(BuildTools, HistoryHtml.Replace("Stable", "LTSC")));
        Assert.Null(await ReadVersion(BuildTools, HistoryHtml.Replace("download.visualstudio.microsoft.com", "other.invalid")));
        Assert.Null(await ReadVersion(BuildTools, HistoryHtml.Replace("January 6, 2026", "January 1, 2099")));
    }

    [Fact]
    public void VisualStudioSetupMustConfirmProductPathBothChannelsAndExactVersion()
    {
        const string state = """
            {"product":{"id":"Microsoft.VisualStudio.Product.BuildTools","version":"18.2.1234.5"},
             "installationVersion":"18.2.1234.5","installationPath":"Example",
             "catalogInfo":{"buildVersion":"18.2.1234.5","productDisplayVersion":"18.2.1","productLineVersion":"18",
              "productMilestone":"RTW","productMilestoneIsPreRelease":"False"},
             "channelId":"VisualStudio.18.Release","installedChannelId":"VisualStudio.18.Release",
             "channelUri":"https://aka.ms/vs/18/stable/channel","installedChannelUri":"https://aka.ms/vs/18/stable/channel"}
            """;
        static bool Check(string text) => BuildToolsChannel.Matches(Encoding.UTF8.GetBytes(text), "Example", "18.2.1");
        Assert.True(Check(state));
        foreach (var invalid in new[] { state.Replace("False", "True"), state.Replace("stable", "insiders"),
            state.Replace("BuildTools", "Community"), state.Replace("Example", "Other"), state.Replace("18.2.1\"", "18.2.2\""),
            state.Replace("VisualStudio.18.Release", "VisualStudio.18.LTSC"), state.Replace("\"product\":", "\"product\":{},\"product\":") })
            Assert.False(Check(invalid));
    }
}
