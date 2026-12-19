using Upracadabra.Core.Inventory;
using Upracadabra.Core.Store;
using Upracadabra.Platform.Windows.Store;
using Xunit;

namespace Upracadabra.Tests;
public sealed class StoreIdentityTests
{
    private sealed class Source : IStoreRegistrationSource
    {
        public IReadOnlyList<StoreMsixRegistration> Packages = [new(StorePrecedenceTests.Family, StorePrecedenceTests.FullName, "1.0.0.0", "x64", "Camera")];
        public IReadOnlyList<StoreDesktopRegistration> Desktop = [];
        public bool RegistryCurrent = true;
        public Task<IReadOnlyList<StoreMsixRegistration>> ReadPackagesAsync(string family, CancellationToken ct) => Task.FromResult(Packages);
        public Task<IReadOnlyList<StoreDesktopRegistration>> ReadDesktopAsync(CancellationToken ct) => Task.FromResult(Desktop);
        public Task<bool> IsRegistryCurrentAsync(InstalledApp app, CancellationToken ct) => Task.FromResult(RegistryCurrent);
        public void Reset(CancellationToken ct) { }
    }
    [Fact]
    public async Task ExactCurrentUserFamilyBindsLiveFullNameVersionAndArchitecture()
    {
        var source = new Source(); var reader = new WindowsStoreIdentityReader(source); var app = StorePrecedenceTests.NativeRow().Installed;
        var identity = await reader.ReadAsync(app, default);
        Assert.NotNull(identity); Assert.Equal(StorePrecedenceTests.Family, identity.QueryIdentity);
        Assert.True(await reader.IsCurrentAsync(app, identity, default));
        source.Packages = [source.Packages[0] with { Version = "2.0.0.0" }];
        Assert.False(await reader.IsCurrentAsync(app, identity, default));
    }
    [Theory]
    [InlineData("family")][InlineData("full")][InlineData("version")][InlineData("architecture")][InlineData("duplicate")][InlineData("scope")]
    public async Task AmbiguousOrChangedMsixIdentityIsUnknown(string fault)
    {
        var source = new Source(); var app = StorePrecedenceTests.NativeRow().Installed;
        var package = source.Packages[0];
        switch (fault)
        {
            case "family": package = package with { Family = "Other.App_0123456789abc" }; break;
            case "full": package = package with { FullName = "Other.App_1.0.0.0_x64__0123456789abc" }; break;
            case "version": package = package with { Version = "2.0.0.0" }; break;
            case "architecture": package = package with { Architecture = "arm64" }; break;
            case "duplicate": source.Packages = [package, package]; break;
            case "scope": app = app with { Scope = "machine" }; break;
        }
        if (fault != "duplicate") source.Packages = [package];
        Assert.Null(await new WindowsStoreIdentityReader(source).ReadAsync(app, default));
    }
    [Theory]
    [InlineData("valid")][InlineData("guid")][InlineData("scope")][InlineData("version")][InlineData("source")][InlineData("sku")][InlineData("duplicate")][InlineData("registry")]
    public async Task DesktopStoreSkuRequiresExactSingleInstalledCopyAndLiveRegistry(string fault)
    {
        const string guid = "{11111111-2222-3333-4444-555555555555}";
        var app = new InstalledApp("product:" + guid + ":user", "Fixture", "Fixture", "1.0.0", null, "user", null, ["fixture"]) { ProductCode = guid };
        var record = new StoreDesktopRegistration("XP89DCGQ3K6VLD", guid, "1.0.0", "user", "Microsoft PowerToys", "StoreEdgeFD");
        var source = new Source();
        switch (fault)
        {
            case "guid": record = record with { ProductCode = "{22222222-2222-3333-4444-555555555555}" }; break;
            case "scope": record = record with { Scope = "machine" }; break;
            case "version": record = record with { Version = "2.0.0" }; break;
            case "source": record = record with { SourceId = "other" }; break;
            case "sku": record = record with { ProductId = "Microsoft.PowerToys" }; break;
            case "registry": source.RegistryCurrent = false; break;
        }
        source.Desktop = fault == "duplicate" ? [record, record with { Scope = "machine" }] : [record];
        var reader = new WindowsStoreIdentityReader(source); var identity = await reader.ReadAsync(app, default);
        if (fault != "valid") { Assert.Null(identity); return; }
        Assert.Equal("XP89DCGQ3K6VLD", identity!.QueryIdentity);
        Assert.True(await reader.IsCurrentAsync(app, identity, default));
        source.RegistryCurrent = false; Assert.False(await reader.IsCurrentAsync(app, identity, default));
    }
}
