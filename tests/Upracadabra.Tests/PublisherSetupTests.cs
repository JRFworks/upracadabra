using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Windows;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
using static Upracadabra.Core.Providers.WindowsPublisherReleases;

namespace Upracadabra.Tests;

public sealed partial class WindowsPublisherTests
{
    private static async Task<(MainWindowViewModel Model, AppRow Row)> SetupOffer(string id, bool local = true)
    {
        var app = ListingApp(id);
        var feed = new Feed(id switch
        {
            NvidiaApp => NvidiaHtml, BuildTools => HistoryHtml, WindowsSdk => SdkHtml, _ => Combined()
        }, id == Resolve ? "application/json" : "text/html");
        using var client = new BoundedMetadataClient(feed);
        var resolver = new ProviderCatalogResolver(new IndependentInventoryBindingTests.EmptyCatalog(),
            [new WindowsPublisherReleases(client, stableBuildTools: (_, _) => true, localSetup: _ => local)], []);
        var catalog = await resolver.ResolveAsync(app, default);
        var now = DateTimeOffset.UtcNow;
        var row = AppStatusEvaluator.Evaluate(app, catalog, now);
        var model = new MainWindowViewModel(new RefreshCoordinator(new Inventory(), resolver));
        model.SetSnapshot(new([row], [], now, now, true));
        return (model, Assert.Single(model.GridRows));
    }

    [Theory]
    [InlineData(BuildTools, true)]
    [InlineData(NvidiaApp, true)]
    [InlineData(Resolve, true)]
    [InlineData(WindowsSdk, true)]
    [InlineData(BuildTools, false)]
    [InlineData(NvidiaApp, false)]
    public async Task OnlyTwoLocallyVerifiedPublishersCanRequestIndividualReview(string id, bool local)
    {
        var (vm, row) = await SetupOffer(id, local);
        var now = DateTimeOffset.UtcNow;
        var setup = local && !UpdateDistribution.IsStore && id is NvidiaApp or BuildTools;
        var action = AppDetailsAction.For(row, now);
        Assert.Equal(setup ? DetailRoute.PublisherSetup : DetailRoute.Page, action.Route);
        Assert.True(vm.CanUseDetailsAction(row, action));
        Assert.NotNull(AppDetailsAction.ProductPage(row, now));
        Assert.False(AppUpdateEligibility.CanReview(row, now));
        Assert.False(AppUpdateEligibility.CanBatch(row, now));
        Assert.Empty(vm.AutomaticUpdateQueue);
        Assert.Empty(vm.Plan.Eligible);
        Assert.Equal(1, vm.Plan.SeparateCount);
        Assert.Equal("Update separately", vm.Plan.SeparateHeading);
        Assert.Equal(setup, row.Catalog.DisplayLatest!.LocalSetupVerified);
        Assert.Equal(setup, IndividualSetup(row, now) != null);
        var converter = new RowConverter();
        object Cell(string name) => converter.Convert(row, typeof(Visibility), name, CultureInfo.InvariantCulture);
        Assert.Equal(setup ? Visibility.Visible : Visibility.Collapsed, Cell("ApplyVisible"));
        Assert.Equal(setup ? Visibility.Collapsed : Visibility.Visible, Cell("PageActionVisible"));
        if (!setup) return;
        Assert.Equal("Update", action.Label);
        Assert.Null(action.Page);
        Assert.Contains(id == BuildTools ? "Visual Studio Installer" : "NVIDIA Setup", RowDetailsFormatter.NextStep(row, now));
        var json = JsonSerializer.Serialize(row.Catalog.DisplayLatest);
        Assert.DoesNotContain(nameof(ReleaseObservation.LocalSetupVerified), json);
        Assert.False(JsonSerializer.Deserialize<ReleaseObservation>(json)!.LocalSetupVerified);
        vm.SearchText = "No matching app";
        Assert.False(vm.CanUseDetailsAction(row, action));
        vm.SearchText = "";
        Assert.True(vm.CanUseDetailsAction(row, action));
        vm.SetSnapshot(new([row, row with { }], [], now, now, true));
        Assert.False(vm.CanUseDetailsAction(row, action));
    }

#if !STORE_PACKAGE
    [Theory]
    [InlineData(BuildTools)]
    [InlineData(NvidiaApp)]
    public async Task IndividualSetupRequiresFreshConsistentEvidence(string id)
    {
        var (_, row) = await SetupOffer(id);
        var c = row.Catalog;
        var now = DateTimeOffset.UtcNow;
        var offer = Assert.IsType<ReleaseObservation>(IndividualSetup(row, now));
        Assert.Null(IndividualSetup(row, now.AddDays(1)));
        AppRow Changed(ReleaseObservation other) => row with { Catalog = c with { DisplayLatest = other, Observations = [other] } };
        var changed = new[]
        {
            row with { IsStale = true }, row with { Status = AppStatus.NotChecked },
            row with { FollowUp = PreviousUpdate.Restart },
            row with { Installed = row.Installed with { Scope = "user" } },
            row with { Installed = row.Installed with { ProductCode = "another" } },
            row with { Installed = row.Installed with { IdentityEvidence = [] } },
            row with { Installed = row.Installed with { ConflictingVersions = true } },
            row with { Catalog = c with { IdentityConflict = true } },
            row with { Catalog = c with { OfficialPageActions = [] } },
            row with { Catalog = c with { Observations = [] } },
            row with { Catalog = c with { NativeBinding = offer.Binding } },
            row with { Catalog = c with { Outcome = CheckOutcome.Failed } },
            Changed(offer with { LocalSetupVerified = false }),
            Changed(offer with { State = ObservationState.Cached }),
            Changed(offer with { OfficialPage = new("https://example.test/") }),
            Changed(offer with { MetadataUri = new("https://example.test/") }),
            Changed(offer with { Binding = offer.Binding with { ReleaseChannel = "preview" } }),
            Changed(offer with { Version = row.Installed.InstalledVersion }),
            Changed(offer with { Version = "99.1.1" })
        };
        Assert.All(changed, candidate => Assert.Null(IndividualSetup(candidate, now)));
    }

    [Fact]
    public void VisualStudioUsesOneInstanceAndInteractiveSetupOutsideInstallerDirectory()
    {
        var root = Path.Join(Path.GetTempPath(), "Sample Program Files", "Visual Studio");
        var installer = Path.Join(root, "Installer", "setup.exe");
        var instance = Path.Join(root, "18", "BuildTools");
        var start = PublisherInstallation.VisualStudioCommand(installer, instance);
        Assert.Equal(installer, start.FileName);
        Assert.Equal(Environment.SystemDirectory, start.WorkingDirectory);
        Assert.False(start.UseShellExecute);
        Assert.Empty(start.Verb);
        Assert.Empty(start.Arguments);
        Assert.Equal(["update", "--installPath", instance], start.ArgumentList);
    }

    [Theory]
    [InlineData(BuildTools, "18.2.4", 0u)]
    [InlineData(BuildTools, "18.2.3", 3010u)]
    [InlineData(NvidiaApp, "11.1.2.32", 0u)]
    public async Task SameInstallationMustBeObservedBeforeReportingSuccess(string id, string version, uint exit)
    {
        var (vm, row) = await SetupOffer(id);
        var waits = 0;
        var result = await PublisherSetup.VerifyAfterExitAsync(row, row.Catalog.DisplayLatest!, exit, () => waits switch
        {
            0 => throw new IOException(), 1 => row.Installed.InstalledVersion, 2 => null, _ => version
        }, () => { waits++; return Task.CompletedTask; });
        Assert.Equal(3, waits);
        Assert.True(result.VerifiedUpdated);
        Assert.Equal(exit != 0, result.RestartReported);
        Assert.Equal(BatchItemDisposition.Updated, BatchItemOutcome.Classify(result));
        var item = new BatchItemOutcome(row, BatchItemDisposition.Updated, result.Message, result) { ConfirmedRow = row };
        Assert.Null(CompletedInstallation.Project(item, row with { Installed = row.Installed with { ProductCode = "other" } }));
        Assert.Null(CompletedInstallation.Project(item with { NativeResult = result with
            { Installation = result.Installation! with { TargetVersion = "9.9" } } }, row));
        await vm.RefreshAfterCompletedUpdatesAsync(new([item], 1, false), () => Assert.Fail("Unexpected full scan."));
        Assert.Empty(vm.GridRows);
        vm.AllApps = true;
        var confirmed = Assert.Single(vm.GridRows);
        Assert.Equal(version, confirmed.Installed.InstalledVersion);
        Assert.Equal(row.Installed.ProductCode, confirmed.Installed.ProductCode);
        Assert.Null(confirmed.Catalog.DisplayLatest);
        Assert.Equal("No update available", RowPresentation.Status(confirmed, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.CanReviewPublisher(confirmed, DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData(0u, "PublisherHandoff", BatchItemDisposition.Uncertain)]
    [InlineData(3010u, "PublisherRestart", BatchItemDisposition.RestartRequired)]
    [InlineData(1641u, "PublisherRestart", BatchItemDisposition.RestartRequired)]
    [InlineData(1602u, "Cancelled", BatchItemDisposition.Cancelled)]
    [InlineData(1223u, "Cancelled", BatchItemDisposition.Cancelled)]
    [InlineData(1u, "PublisherError", BatchItemDisposition.Failed)]
    public async Task EarlyExitNeverAuthorizesARetryOrClaimsSuccess(uint exit, string status, BatchItemDisposition disposition)
    {
        var (vm, row) = await SetupOffer(BuildTools);
        int waits = 0;
        var result = await PublisherSetup.VerifyAfterExitAsync(row, row.Catalog.DisplayLatest!, exit,
            () => waits switch { 0 => "19.1.0", 1 => "18.2.4.0", 2 => "18.2.2", _ => null },
            () => { waits++; return Task.CompletedTask; });
        Assert.Equal(exit is 0 or 3010 or 1641 ? 4 : 0, waits);
        Assert.False(result.VerifiedUpdated);
        Assert.Equal(status, result.Status);
        Assert.Equal(disposition, BatchItemOutcome.Classify(result));
        await vm.RefreshAfterCompletedUpdatesAsync(new([new(row, disposition, result.Message, result) { ConfirmedRow = row }], 1, false));
        vm.ReevaluateFreshness();
        Assert.Empty(vm.GridRows);
        vm.AllApps = true;
        var pending = Assert.Single(vm.GridRows);
        Assert.Equal(row.Installed.InstalledVersion, pending.Installed.InstalledVersion);
        Assert.Equal(DetailRoute.Scan, AppDetailsAction.For(pending, DateTimeOffset.UtcNow).Route);
    }

    [Theory]
    [InlineData("11.0.1.0")]
    [InlineData("11.1.2.32/../")]
    [InlineData("11.1.2.32?url=https://example.test/")]
    [InlineData("12.1.2.3")]
    [InlineData("11.1.2")]
    [InlineData("11.1.2.32-beta")]
    public void NvidiaDownloadOnlyAcceptsSupportedVersionNumbers(string input) =>
        Assert.Throws<InvalidDataException>(() => NvidiaSetupStage.Download(input));

    private sealed class SyntheticSetup(string test) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("https://us.download.nvidia.com/nvapp/client/11.1.2.32/x64/NVIDIA_app_v11.1.2.32_x64.exe",
                request.RequestUri!.AbsoluteUri);
            var response = new HttpResponseMessage(test == "redirect" ? HttpStatusCode.Redirect : HttpStatusCode.OK)
            {
                RequestMessage = test == "other" ? new(HttpMethod.Get, "https://example.test/setup.exe") : request,
                Content = new ByteArrayContent([0, 1, 2])
            };
            response.Content.Headers.ContentLength = test switch
            {
                "large" => NvidiaSetupStage.MaximumBytes + 1, "short" => 4, "extra" => 2, _ => 3
            };
            if (test == "encoding") response.Content.Headers.ContentEncoding.Add("gzip");
            return Task.FromResult(response);
        }
    }

    [Theory]
    [InlineData("redirect")]
    [InlineData("other")]
    [InlineData("large")]
    [InlineData("encoding")]
    [InlineData("short")]
    [InlineData("extra")]
    [InlineData("unsigned")]
    [InlineData("cancel")]
    public async Task NvidiaRefusesUnexpectedContentAndCleansOnlyItsPrivateStage(string test)
    {
        var root = Directory.CreateTempSubdirectory();
        var other = root.CreateSubdirectory("other");
        using (var stage = new NvidiaSetupStage(root.FullName, "11.1.2.32"))
        {
            using var client = new HttpClient(new SyntheticSetup(test));
            Task Fetch() => stage.FetchAsync(client, new Progress<AppUpdateProgress>(), new CancellationToken(test == "cancel"));
            Assert.Throws<InvalidDataException>(stage.Verify);
            if (test == "cancel") await Assert.ThrowsAnyAsync<OperationCanceledException>(Fetch);
            else if (test == "unsigned")
            {
                await Fetch();
                Assert.Throws<IOException>(() => File.WriteAllBytes(stage.Executable, [4, 5, 6]));
                Assert.Throws<InvalidDataException>(stage.Verify);
            }
            else await Assert.ThrowsAsync<InvalidDataException>(Fetch);
        }
        Assert.Equal(other.FullName, Assert.Single(Directory.GetFileSystemEntries(root.FullName)));
        other.Delete();
        root.Delete();
    }
#endif
}
