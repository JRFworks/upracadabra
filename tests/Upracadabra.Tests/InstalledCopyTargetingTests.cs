using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Xunit;

namespace Upracadabra.Tests;
public sealed class InstalledCopyTargetingTests
{
    private static InstalledApp App => new("ARP/Machine/X86/{old}", "A runtime", "Publisher", "8.0.6.33720", "x64", "machine", "", ["fixture"])
        { ProductCode = "{old}", InstallerType = "exe" };
    private static InstalledCopySnapshot Local => new("ARP", "8.0.6.33720", "", "machine", "exe", ["{old}"], []);
    private static InstalledCopySnapshot Native => Local with { PackageId = "Example.Runtime", Version = "8.0.6" };
    private static Task<InstalledCopyAssessment> Assess(Fake catalog, InstalledApp? app = null, CancellationToken ct = default) =>
        new InstalledCopyTargeting(catalog).AssessAsync(app ?? App, ManifestResolver.PublicSourceId, "Example.Runtime", ct);

    [Fact] public async Task UniqueRemoteIdCannotProveTheOldCopyWhenCompositeSelectsNewCopy()
    {
        var fake = new Fake { Scoped = new([Native with { Version = "8.0.32", ProductCodes = ["{new}"] }]) };
        var result = await Assess(fake);
        Assert.Equal(InstalledCopyState.DifferentCopy, result.State);
        Assert.Equal("8.0.6.33720", result.RawLocalVersion);
        Assert.Equal("8.0.32", result.MappedInstalledVersion);
        Assert.Contains("another installed copy (8.0.32)", result.Reason);
        Assert.Equal("machine", fake.Scope);
    }
    [Fact] public async Task ExactOriginalAllowsMappedVersionWithoutOverwritingRawEvidence()
    {
        var result = await Assess(new());
        Assert.Equal(InstalledCopyState.Exact, result.State);
        Assert.Equal("8.0.6.33720", result.RawInstalledVersion);
        Assert.Equal("8.0.6.33720", result.RawLocalVersion);
        Assert.Equal("8.0.6", result.MappedInstalledVersion);
    }
    [Fact] public async Task NewerSideBySideCopyIsAssessedSeparately()
    {
        var app = App with { Identity = "ARP/Machine/X86/{new}", ProductCode = "{new}", InstalledVersion = "8.0.32.12345" };
        var local = Local with { Version = app.InstalledVersion, ProductCodes = ["{new}"] };
        var result = await Assess(new() { Local = new([local]), Scoped = new([local with { PackageId = "Example.Runtime", Version = "8.0.32" }]) }, app);
        Assert.Equal(InstalledCopyState.Exact, result.State);
        Assert.Equal("8.0.32", result.MappedInstalledVersion);
    }
    [Theory]
    [InlineData(false, false, 0, InstalledCopyState.Missing)]
    [InlineData(true, false, 0, InstalledCopyState.Missing)]
    [InlineData(false, false, 2, InstalledCopyState.Ambiguous)]
    [InlineData(true, false, 2, InstalledCopyState.Ambiguous)]
    [InlineData(false, true, 1, InstalledCopyState.Ambiguous)]
    [InlineData(true, true, 1, InstalledCopyState.Ambiguous)]
    public async Task MissingAmbiguousAndTruncatedSearchesRemainExplicit(bool local, bool truncated, int count, InstalledCopyState expected)
    {
        var search = new InstalledCopySearch(Enumerable.Repeat(local ? Local : Native, count).ToArray(), truncated);
        var fake = local ? new Fake { Local = search } : new Fake { Scoped = search };
        Assert.Equal(expected, (await Assess(fake)).State);
    }
    [Fact] public async Task ScopeAndRawLocalVersionMustStillMatchOriginalRegistration()
    {
        foreach (var local in new[] { Local with { Scope = "user" }, Local with { Version = "8.0.7.1" }, Local with { ProductCodes = ["{different}"] } })
        {
            var fake = new Fake { Local = new([local]) };
            Assert.Equal(InstalledCopyState.Unknown, (await Assess(fake)).State);
            Assert.Null(fake.Scope);
        }
    }
    [Fact] public async Task NativeMetadataCannotQuietlyChangePackageChannelScopeOrTechnology()
    {
        foreach (var native in new[] { Native with { PackageId = "Wrong.Package" }, Native with { Channel = "beta" }, Native with { Scope = "user" }, Native with { InstallerType = "msi" }, Native with { Version = "unknown" } })
            Assert.Equal(InstalledCopyState.Unknown, (await Assess(new() { Scoped = new([native]) })).State);
    }
    [Fact] public async Task MultipleNativeProductCodesAreAmbiguousRatherThanProofOfBundleOwnership()
    {
        Assert.Equal(InstalledCopyState.Ambiguous, (await Assess(new() { Scoped = new([Native with { ProductCodes = ["{old}", "{new}"] }]) })).State);
    }
    [Fact] public async Task NoNativeIdentifiersRemainUnknown()
    {
        Assert.Equal(InstalledCopyState.Unknown, (await Assess(new() { Scoped = new([Native with { ProductCodes = [] }]) })).State);
    }
    [Fact] public async Task PackageFamilyMatchIsExactAndCaseInsensitive()
    {
        var app = App with { ProductCode = null, PackageFamilyName = "Example_family" };
        var local = Local with { ProductCodes = [], PackageFamilyNames = ["example_FAMILY"] };
        Assert.Equal(InstalledCopyState.Exact, (await Assess(new() { Local = new([local]), Scoped = new([local with { PackageId = "Example.Runtime", Version = "8.0.6" }]) }, app)).State);
        Assert.Equal(InstalledCopyState.DifferentCopy, (await Assess(new() { Local = new([local]), Scoped = new([Native with { ProductCodes = [], PackageFamilyNames = ["Other_family"] }]) }, app)).State);
    }
    [Fact] public async Task CatalogFailuresAreExplicitAndCancellationPropagates()
    {
        Assert.Equal(InstalledCopyState.Failed, (await Assess(new() { Error = new InvalidOperationException("inert failure") })).State);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Assess(new(), ct: cancel.Token));
    }
    [Fact] public async Task UnknownScopeDoesNotChooseMachineOrInferArchitectureFromRegistryView()
    {
        var fake = new Fake();
        Assert.Equal(InstalledCopyState.Unknown, (await Assess(fake, App with { Scope = null })).State);
        Assert.Null(fake.Scope);
    }
    [Fact] public async Task ProductionWinGetClientActuallyRunsInstalledAwareAssessmentWithInertCatalog()
    {
        var fake = new Fake { Scoped = new([Native with { ProductCodes = ["{new}"], Version = "8.0.32" }]) };
        var result = await new Upracadabra.Platform.Windows.WinGetClient(fake).AssessInstalledCopyAsync(App, ManifestResolver.PublicSourceId, "Example.Runtime", default);
        Assert.Equal(InstalledCopyState.DifferentCopy, result?.State);
        Assert.Equal("machine", fake.Scope);
    }
    internal static InstalledApp Msix(string? scope = "user") => new("family:Example.App_family:user", "Example packaged app", "Example", "1.2.3.4", "x64", scope, "", ["current-user OS fixture"])
        { PackageFamilyName = "Example.App_family", InstallerType = "msix" };
    internal static InstalledCopySnapshot MsixLocal => new("Example.App_family", "1.2.3.4", "", "unknown", "msix", [], ["Example.App_family"]);
    internal static CurrentUserMsixRegistration OsMsix => new("Example.App_family", "Example.App_1.2.3.4_x64__family", "1.2.3.4");

    [Theory]
    [InlineData("user")]
    [InlineData(null)]
    public async Task ExactCurrentUserOsRegistrationEstablishesMsixUserScopeWhenNativeScopeIsUnknown(string? scope)
    {
        var app = Msix(scope);
        var fake = new Fake { Local = new([MsixLocal]), Scoped = new([MsixLocal with { PackageId = "Example.Runtime" }]), Os = [OsMsix] };
        var result = await Assess(fake, app);
        Assert.Equal(InstalledCopyState.Exact, result.State);
        Assert.Equal("user", fake.Scope);
        Assert.Equal("Example.App_family", Assert.Single(fake.OsQueries));
        Assert.Equal("1.2.3.4", result.RawInstalledVersion);
        Assert.Equal("1.2.3.4", result.RawLocalVersion);
        Assert.Equal(scope, app.Scope);
        Assert.Contains("raw local scope: unknown", result.Reason);
        Assert.Contains("raw scoped native scope: unknown", result.Reason);
        Assert.Contains("proven scope: user", result.Reason);
        Assert.Contains(OsMsix.FullName, result.Reason);
    }
    [Theory]
    [InlineData("missing", InstalledCopyState.Missing)]
    [InlineData("wrong-family", InstalledCopyState.Unknown)]
    [InlineData("changed-version", InstalledCopyState.Unknown)]
    [InlineData("multiple", InstalledCopyState.Ambiguous)]
    [InlineData("changed-registration", InstalledCopyState.Unknown)]
    public async Task MissingWrongMultipleOrChangedOsMsixCannotCertifyUnknownNativeScope(string kind, InstalledCopyState state)
    {
        var app = Msix();
        if (kind == "changed-registration") app = app with { IdentityEvidence = [new("msix", OsMsix.PackageFamilyName, app.Name, app.Publisher, app.InstalledVersion, "user", FullName: "Example.App_other_registration")] };
        IReadOnlyList<CurrentUserMsixRegistration> os = kind switch
        {
            "missing" => [],
            "wrong-family" => [OsMsix with { PackageFamilyName = "Other.App_family" }],
            "changed-version" => [OsMsix with { Version = "1.2.3.5" }],
            "multiple" => [OsMsix, OsMsix],
            _ => [OsMsix]
        };
        var fake = new Fake { Local = new([MsixLocal]), Scoped = new([MsixLocal with { PackageId = "Example.Runtime" }]), Os = os };
        Assert.Equal(state, (await Assess(fake, app)).State);
        Assert.Null(fake.Scope);
    }
    [Theory]
    [InlineData("machine", "unknown", "msix", "user")]
    [InlineData("user", "machine", "msix", "user")]
    [InlineData(null, "unknown", "exe", "user")]
    [InlineData("machine", "unknown", "exe", "user")]
    [InlineData("user", "unknown", "exe", "user")]
    [InlineData("user", "unknown", "msix", "machine")]
    public async Task MsixOsProofNeverOverridesConflictingMachineScopeOrUnknownClassicScope(string? rowScope, string localScope, string type, string nativeScope)
    {
        var app = Msix(rowScope) with { InstallerType = type };
        var local = MsixLocal with { Scope = localScope, InstallerType = type };
        var fake = new Fake { Local = new([local]), Scoped = new([local with { PackageId = "Example.Runtime", Scope = nativeScope }]), Os = [OsMsix] };
        Assert.Equal(InstalledCopyState.Unknown, (await Assess(fake, app)).State);
        if (type != "msix") Assert.Empty(fake.OsQueries);
        if (nativeScope != "machine") Assert.Null(fake.Scope);
    }
    private sealed class Fake : IInstalledCopyCatalog
    {
        public InstalledCopySearch Local { get; init; } = new([InstalledCopyTargetingTests.Local]);
        public InstalledCopySearch Scoped { get; init; } = new([Native]);
        public string? Scope { get; private set; }
        public IReadOnlyList<CurrentUserMsixRegistration> Os { get; init; } = [];
        public List<string> OsQueries { get; } = [];
        public Task<IReadOnlyList<CurrentUserMsixRegistration>> FindCurrentUserMsixAsync(string family, CancellationToken ct) { OsQueries.Add(family); return Task.FromResult(Os); }
        public Exception? Error { get; init; }
        public Task<InstalledCopySearch> FindLocalAsync(InstalledApp app, CancellationToken ct) => Error is null ? Task.FromResult(Local) : Task.FromException<InstalledCopySearch>(Error);
        public Task<InstalledCopySearch> FindScopedAsync(InstalledApp app, string sourceId, string id, string scope, CancellationToken ct) { Scope = scope; return Task.FromResult(Scoped); }
    }
}
