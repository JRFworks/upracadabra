using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Xunit;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Refresh;
using Upracadabra.Platform.Windows;

namespace Upracadabra.Tests;

// Synthetic registrations, not captured host inventories or cross-machine validation.
public sealed class IndependentInventoryBindingTests
{
    internal static InstalledApp Notepad(string? version = "8.7.9") => RegistryInventoryParser.Parse(
        new("Notepad++", "Notepad++ (64-bit x64)", version, "Notepad++ Team", "machine", "64", false))!;
    internal static InstalledApp KeePassRegistration(string name = "KeePassXC", string publisher = "KeePassXC Team", string scope = "machine", string? code = null) =>
        RegistryInventoryParser.Parse(new(code ?? KeePass().ProductCode!, name, "2.7.10", publisher, scope, "64", false))!;

    [Theory] [InlineData("KeePassXC", "Other publisher")] [InlineData("Other product", "KeePassXC Team")]
    public void SameProductRegistryAndMsiDisagreementsRemainAmbiguous(string name, string publisher)
    {
        var app = Assert.Single(InventoryReader.Merge([KeePass(), KeePassRegistration(name, publisher)]));
        Assert.Equal(2, app.IdentityEvidence.Count);
        Assert.True(IndependentIdentityRules.Resolve(app).Ambiguous);
        Assert.True(IndependentIdentityRules.ConflictsWithNative(app, "KeePassXCTeam.KeePassXC"));
        var native = new CatalogResult(MatchConfidence.High, CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId, "KeePassXCTeam.KeePassXC", "2.7.12", "", "x64", "msi", null), VersionRelation.Greater, DateTimeOffset.UtcNow, "synthetic native");
        Assert.False(AppUpdateEligibility.CanReview(new(app with { Channel = "", Architecture = "x64", InstallerType = "msi" }, native, AppStatus.UpdateAvailable, false), DateTimeOffset.UtcNow));
    }

    [Fact] public void MatchingMsiRegistryJoinDoesNotJoinOtherScopesOrProductCodes()
    {
        var apps = InventoryReader.Merge([KeePass(), KeePassRegistration(), KeePassRegistration(publisher: "Other publisher", scope: "user"),
            KeePassRegistration(publisher: "Other publisher", code: "{99999999-2222-3333-4444-555555555555}")]);
        Assert.Equal(3, apps.Count);
        var joined = Assert.Single(apps, x => x.IdentityEvidence.Count == 2);
        Assert.False(IndependentIdentityRules.Resolve(joined).Ambiguous);
        Assert.Equal("KeePassXCTeam.KeePassXC", IndependentIdentityRules.Resolve(joined).Proof?.NativePackageId);
    }

    [Theory] [InlineData(null)] [InlineData("")] [InlineData(" \t")]
    public async Task BlankRawVersionSurvivesRepeatedMergeAndReferenceBinding(string? raw)
    {
        var parsed = Notepad(raw); var app = Assert.Single(InventoryReader.Merge(InventoryReader.Merge([parsed, parsed])));
        Assert.Equal(raw, app.InstalledVersion); Assert.False(app.ConflictingVersions);
        Assert.False(IndependentIdentityRules.Resolve(app).Ambiguous);
        var result = await Resolver().ResolveAsync(app, default); var row = AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow);
        Assert.Equal("9.0", result.DisplayLatest?.Version); Assert.Equal(VersionRelation.Unknown, result.DisplayLatest?.Relation);
        Assert.Equal(AppStatus.UnknownVersion, row.Status); Assert.NotNull(ProviderPagePolicy.GetAction(row, DateTimeOffset.UtcNow));
        var binding = result.DisplayLatest!.Binding; Assert.Equal(raw, binding.InstalledVersion); Assert.True(binding.Binds(app));
        Assert.False(binding.Binds(app with { InstalledVersion = raw is null ? "" : null }));
    }

    [Fact] public async Task ExactRegistrationResolvesWithoutNativeIdentifier()
    {
        var app = Notepad();
        var result = await Resolver().ResolveAsync(app, default);
        Assert.Equal("9.0", result.DisplayLatest?.Version);
        Assert.Equal(VersionRelation.Greater, result.DisplayLatest?.Relation);
        Assert.Null(result.NativeBinding); Assert.Null(result.Latest);
        Assert.Equal(MatchConfidence.None, result.Confidence);
        Assert.Null(app.Architecture); Assert.Null(app.Channel);
        Assert.True(result.DisplayLatest!.Binding.Binds(app));
        Assert.NotNull(ProviderPagePolicy.GetAction(AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow), DateTimeOffset.UtcNow));
    }

    [Fact] public async Task ExactRegistrationRetainsReferenceWithMalformedRawVersion()
    {
        var result = await Resolver().ResolveAfterSourceFailureAsync(Notepad("version 8"), default);
        Assert.Equal("9.0", result.DisplayLatest?.Version);
        Assert.Equal(VersionRelation.Unknown, result.DisplayLatest?.Relation);
    }

    [Fact] public async Task IndependentNewerIsVisibleWithUnknownNativeChannel()
    {
        var app = Notepad(); var result = await Resolver().ResolveAsync(app, default);
        Assert.Equal(AppStatus.UpdateAvailable, AppStatusEvaluator.Evaluate(app, result, DateTimeOffset.UtcNow).Status);
    }

    [Theory]
    [InlineData("Notepad++ (32-bit x86)", "32")]
    [InlineData("Notepad++ (64-bit x64)", "64")]
    [InlineData("Notepad++ (ARM 64-bit)", "64")]
    public void ReviewedEditionsRetainFacts(string name, string view)
    {
        var app = RegistryInventoryParser.Parse(new("Notepad++", name, "8.7.9", "Notepad++ Team", "machine", view, false))!;
        Assert.Equal("Notepad++.Notepad++", IndependentIdentityRules.Resolve(app).Proof?.NativePackageId);
        Assert.Null(app.Architecture); Assert.Null(app.Channel);
        Assert.Equal(view, Assert.Single(app.IdentityEvidence).View);
    }

    [Theory]
    [InlineData("Notepad++", "Notepad++ (64-bit x64)", "Other", "machine", "64")]
    [InlineData("Other", "Notepad++ (64-bit x64)", "Notepad++ Team", "machine", "64")]
    [InlineData("Notepad++", "Notepad++", "Notepad++ Team", "machine", "64")]
    [InlineData("Notepad++", "Notepad++ (64-bit x64)", "Notepad++ Team", "user", "64")]
    [InlineData("Notepad++", "Notepad++ (64-bit x64)", "Notepad++ Team", "machine", "32")]
    public void StrictRegistrationNegatives(string key, string name, string publisher, string scope, string view)
        => Assert.Null(IndependentIdentityRules.Resolve(RegistryInventoryParser.Parse(new(key, name, "8.7.9", publisher, scope, view, false))!).Proof);

    [Theory]
    [InlineData("x86", "32", "en-US", "user")]
    [InlineData("x64", "64", "de", "machine")]
    [InlineData("AArch64", "64", "zh-CN", "user")]
    public void EsrProofRetainsLocaleAndScope(string arch, string view, string locale, string scope)
    {
        var app = Firefox(true, arch, view, locale, scope);
        var proof = IndependentIdentityRules.Resolve(app).Proof;
        Assert.Equal("esr", proof?.ReleaseChannel); Assert.True(proof?.ComparisonSupported);
        Assert.Contains(locale, app.IdentityEvidence[0].Key); Assert.Null(app.Architecture); Assert.Null(app.Channel);
    }
    internal static InstalledApp Firefox(bool esr, string arch = "x64", string view = "64", string locale = "en-US", string scope = "user") =>
        RegistryInventoryParser.Parse(new($"Mozilla Firefox 128.10.0{(esr ? " ESR" : "")} ({arch} {locale})",
            $"Mozilla Firefox{(esr ? " ESR" : "")} ({arch} {locale})", "128.10.0", "Mozilla", scope, view, false))!;

    [Fact] public void FirefoxReleaseOrBetaAndKeePassSnapshotCannotProveStableChannel()
    {
        Assert.False(IndependentIdentityRules.Resolve(Firefox(false)).Proof?.ComparisonSupported);
        var app = KeePass();
        Assert.False(IndependentIdentityRules.Resolve(app).Proof?.ComparisonSupported);
        Assert.Equal("KeePassXCTeam.KeePassXC", IndependentIdentityRules.Resolve(app).Proof?.NativePackageId);
    }
    internal static InstalledApp KeePass() => new("product:{11111111-2222-3333-4444-555555555555}:machine", "KeePassXC", "KeePassXC Team", "2.7.10", null, "machine", null, ["synthetic MSI"])
        { ProductCode = "{11111111-2222-3333-4444-555555555555}", IdentityEvidence = [new("msi", "{11111111-2222-3333-4444-555555555555}", "KeePassXC", "KeePassXC Team", "2.7.10", "machine", UpgradeCode: IndependentIdentityRules.KeePassUpgradeCode, ProductState: 5)] };

    [Fact] public void MsiAndFirefoxNegativeWitnessesDoNotMatch()
    {
        var app = KeePass(); var witness = app.IdentityEvidence[0];
        foreach (var bad in new[] { witness with { ProductState = 1 }, witness with { Scope = "user" }, witness with { UpgradeCode = Guid.Empty.ToString("B") }, witness with { Publisher = "Other" }, witness with { Name = "KeePassX" } })
            Assert.Null(IndependentIdentityRules.Resolve(app with { IdentityEvidence = [bad] }).Proof);
        app = Firefox(true); witness = app.IdentityEvidence[0];
        foreach (var bad in new[] { witness with { Publisher = "Mozilla Corporation" }, witness with { Version = "128.11.0" }, witness with { Name = "Mozilla Firefox (x64 en-US)" }, witness with { Key = "Mozilla Firefox Developer Edition 128.10.0 (x64 en-US)" } })
            Assert.Null(IndependentIdentityRules.Resolve(app with { IdentityEvidence = [bad] }).Proof);
    }

    [Fact] public async Task BindingRejectsChangedWitnessAndEveryOriginalSnapshotField()
    {
        var app = Notepad(); var binding = (await Resolver().ResolveAsync(app, default)).DisplayLatest!.Binding;
        foreach (var changed in new[] { app with { Identity = "other" }, app with { InstalledVersion = "8.7.9.0" }, app with { Architecture = "x64" }, app with { Channel = "" }, app with { Scope = "user" }, app with { Name = "Other" }, app with { Publisher = "Other" }, app with { IdentityEvidence = [app.IdentityEvidence[0] with { View = "32" }] }, app with { IdentityEvidenceIncomplete = true } })
            Assert.False(binding.Binds(changed));
        Assert.Null(binding.Channel); Assert.Equal("stable", binding.ReleaseChannel);
    }

    [Fact] public void MergeRetainsContradictoryWitnessesAndSeparateCopies()
    {
        var app = Notepad(); var other = Firefox(true) with { Identity = app.Identity, Scope = app.Scope };
        Assert.Equal(2, InventoryReader.Merge([app, other]).Count);
        other = other with { IdentityEvidence = [other.IdentityEvidence[0] with { Key = app.IdentityEvidence[0].Key, Scope = "machine" }] };
        var merged = Assert.Single(InventoryReader.Merge([app, other]));
        Assert.Equal(2, merged.IdentityEvidence.Count); Assert.True(IndependentIdentityRules.Resolve(merged).Ambiguous);
        Assert.Equal(2, InventoryReader.Merge([Firefox(true), Firefox(true, scope: "machine")]).Count);
    }
    [Fact] public void MergeCannotEraseContradictoryInstalledChannels()
    {
        var app = Notepad();
        var merged = Assert.Single(InventoryReader.Merge([app with { Channel = "" }, app with { Channel = "beta" }]));
        Assert.True(IndependentIdentityRules.Resolve(merged).Ambiguous);
    }

    [Fact] public void NativeEligibilityRejectsContradictoryIndependentProduct()
    {
        var app = Notepad() with { ProductCode = "Notepad++", Channel = "", Architecture = "x64", InstallerType = "exe" };
        var release = new ReleaseMetadata(ManifestResolver.PublicSourceId, "Mozilla.Firefox", "9.0", "", "x64", "exe", null);
        var result = new CatalogResult(MatchConfidence.High, CheckOutcome.Success, release, VersionRelation.Greater, DateTimeOffset.UtcNow, "synthetic native");
        Assert.False(AppUpdateEligibility.CanReview(new(app, result, AppStatus.UpdateAvailable, false), DateTimeOffset.UtcNow));
    }

    [Fact] public async Task CorrelationStallCannotPreventIndependentProgressOrLeakLatePublication()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var catalog = new BlockingCatalog(pending.Task); var app = Notepad() with { ProductCode = "Notepad++" };
        var reports = new List<CatalogResult>(); var progress = new ImmediateProgress(x => { lock (reports) reports.Add(x); });
        var resolver = Resolver(catalog);
        var result = await resolver.ResolveWithProgressAsync(app, true, progress, default).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("9.0", result.DisplayLatest?.Version); Assert.Null(result.NativeBinding); Assert.Equal(CheckOutcome.Failed, result.Outcome);
        Assert.Contains(reports, x => x.DisplayLatest?.Version == "9.0" && x.Outcome == CheckOutcome.NotChecked);
        var count = reports.Count; pending.SetResult(["Notepad++.Notepad++"]); await Task.Delay(30); Assert.Equal(count, reports.Count);
    }
    private sealed class ImmediateProgress(Action<CatalogResult> report) : IProgress<CatalogResult> { public void Report(CatalogResult value) => report(value); }
    [Fact] public async Task RepeatedStalledCorrelationAndThrownCorrelationRetainIndependentRelease()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var catalog = new BlockingCatalog(pending.Task); var resolver = Resolver(catalog); var app = Notepad() with { ProductCode = "Notepad++" };
        try
        {
            for (var i = 0; i < 3; i++) Assert.Equal("9.0", (await resolver.ResolveAsync(app, default)).DisplayLatest?.Version);
            Assert.Equal(1, catalog.Calls);
        }
        finally { pending.TrySetException(new IOException("synthetic late failure")); }
        Assert.Equal("9.0", (await Resolver(new BlockingCatalog(Task.FromException<IReadOnlyList<string>>(new IOException("synthetic identity failure")))).ResolveAsync(app, default)).DisplayLatest?.Version);
    }
    private sealed class BlockingCatalog(Task<IReadOnlyList<string>> pending) : EmptyCatalog
    { public int Calls; public override Task<IReadOnlyList<string>> FindIdentityAsync(string? code, string? family, CancellationToken token) { Calls++; return pending; } }

    internal static ProviderCatalogResolver Resolver(IReadOnlyCatalog? catalog = null) => new(catalog ?? new EmptyCatalog(),
        [new FixtureProvider()], DefaultMetadataProviders.Mappings, metadataBudget: TimeSpan.FromMilliseconds(100));
    internal sealed class FixtureProvider : IReleaseMetadataProvider
    {
        public string ProviderId => GitHubReleaseProvider.Id;
        public Task<ReleaseObservation> ObserveAsync(ProviderBinding binding, string? version, CancellationToken token) =>
            Task.FromResult(new ReleaseObservation(binding, "9.0", VersionRelation.Greater, ObservationState.Fresh,
                DateTimeOffset.UtcNow, null, null, new("https://notepad-plus-plus.org/downloads/"), "Synthetic fixture release"));
    }
    internal class EmptyCatalog : IReadOnlyCatalog
    {
        public virtual Task<IReadOnlyList<string>> FindIdentityAsync(string? code, string? family, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
        public virtual Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source, string id, string architecture, CancellationToken token) => Task.FromResult<IReadOnlyList<ReleaseMetadata>>([]);
        public virtual VersionRelation CompareVersions(ReleaseMetadata release, string version) => VersionRelation.Unknown;
        public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata release, string scope, string type, CancellationToken token) => Task.FromResult(release);
    }
}
