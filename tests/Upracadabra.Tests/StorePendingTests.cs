using System.Collections.Concurrent;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Store;
using Upracadabra.Platform.Windows.Store;
using Xunit;

namespace Upracadabra.Tests;

public sealed class StorePendingTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", $"store-cli-22608-{name}.txt"));
    private const string Clipchamp = "Clipchamp.Clipchamp_yxz26nhyzhsrt";
    private const string ClipName = "Microsoft Clipchamp";
    private static InstalledApp Package(string family, string name)
    {
        var original = StorePrecedenceTests.NativeRow().Installed;
        return original with { Identity = "family:" + family + ":user", Name = name, PackageFamilyName = family,
            IdentityEvidence = [original.IdentityEvidence[0] with { Key = family, Name = name, FullName = FullName(family) }] };
    }
    private static string FullName(string family) => family.Replace("_", "_1.0.0.0_x64__");
    private sealed class Reader : IStoreInstalledIdentityReader
    {
        public bool Current = true;
        public string? Publisher = "Microsoft Corporation";
        public Task<StoreInstalledIdentity?> ReadAsync(InstalledApp app, CancellationToken ct)
            => Task.FromResult<StoreInstalledIdentity?>(new(StoreIdentityKind.MsixFamily, app.PackageFamilyName!,
                FullName(app.PackageFamilyName!), "1.0.0.0", "user", "x64", app.Name, StorePublisher: Publisher));
        public Task<bool> IsCurrentAsync(InstalledApp app, StoreInstalledIdentity identity, CancellationToken ct) => Task.FromResult(Current);
    }
    private sealed class Runner : IStoreCliRunner
    {
        public readonly ConcurrentQueue<StoreCliRequest> Requests = new();
        public string Help = Fixture("list-help");
        public string List = Fixture("list").Replace("2.0.0.0", "1.0.0.0");
        public string Name = "Microsoft Store";
        public bool Offer, Closed = true;
        public Task<StoreCliResult> RunAsync(StoreCliRequest request, CancellationToken ct)
        {
            Requests.Enqueue(request);
            var text = request.Operation switch
            {
                StoreCliOperation.Help => Fixture("help"),
                StoreCliOperation.ScopedHelp => Fixture("scoped-help"),
                StoreCliOperation.PendingHelp => Help,
                StoreCliOperation.Pending => List,
                StoreCliOperation.Query when request.Identity == "9P1J8S7CCWWT" && Offer =>
                    $"Checking updates…\nChecking updates for {Name}…\n🔄 Update available for '{Name}'\n" +
                    "Would you like to apply the update? [y/n] (y):\nFailed to read input in non-interactive mode.",
                StoreCliOperation.Query => $"Checking updates…\n✅ '{Name}' is already up to date",
                _ => throw new InvalidOperationException()
            };
            return Task.FromResult(new StoreCliResult(0, text) { InputClosed = Closed });
        }
    }
    private sealed class Inventory(InstalledApp app) : IInventoryReader
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(new InventorySnapshot([app], [], DateTimeOffset.UtcNow));
    }
    private sealed class Catalog : ICatalogResolver
    {
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken token) =>
            Task.FromResult(new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, DateTimeOffset.UtcNow, "No native match"));
    }

    [Fact]
    public async Task PendingOverridesCurrentWithStoreOnlyActionAndReportsUnmatchedCount()
    {
        var runner = new Runner();
        var provider = new StoreUpdateProvider(runner, new Reader());
        var preferences = new ScanPreferences();
        var coordinator = new RefreshCoordinator(new Inventory(Package(StorePrecedenceTests.Family, runner.Name)),
            new StoreSupplementingResolver(new Catalog(), provider), preferences: preferences);
        var scan = await coordinator.RefreshAsync(default);
        var row = Assert.Single(scan.Rows);
        Assert.Equal(new StoreListSummary(2, 1), scan.StoreList);
        Assert.Equal(StoreCheckOutcome.UpdateAvailable, StorePreferencePolicy.GetOpinion(row, DateTimeOffset.UtcNow));
        Assert.Null(row.Catalog.Store!.OfferedVersion);
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        Assert.True(RowPresentation.HasNewerObservation(row, DateTimeOffset.UtcNow));
        Assert.Equal(new[] { "updates", "--apply", "false" }, Assert.Single(runner.Requests, x => x.Operation == StoreCliOperation.Pending).Arguments());
        runner.Requests.Clear();
        preferences.Save(new(CheckStore: false));
        var next = await coordinator.RefreshAsync(default);
        Assert.Null(next.StoreList);
        Assert.Null(Assert.Single(next.Rows).Catalog.Store);
        Assert.Empty(runner.Requests);
    }

    [Theory]
    [InlineData("unsigned")][InlineData("publisher")][InlineData("version")][InlineData("name")]
    [InlineData("duplicate")][InlineData("changed")][InlineData("stale")][InlineData("ambiguous")]
    [InlineData("empty")][InlineData("contract")][InlineData("stdin")][InlineData("session")]
    public async Task UnprovenPendingRowsNeverChangeAResult(string problem)
    {
        var runner = new Runner();
        var reader = new Reader();
        switch (problem)
        {
            case "unsigned": reader.Publisher = null; break;
            case "publisher": reader.Publisher = "Other Company"; break;
            case "version": runner.List = Fixture("list"); break;
            case "name": runner.Name = "Store"; break;
            case "contract": runner.Help = runner.Help.Replace("If true", "If false"); break;
            case "empty": runner.List = "Checking for updates…\nNo updates found."; break;
            case "stdin": runner.Closed = false; break;
        }
        var provider = new StoreUpdateProvider(runner, reader);
        var app = Package(StorePrecedenceTests.Family, runner.Name);
        var original = await provider.CheckAsync(app, default);
        Assert.Equal(StoreCheckOutcome.Current, original.Outcome);
        var catalog = await new Catalog().ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, catalog with { Store = original }, DateTimeOffset.UtcNow);
        if (problem == "changed") reader.Current = false;
        if (problem == "ambiguous") await provider.CheckAsync(Package("Other.App_0123456789abc", runner.Name), default);
        if (problem == "stale") row = row with { IsStale = true };
        if (problem == "session") provider.Reset();
        var review = await provider.CompareAsync(problem == "duplicate" ? [row, row] : [row], default);
        Assert.Empty(review?.Offers ?? []);
        if (problem == "empty") Assert.Equal(0, review?.Summary.Listed);
        if (problem is "unsigned" or "contract") Assert.DoesNotContain(runner.Requests, r => r.Operation == StoreCliOperation.Pending);
        if (problem == "ambiguous") Assert.Single(runner.Requests, r => r.Operation == StoreCliOperation.Pending);
    }

    [Theory]
    [InlineData("Microsoft Corp.", true, true)]
    [InlineData("Microsoft Corporation", true, true)]
    [InlineData("Microsoft Corp.", false, false)]
    [InlineData("Unrelated", true, false)]
    [InlineData(null, true, false)]
    public async Task ClipchampUsesOnlyReviewedIdentityAndClosedInput(string? publisher, bool closed, bool offered)
    {
        var runner = new Runner { Name = ClipName, Offer = true, Closed = closed };
        var provider = new StoreUpdateProvider(runner, new Reader { Publisher = publisher });
        var result = await provider.CheckAsync(Package(Clipchamp, ClipName), default);
        Assert.Equal(offered ? StoreCheckOutcome.UpdateAvailable : StoreCheckOutcome.Current, result.Outcome);
        Assert.Equal(Clipchamp, result.QueryIdentity);
        Assert.Null(result.OfferedVersion);
        if (publisher?.StartsWith("Microsoft") == true)
        {
            var query = Assert.Single(runner.Requests, r => r.Identity == "9P1J8S7CCWWT");
            Assert.Equal(new[] { "update", "9P1J8S7CCWWT", "--apply", "false" }, query.Arguments());
            Assert.Contains("family Current", result.Reason);
        }
        else Assert.DoesNotContain(runner.Requests, r => r.Identity == "9P1J8S7CCWWT");
    }

    [Fact]
    public async Task OneClipchampOfferIsVisibleEvenWhenBothIndividualCommandsSayCurrent()
    {
        var runner = new Runner { Name = ClipName };
        runner.List = string.Join("\n", runner.List.Split('\n').Where(x => !x.Contains("XBOX")))
            .Replace("2 found", "1 found").Replace("the 2 Store", "the 1 Store").Replace("Microsoft Store", ClipName);
        var provider = new StoreUpdateProvider(runner, new Reader { Publisher = "Microsoft Corp." });
        var app = Package(Clipchamp, ClipName);
        var assessment = await provider.CheckAsync(app, default);
        Assert.Contains("product 9P1J8S7CCWWT Current", assessment.Reason);
        var catalog = await new Catalog().ResolveAsync(app, default);
        var row = AppStatusEvaluator.Evaluate(app, catalog with { Store = assessment }, DateTimeOffset.UtcNow);
        var review = await provider.CompareAsync([row], default);
        Assert.Equal(new StoreListSummary(1, 1), review!.Summary);
        var offer = Assert.Single(review.Offers);
        Assert.True(RowPresentation.OpensStore(offer, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.HasVisibleAvailableVersion(offer, DateTimeOffset.UtcNow));
        Assert.False(AppUpdateEligibility.CanReview(offer, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void ConsoleContinuationsPreserveNamesAndPublishersButNeverSupplyVersions()
    {
        var text = Fixture("list").Replace("\r\n", "\n");
        var row = text.Split('\n').Single(x => x.Contains("Microsoft Store"));
        const string head = "│ Microsoft │ Microsoft │ 2.0.0.0 │ 2024-01-01 │";
        const string tail = "│ Store     │ Corporation │      │            │";
        var input = new StoreCliResult(0, text.Replace(row, head + "\n" + tail)) { InputClosed = true };
        var first = StoreCliProtocol.ParsePending(input)![0];
        Assert.Equal("Microsoft Store", first.Name);
        Assert.Equal("Microsoft Corporation", first.Publisher);
        foreach (var bad in new[] {tail, tail + "\n" + head, head + "\n│ Store │ Corporation │ 1.2.3.4 │ │",
            head + "\n│ │ │ │ │", head + "\n│ Store │ Corp… │ │ │", head + string.Concat(Enumerable.Repeat("\n" + tail, 4))})
            Assert.Null(StoreCliProtocol.ParsePending(input with { Output = text.Replace(row, bad) }));
    }

    [Fact]
    public void MalformedOrPartialListNeverCountsAsEvidence()
    {
        var sample = new StoreCliResult(0, Fixture("list")) { InputClosed = true };
        Assert.Equal(2, StoreCliProtocol.ParsePending(sample)?.Length);
        foreach (var changed in new[] { sample with { Truncated = true }, sample with { TimedOut = true },
            sample with { ExitCode = 1 }, sample with { Error = "warning" }, sample with { InputClosed = false },
            sample with { Output = sample.Output.Replace("2 found", "1 found") },
            sample with { Output = sample.Output.Replace("XBOX", "Microsoft Store") },
            sample with { Output = sample.Output.Replace("XBOX", "XB…") },
            sample with { Output = sample.Output.Replace("2024-01-01", "invalid") },
            sample with { Output = sample.Output + "\nextra" } })
            Assert.Null(StoreCliProtocol.ParsePending(changed));
        Assert.Throws<ArgumentException>(() => new StoreCliRequest(StoreCliOperation.Pending, Clipchamp).Arguments());
    }
}
