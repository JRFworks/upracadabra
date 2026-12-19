using System.Text.Json;
using System.Text.Json.Nodes;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Store;
using Upracadabra.Platform.Windows.Store;
using Xunit;

namespace Upracadabra.Tests;
public sealed class StoreCapturedOfferTests
{
    internal static StoreCliResult Captured(string file = "store-cli-22608-offer-store.txt", bool closed = true)
    {
        var result = JsonSerializer.SerializeToNode(new StoreCliResult(0, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file))))!.AsObject();
        result["InputClosed"] = closed;
        return result.Deserialize<StoreCliResult>()!;
    }
    [Theory]
    [InlineData("store-cli-22608-offer-store.txt", "Microsoft.WindowsStore_8wekyb3d8bbwe", "Microsoft Store")]
    [InlineData("store-cli-22608-offer-xbox.txt", "Microsoft.GamingApp_8wekyb3d8bbwe", "XBOX")]
    public void CapturedExactOfferIsRecognisedWithoutInferringATargetVersion(string file, string family, string name)
        => Assert.Equal(StoreCheckOutcome.UpdateAvailable, StoreCliProtocol.ParseScoped(family, name, Captured(file)).Outcome);

    [Theory]
    [InlineData("open-input")][InlineData("wrong-name")][InlineData("duplicate")][InlineData("missing-prompt")]
    [InlineData("missing-eof")][InlineData("success-suffix")][InlineData("error")][InlineData("truncated")]
    [InlineData("exit")][InlineData("timeout")][InlineData("stderr")][InlineData("global")][InlineData("control")][InlineData("unobserved-sku")]
    public void UnprovedOrContradictoryOfferCannotObtainPrecedence(string fault)
    {
        var response = Captured(closed: fault != "open-input"); var name = "Microsoft Store";
        response = fault switch {
            "duplicate" => response with { Output = response.Output + "\n\U0001F504 Update available for 'Microsoft Store'\n" },
            "missing-prompt" => response with { Output = response.Output.Replace("Would you like to apply the update? [y/n] (y):", "") },
            "missing-eof" => response with { Output = response.Output.Replace("Failed to read input in non-interactive mode.", "") },
            "success-suffix" => response with { Output = response.Output + "\nUpdate installed successfully.\n" },
            "error" => response with { Output = response.Output + "\nError: metadata failed.\n" },
            "truncated" => response with { Truncated = true }, "exit" => response with { ExitCode = 1 },
            "timeout" => response with { TimedOut = true }, "stderr" => response with { Error = "failed" },
            "global" => response with { Output = "Checking for updates\u2026\nNo updates found.\n" },
            "control" => response with { Output = response.Output + "\0" }, _ => response };
        if (fault == "wrong-name") name = "Different app";
        Assert.NotEqual(StoreCheckOutcome.UpdateAvailable, StoreCliProtocol.ParseScoped(fault == "unobserved-sku" ? "XP89DCGQ3K6VLD" : "Microsoft.WindowsStore_8wekyb3d8bbwe", name, response).Outcome);
    }
    private sealed class Reader : IStoreInstalledIdentityReader
    {
        public bool Current = true; public int Rechecks;
        public Task<StoreInstalledIdentity?> ReadAsync(InstalledApp app, CancellationToken ct) => Task.FromResult<StoreInstalledIdentity?>(new(StoreIdentityKind.MsixFamily,
            StorePrecedenceTests.Family, StorePrecedenceTests.FullName, "1.0.0.0", "user", "x64", "Microsoft Store"));
        public Task<bool> IsCurrentAsync(InstalledApp app, StoreInstalledIdentity identity, CancellationToken ct) { Rechecks++; return Task.FromResult(Current); }
    }
    private sealed class Runner : IStoreCliRunner
    {
        public Task<StoreCliResult> RunAsync(StoreCliRequest request, CancellationToken ct) => Task.FromResult(request.Operation == StoreCliOperation.Query ? Captured()
            : new StoreCliResult(0, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", request.Operation == StoreCliOperation.Help ? "store-cli-22608-help.txt" : "store-cli-22608-scoped-help.txt"))));
    }
    [Theory]
    [InlineData(true)][InlineData(false)]
    public async Task PositiveOfferRevalidatesRegistrationAndNeverGrantsNativeExecution(bool unchanged)
    {
        var reader = new Reader { Current = unchanged }; var app = StorePrecedenceTests.NativeRow().Installed;
        var result = await new StoreUpdateProvider(new Runner(), reader).CheckAsync(app, default);
        Assert.Equal(1, reader.Rechecks);
        Assert.Equal(unchanged ? StoreCheckOutcome.UpdateAvailable : StoreCheckOutcome.Unknown, result.Outcome);
        Assert.Null(result.OfferedVersion);
        var row = AppStatusEvaluator.Evaluate(app, StorePrecedenceTests.NativeRow().Catalog with { Store = result }, DateTimeOffset.UtcNow);
        if (unchanged)
        {
            Assert.Equal(StoreCheckOutcome.UpdateAvailable, StorePreferencePolicy.GetOpinion(row, DateTimeOffset.UtcNow));
            Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
            Assert.False(Upracadabra.App.RowPresentation.HasVisibleAvailableVersion(row, DateTimeOffset.UtcNow));
            Assert.Equal("Unknown", Upracadabra.App.RowPresentation.AvailableVersion(row, DateTimeOffset.UtcNow));
            Assert.Equal("Update in Store", Upracadabra.App.RowPresentation.Status(row, DateTimeOffset.UtcNow));
            Assert.Null(result.ProductPage);
            Assert.True(Upracadabra.App.RowPresentation.HasPageAction(row, DateTimeOffset.UtcNow));
            Assert.Equal("Update in Store", Upracadabra.App.RowPresentation.PageActionLabel(row));
            Assert.Contains("didn’t list its version", Upracadabra.App.RowDetailsFormatter.Summary(row, DateTimeOffset.UtcNow));
            Assert.Contains("Open Microsoft Store", Upracadabra.App.RowDetailsFormatter.Summary(row, DateTimeOffset.UtcNow));
            Assert.DoesNotContain("ProductCode", Upracadabra.App.RowDetailsFormatter.Summary(row, DateTimeOffset.UtcNow));
            Assert.False(Upracadabra.App.RowPresentation.HasPageAction(row with { IsStale = true }, DateTimeOffset.UtcNow));
        }
    }
}
