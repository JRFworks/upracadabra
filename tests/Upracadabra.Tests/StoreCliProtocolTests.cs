using Upracadabra.Core.Store;
using Upracadabra.Platform.Windows.Store;
using Xunit;

namespace Upracadabra.Tests;

public sealed class StoreCliProtocolTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    [Fact]
    public void CapturedVersionAndScopedFalseApplyHelpEnableOnlyTheReviewedContract()
    {
        var root = new StoreCliResult(0, Fixture("store-cli-22608-help.txt"));
        var scoped = new StoreCliResult(0, Fixture("store-cli-22608-scoped-help.txt"));
        Assert.True(StoreCliProtocol.IsSupported(root, scoped));
        var newer = root with { Output = root.Output.Replace("22608.1401.7.0", "22611.1401.10.0") };
        Assert.True(StoreCliProtocol.IsSupported(newer, scoped));
        Assert.False(StoreCliProtocol.IsSupported(newer, scoped with { Output = scoped.Output.Replace("If true", "If false") }));
        Assert.False(StoreCliProtocol.IsSupported(newer, scoped with { Output = scoped.Output + "\nUsage: store update --all" }));
        Assert.False(StoreCliProtocol.IsSupported(newer with { Output = newer.Output + "\nv22611.1401.10.0 - Preview" }, scoped));
        Assert.False(StoreCliProtocol.IsSupported(root with { Output = root.Output.Replace("22608.1401.7.0", "22607.1.0.0") }, scoped));
        Assert.False(StoreCliProtocol.IsSupported(root, scoped with { Output = scoped.Output.Replace("--apply", "--install") }));
    }
    [Theory]
    [InlineData("store-cli-22608-current-camera.txt", "Microsoft.WindowsCamera_8wekyb3d8bbwe", "Windows Camera")]
    [InlineData("store-cli-22608-current-start.txt", "Microsoft.StartExperiencesApp_8wekyb3d8bbwe", "Start Experiences App")]
    [InlineData("store-cli-22608-current-raw.txt", "Microsoft.RawImageExtension_8wekyb3d8bbwe", "Raw Image Extension")]
    [InlineData("store-cli-22608-current-powertoys.txt", "XP89DCGQ3K6VLD", "Microsoft PowerToys")]
    public void CapturedScopedCurrentIsRecognised(string fixture, string identity, string name)
    {
        var result = StoreCliProtocol.ParseScoped(identity, name, new(0, Fixture(fixture)));
        Assert.Equal(StoreCheckOutcome.Current, result.Outcome);
    }
    [Fact]
    public void CapturedOutlookMissingMetadataIsUnknownDespiteExitZero()
    {
        var result = StoreCliProtocol.ParseScoped("Microsoft.OutlookForWindows_8wekyb3d8bbwe", "Outlook for Windows",
            new(0, Fixture("store-cli-22608-missing-outlook.txt")));
        Assert.Equal(StoreCheckOutcome.Unknown, result.Outcome);
        Assert.Contains("installed metadata", result.Reason);
    }
    [Theory]
    [InlineData("No updates found.")]
    [InlineData("Update available for Windows Camera")]
    [InlineData("✅ 'Another app' is already up to date")]
    [InlineData("Windows Camera ist auf dem neuesten Stand")]
    [InlineData("Checking updates…\n✅ 'Windows Camera' is already up to date\n✅ 'Windows Camera' is already up to date")]
    [InlineData("Checking updates…\n✅ 'Windows Camera' is already up to date\nError: Could not find installed product metadata.")]
    public void EmptyGlobalUnverifiedPositiveWrongNameLocalizedAndContradictoryOutputCannotAssertCurrent(string output)
    {
        Assert.NotEqual(StoreCheckOutcome.Current, StoreCliProtocol.ParseScoped("Microsoft.WindowsCamera_8wekyb3d8bbwe", "Windows Camera", new(0, output)).Outcome);
        Assert.NotEqual(StoreCheckOutcome.UpdateAvailable, StoreCliProtocol.ParseScoped("Microsoft.WindowsCamera_8wekyb3d8bbwe", "Windows Camera", new(0, output)).Outcome);
    }
    [Theory]
    [InlineData("exit")][InlineData("stderr")][InlineData("timeout")][InlineData("truncated")]
    public void FailedTransportCannotLendTrustToOtherwiseValidCurrentText(string failure)
    {
        var result = new StoreCliResult(0, Fixture("store-cli-22608-current-camera.txt"));
        result = failure switch { "exit" => result with { ExitCode = 1 }, "stderr" => result with { Error = "failed" },
            "timeout" => result with { TimedOut = true }, _ => result with { Truncated = true } };
        Assert.Equal(StoreCheckOutcome.Failed, StoreCliProtocol.ParseScoped("Microsoft.WindowsCamera_8wekyb3d8bbwe", "Windows Camera", result).Outcome);
    }
    [Fact]
    public void QueryArgumentVectorAlwaysContainsLiteralFalseApplyAndNoShellSyntax()
    {
        Assert.Equal(new[] { "update", "Microsoft.WindowsCamera_8wekyb3d8bbwe", "--apply", "false" },
            new StoreCliRequest(StoreCliOperation.Query, "Microsoft.WindowsCamera_8wekyb3d8bbwe").Arguments());
        Assert.Equal(new[] { "update", "XP89DCGQ3K6VLD", "--apply", "false" }, new StoreCliRequest(StoreCliOperation.Query, "XP89DCGQ3K6VLD").Arguments());
        Assert.Equal(new[] { "--help" }, new StoreCliRequest(StoreCliOperation.Help).Arguments());
        Assert.Equal(new[] { "update", "--help" }, new StoreCliRequest(StoreCliOperation.ScopedHelp).Arguments());
    }
    [Theory]
    [InlineData("--apply")][InlineData("Name of an app")][InlineData("x; store install app")]
    [InlineData("Microsoft.WindowsCamera_8wekyb3d8bbwe --apply true")][InlineData("https://apps.microsoft.com")]
    public void UntrustedQueryValuesCannotBecomeProcessArguments(string identity)
    { Assert.Throws<ArgumentException>(() => new StoreCliRequest(StoreCliOperation.Query, identity).Arguments()); }
}
