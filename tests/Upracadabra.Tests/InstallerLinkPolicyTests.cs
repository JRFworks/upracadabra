using Upracadabra.Core.Catalog;
using Xunit;

namespace Upracadabra.Tests;

public class InstallerLinkPolicyTests
{
    private static readonly ReleaseMetadata Selected = new("winget", "Example.App", "1.10", "stable", "x64", "exe", new("https://example.invalid/installer.exe"));

    [Fact] public void ExactSafeTupleIsAccepted() => Assert.True(InstallerLinkPolicy.IsExactInstaller(Selected, Selected));

    [Fact] public void WrongTupleIsRejected()
    {
        foreach (var different in new[] {
            Selected with { SourceId = "other" }, Selected with { PackageId = "Other.App" },
            Selected with { Version = "different" }, Selected with { Channel = "beta" },
            Selected with { Architecture = "x86" }, Selected with { InstallerType = "msi" },
            Selected with { Scope = "machine" } })
            Assert.False(InstallerLinkPolicy.IsExactInstaller(Selected, different));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://example.invalid/installer.exe")]
    [InlineData("file:///C:/installer.exe")]
    [InlineData("https://user:password@example.invalid/installer.exe")]
    [InlineData("https://example.invalid/installer%0A.exe")]
    [InlineData("https://example.invalid/installer.exe\n")]
    [InlineData("relative/installer.exe")]
    public void UnsafeOrMissingUriIsRejected(string? raw)
    {
        var uri = raw is null ? null : new Uri(raw, UriKind.RelativeOrAbsolute);
        Assert.False(InstallerLinkPolicy.IsExactInstaller(Selected, Selected with { InstallerUri = uri }));
    }
}
