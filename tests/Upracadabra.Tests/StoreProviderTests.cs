using System.Collections.Concurrent;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Store;
using Upracadabra.Platform.Windows.Store;
using Xunit;

namespace Upracadabra.Tests;

public sealed class StoreProviderTests
{
    private static InstalledApp App => StorePrecedenceTests.NativeRow().Installed with { Name = "Windows Camera" };
    private static readonly StoreInstalledIdentity Identity = new(StoreIdentityKind.MsixFamily, StorePrecedenceTests.Family,
        StorePrecedenceTests.FullName, "1.0.0.0", "user", "x64", "Windows Camera");
    private sealed class Reader : IStoreInstalledIdentityReader
    {
        public StoreInstalledIdentity? Value = Identity; public bool Current = true; public int Reads;
        public Task<StoreInstalledIdentity?> ReadAsync(InstalledApp app, CancellationToken ct) { Reads++; return Task.FromResult(Value); }
        public Task<bool> IsCurrentAsync(InstalledApp app, StoreInstalledIdentity identity, CancellationToken ct) => Task.FromResult(Current);
    }
    private sealed class Runner : IStoreCliRunner
    {
        public readonly ConcurrentQueue<StoreCliRequest> Requests = new();
        public StoreCliResult Query = new(0, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "store-cli-22608-current-camera.txt")));
        public bool NewVersion, ChangedSyntax; public Func<CancellationToken, Task<StoreCliResult>>? Pending;
        public Task<StoreCliResult> RunAsync(StoreCliRequest request, CancellationToken ct)
        {
            Requests.Enqueue(request);
            if (request.Operation == StoreCliOperation.Query) return Pending?.Invoke(ct) ?? Task.FromResult(Query);
            var file = request.Operation == StoreCliOperation.Help ? "store-cli-22608-help.txt" : "store-cli-22608-scoped-help.txt";
            var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file));
            if (ChangedSyntax) text = text.Replace("If true", "If false");
            return Task.FromResult(new StoreCliResult(0, NewVersion ? text.Replace("22608.1401.7.0", "22611.1401.10.0") : text));
        }
    }
    [Fact]
    public async Task ExactLiveIdentityAndScopedCurrentProduceFreshBoundStoreOpinion()
    {
        var runner = new Runner(); var provider = new StoreUpdateProvider(runner, new Reader());
        var assessment = await provider.CheckAsync(App, default);
        Assert.Equal(StoreCheckOutcome.Current, assessment.Outcome);
        Assert.Equal(UpdatePlanningRequest.Fingerprint(App), assessment.InstalledFingerprint);
        Assert.Equal(StoreCheckOutcome.Current, StorePreferencePolicy.GetOpinion(App,
            new(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, DateTimeOffset.UtcNow, "native unavailable") { Store = assessment }, DateTimeOffset.UtcNow));
        var query = Assert.Single(runner.Requests, x => x.Operation == StoreCliOperation.Query);
        Assert.Equal(StorePrecedenceTests.Family, query.Identity);
        Assert.Equal("false", query.Arguments().Last());
    }
    [Theory]
    [InlineData("missing")][InlineData("global")][InlineData("identity")][InlineData("changed")][InlineData("truncated")]
    public async Task UnprovedMetadataOrChangedRegistrationCannotYieldCurrent(string failure)
    {
        var runner = new Runner(); var reader = new Reader();
        switch (failure)
        {
            case "missing": runner.Query = new(0, "Checking updates…\n\nError: Could not find installed product metadata.\n"); break;
            case "global": runner.Query = new(0, "Checking for updates…\n\nNo updates found.\n"); break;
            case "identity": reader.Value = Identity with { RegistrationIdentity = "Other.App_1.0.0.0_x64__0123456789abc" }; break;
            case "changed": reader.Current = false; break;
            case "truncated": runner.Query = runner.Query with { Truncated = true }; break;
        }
        var assessment = await new StoreUpdateProvider(runner, reader).CheckAsync(App, default);
        Assert.NotEqual(StoreCheckOutcome.Current, assessment.Outcome);
        if (failure == "identity") Assert.DoesNotContain(runner.Requests, x => x.Operation == StoreCliOperation.Query);
    }
    [Fact]
    public async Task CompatibleNewVersionKeepsTheSameScopedReadOnlyCheck()
    {
        var runner = new Runner { NewVersion = true };
        var result = await new StoreUpdateProvider(runner, new Reader()).CheckAsync(App, default);
        Assert.Equal("22611.1401.10.0", result.CliVersion);
        Assert.Equal(StoreCheckOutcome.Current, result.Outcome);
        Assert.Equal(new[] { "update", Identity.QueryIdentity, "--apply", "false" },
            Assert.Single(runner.Requests, x => x.Operation == StoreCliOperation.Query).Arguments());
    }
    [Fact]
    public async Task ChangedContractDoesNotReadIdentityOrQueryUpdates()
    {
        var runner = new Runner { NewVersion = true, ChangedSyntax = true }; var reader = new Reader();
        var result = await new StoreUpdateProvider(runner, reader).CheckAsync(App, default);
        Assert.Equal(StoreCheckOutcome.Unsupported, result.Outcome);
        Assert.Equal(0, reader.Reads);
        Assert.DoesNotContain(runner.Requests, x => x.Operation == StoreCliOperation.Query);
    }
    [Fact]
    public async Task ExactQueryMemoizesOnlyWithinTheCurrentExplicitRefresh()
    {
        var runner = new Runner(); var provider = new StoreUpdateProvider(runner, new Reader());
        var results = await Task.WhenAll(provider.CheckAsync(App, default), provider.CheckAsync(App, default));
        Assert.All(results, x => Assert.Equal(StoreCheckOutcome.Current, x.Outcome));
        Assert.Single(runner.Requests, x => x.Operation == StoreCliOperation.Query);
        provider.Reset();
        await provider.CheckAsync(App, default);
        Assert.Equal(2, runner.Requests.Count(x => x.Operation == StoreCliOperation.Query));
    }
    [Fact]
    public async Task CancellingARefreshCancelsItsQueryAndDoesNotPoisonTheNextSession()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new Runner { Pending = async ct => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return new(0, "unreachable"); } };
        var provider = new StoreUpdateProvider(runner, new Reader()); using var cancellation = new CancellationTokenSource();
        provider.Reset(cancellation.Token); var check = provider.CheckAsync(App, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3)); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await check);
        runner.Pending = null; provider.Reset();
        Assert.Equal(StoreCheckOutcome.Current, (await provider.CheckAsync(App, default)).Outcome);
    }
    [Fact]
    public async Task MissingIdentityDoesNotQueryByDisplayName()
    {
        var runner = new Runner(); var result = await new StoreUpdateProvider(runner, new Reader { Value = null }).CheckAsync(App, default);
        Assert.Equal(StoreCheckOutcome.Unknown, result.Outcome);
        Assert.DoesNotContain(runner.Requests, x => x.Operation == StoreCliOperation.Query);
    }
}
