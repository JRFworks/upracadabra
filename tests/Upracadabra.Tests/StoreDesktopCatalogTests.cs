using System.Text.Json;
using Microsoft.Management.Deployment;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Store;
using Upracadabra.Platform.Windows.Store;
using Xunit;

namespace Upracadabra.Tests;

public sealed class StoreDesktopCatalogTests
{
    [Fact]
    public void NonemptyAgreementsStopDesktopMatchingBeforeConnection()
    {
        DesktopCatalogException.CheckTerms(0);
        var problem = Assert.Throws<DesktopCatalogException>(() => DesktopCatalogException.CheckTerms(1));
        Assert.Equal(DesktopCatalogIssue.TermsRequired, problem.Issue);
        Assert.Contains("No catalog search ran", problem.Message);
    }

    [Theory]
    [InlineData(ConnectResultStatus.SourceAgreementsNotAccepted, 0x8A150046u, DesktopCatalogIssue.TermsRequired)]
    [InlineData(ConnectResultStatus.CatalogError, 0x80070005u, DesktopCatalogIssue.AccessDenied)]
    [InlineData(ConnectResultStatus.CatalogError, 0x80004005u, DesktopCatalogIssue.Connection)]
    public void ConnectionFailuresKeepTheirActualSdkStatusAndCode(ConnectResultStatus status, uint code, DesktopCatalogIssue expected)
    {
        var error = Assert.Throws<DesktopCatalogException>(() =>
            DesktopCatalogException.CheckConnection(status, unchecked((int)code)));
        Assert.Equal(expected, error.Issue);
        Assert.Contains(status.ToString(), error.Message);
        Assert.Contains($"0x{code:X8}", error.Message);
        Assert.DoesNotContain("80131509", error.Message);
    }

    [Fact]
    public void TruncatedAndFailedSearchesCannotSupplyRecords()
    {
        DesktopCatalogException.CheckConnection(ConnectResultStatus.Ok, null);
        DesktopCatalogException.CheckSearch(FindPackagesResultStatus.Ok, null, false);
        Assert.Equal(DesktopCatalogIssue.Truncated, Assert.Throws<DesktopCatalogException>(() =>
            DesktopCatalogException.CheckSearch(FindPackagesResultStatus.Ok, null, true)).Issue);
        var error = Assert.Throws<DesktopCatalogException>(() => DesktopCatalogException.CheckSearch(
            (FindPackagesResultStatus)99, unchecked((int)0x80004005), false));
        Assert.Equal(DesktopCatalogIssue.Search, error.Issue);
        Assert.Contains("0x80004005", error.Message);
    }

    private sealed class Fixture : IInventoryReader, ICatalogResolver, IStoreCliRunner
    {
        public int Queries;
        public readonly InstalledApp[] Apps = Enumerable.Range(0, 56).Select(i =>
        {
            var product = $"{{11111111-2222-3333-4444-{i:D12}}}";
            var scope = i < 5 ? "user" : "machine";
            return new InstalledApp($"product:{product}:{scope}", $"Example {i}", "Fixture", "1.0.0",
                null, scope, "", ["fixture"]) { ProductCode = product, InstallerType = "exe" };
        }).ToArray();
        public Task<InventorySnapshot> ReadAsync(CancellationToken token) =>
            Task.FromResult(new InventorySnapshot(Apps, [], DateTimeOffset.UtcNow));
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken token)
        {
            if (app.ProductCode != Apps[1].ProductCode)
                return Task.FromResult(new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched, null,
                    VersionRelation.Unknown, DateTimeOffset.UtcNow, "Fixture"));
            var release = new ReleaseMetadata(ManifestResolver.PublicSourceId, "Fixture.Other", "2.0.0",
                "", "x64", "exe", null) { Scope = app.Scope!, IsApplicable = true };
            return Task.FromResult(new CatalogResult(MatchConfidence.High, CheckOutcome.Success, release,
                VersionRelation.Greater, DateTimeOffset.UtcNow, "Fixture") { InstalledCopy = NativeScanFixture.Copy(app, release) });
        }
        public Task<StoreCliResult> RunAsync(StoreCliRequest request, CancellationToken token)
        {
            if (request.Operation == StoreCliOperation.Query) Interlocked.Increment(ref Queries);
            var file = request.Operation == StoreCliOperation.Help ? "store-cli-22608-help.txt" : "store-cli-22608-scoped-help.txt";
            return Task.FromResult(new StoreCliResult(0, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file))));
        }
    }

    [Fact]
    public async Task OneSharedFailureAcross56RegistrationsPreservesWinGetAndRetriesOnNextScan()
    {
        var fixture = new Fixture();
        var reads = 0;
        var source = new WindowsStoreRegistrationSource(async token =>
        {
            var n = Interlocked.Increment(ref reads);
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            if (n == 1) DesktopCatalogException.CheckTerms(1);
            return Array.Empty<StoreDesktopRegistration>();
        });
        var provider = new StoreUpdateProvider(fixture, new WindowsStoreIdentityReader(source));
        var refresh = new RefreshCoordinator(fixture, new StoreSupplementingResolver(fixture, provider));
        var first = await refresh.RefreshAsync(default);
        Assert.Equal(1, reads);
        Assert.Equal(56, first.Rows.Count);
        var warning = Assert.Single(first.CoverageWarnings);
        Assert.Contains("56 desktop apps", warning);
        Assert.Contains("terms", warning);
        Assert.DoesNotContain("0x", warning);
        Assert.False(first.Complete);
        Assert.All(first.Rows, row =>
        {
            var proof = Assert.IsType<StoreAssessment>(row.Catalog.Store);
            Assert.Empty(proof.QueryIdentity);
            Assert.Equal(DesktopCatalogIssue.TermsRequired, proof.DesktopIssue);
            Assert.Equal(StoreCheckOutcome.Unknown, StorePreferencePolicy.GetOpinion(row, DateTimeOffset.UtcNow));
            Assert.True(proof.IsBounded);
            Assert.False((proof with { Outcome = StoreCheckOutcome.Current }).IsBounded);
            Assert.Equal(proof, JsonSerializer.Deserialize<StoreAssessment>(JsonSerializer.Serialize(proof)));
        });
        var unmatched = first.Rows.First(row => row.Status == AppStatus.Unmatched);
        Assert.Contains("terms", RowDetailsFormatter.Summary(unmatched, DateTimeOffset.UtcNow));
        Assert.Equal("Store approval needed", RowPresentation.Status(unmatched, DateTimeOffset.UtcNow));
        var native = Assert.Single(first.Rows, row => row.Status == AppStatus.UpdateAvailable);
        Assert.True(AppUpdateEligibility.CanReview(native, DateTimeOffset.UtcNow));
        Assert.DoesNotContain("terms", RowDetailsFormatter.Summary(native, DateTimeOffset.UtcNow));
        var second = await refresh.RefreshAsync(default);
        Assert.Equal(2, reads);
        Assert.Empty(second.CoverageWarnings);
        Assert.All(second.Rows, row => Assert.Null(row.Catalog.Store!.DesktopIssue));
        Assert.Equal(0, fixture.Queries);
    }

    [Theory]
    [InlineData(DesktopCatalogIssue.TermsRequired, "Microsoft’s terms")]
    [InlineData(DesktopCatalogIssue.AccessDenied, "denied")]
    [InlineData(DesktopCatalogIssue.Search, "unavailable")]
    public async Task SharedCatalogProblemAndOtherFailuresHaveSeparateCounts(DesktopCatalogIssue issue, string explanation)
    {
        var fixture = new Fixture();
        var refresh = new RefreshCoordinator(fixture, new StoreSupplementingResolver(fixture, new MixedStore(issue)));
        var scan = await refresh.RefreshAsync(default);
        var warning = Assert.Single(scan.CoverageWarnings);
        Assert.Contains(explanation, warning);
        Assert.Contains("53 desktop apps", warning);
        Assert.Contains("3 other Store checks", warning);
        Assert.DoesNotContain("private", warning);
    }

    private sealed class MixedStore(DesktopCatalogIssue issue) : IStoreUpdateProvider
    {
        private int remaining;
        public void Reset(CancellationToken token = default) => remaining = 3;
        public Task<StoreAssessment> CheckAsync(InstalledApp app, CancellationToken token)
            => Task.FromResult(new StoreAssessment(StoreCheckOutcome.Failed, StorePreferencePolicy.RuleId,
                "22611.1401.10.0", UpdatePlanningRequest.Fingerprint(app), StoreIdentityKind.DesktopProduct,
                "", "", app.InstalledVersion!, app.Scope!, "unknown", DateTimeOffset.UtcNow, "private diagnostic")
                { DesktopIssue = Interlocked.Decrement(ref remaining) >= 0 ? null : issue });
    }
}
