using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Xunit;

namespace Upracadabra.Tests;

public sealed class PackageLogoTests
{
    private const string Family = "Example.Editor_0123456789abc";
    private const string Full = "Example.Editor_1.2.0.0_x64__0123456789abc";

    private static AppRow Example()
    {
        var app = new InstalledApp("sample", "Editor", "Example", "1.2.0.0", "x64", "user", "", ["fixture"])
        {
            PackageFamilyName = Family.ToLowerInvariant(), InstallerType = "msix",
            IdentityEvidence = [new("msix", Family, "Example.Editor", "Example", "1.2.0.0", "user",
                PublisherIdentity: "CN=Example", FullName: Full, Architecture: "x64")]
        };
        return new(app, new(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown,
            DateTimeOffset.UtcNow, "fixture"), AppStatus.Unmatched, false);
    }

    [Fact]
    public void LogoRequiresOneConsistentCurrentUserRegistration()
    {
        var row = Example();
        var app = row.Installed;
        var witness = app.IdentityEvidence[0];
        var key = new PackageLogoKey(Full, Family, "CN=Example");
        Assert.Equal(key, PackageLogoKey.For(row));
        Assert.Equal(key, PackageLogoKey.For(row with { Installed = app with { IdentityEvidence =
            [witness, witness with { Kind = "winget-msix", FullName = Full.ToLowerInvariant() }] } }));
        Assert.Null(PackageLogoKey.For(row with { IsStale = true }));
        Assert.Null(PackageLogoKey.For(row with { Catalog = row.Catalog with { IdentityConflict = true } }));
        foreach (var invalid in new[]
        {
            app with { InstalledVersion = "2.0" }, app with { InstallerType = "exe" },
            app with { PackageFamilyName = "Other_0123456789abc" }, app with { Scope = "machine" },
            app with { IdentityEvidenceIncomplete = true }, app with { Architecture = "arm64" },
            app with { IdentityEvidence = [witness with { Kind = "winget-msix" }] },
            app with { IdentityEvidence = [witness with { FullName = @"..\Example.Editor_1.2.0.0_x64__0123456789abc" }] },
            app with { IdentityEvidence = [witness with { PublisherIdentity = null }] },
            app with { IdentityEvidence = [witness, witness with { Kind = "winget-msix", FullName = "Other" }] }
        })
            Assert.Null(PackageLogoKey.For(row with { Installed = invalid }));
    }

    [Fact]
    public async Task LongListsRetainRecentlyUsedDesktopAndPackageIcons()
    {
        var calls = 0;
        var cache = new AppLogoCache((_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<System.Windows.Media.Imaging.BitmapSource?>(null);
        });
        var desktop = new DesktopLogoKey("Editor", "machine", "64", "Editor", "Example", "1.1");
        var package = PackageLogoKey.For(Example())!;
        await cache.GetAsync(desktop);
        await cache.GetAsync(package);
        for (var i = 0; i < AppLogoCache.Capacity - 2; i++)
            await cache.GetAsync(package with { FullName = "example" + i });
        await cache.GetAsync(desktop);
        await cache.GetAsync(package with { FullName = "next" });
        await cache.GetAsync(desktop);
        Assert.Equal(AppLogoCache.Capacity + 1, calls);
        await cache.GetAsync(package);
        Assert.Equal(AppLogoCache.Capacity + 2, calls);
    }

    [Fact]
    public async Task ConcurrentLogoRequestsShareWorkAndFailuresFallBackWithoutBlockingOtherRows()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var cache = new AppLogoCache(async (_, token) =>
        {
            if (Interlocked.Increment(ref calls) == 2) started.SetResult();
            await complete.Task.WaitAsync(token);
            throw new InvalidOperationException("Simulated missing logo");
        });
        var key = PackageLogoKey.For(Example())!;
        var first = cache.GetAsync(key);
        Assert.Same(first, cache.GetAsync(key));
        var second = cache.GetAsync(key with { FullName = "Second" });
        var third = cache.GetAsync(key with { FullName = "Third" });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, Volatile.Read(ref calls));
        complete.SetResult();
        Assert.All(await Task.WhenAll(first, second, third), Assert.Null);
        Assert.Same(first, cache.GetAsync(key));
        Assert.Equal(3, Volatile.Read(ref calls));
    }
}
