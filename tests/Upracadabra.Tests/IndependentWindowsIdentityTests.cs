using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Platform.Windows;
using Xunit;
using Upracadabra.Platform.Windows.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.AppUpdates;

namespace Upracadabra.Tests;

// Synthetic API data only: these tests never invoke Windows Installer or live inventory.
public sealed class IndependentWindowsIdentityTests
{
    [Theory]
    [InlineData("KeePassXC", "Other publisher", false)] [InlineData("KeePassXC", "Other publisher", true)]
    [InlineData("Other product", "KeePassXC Team", false)] [InlineData("Other product", "KeePassXC Team", true)]
    public async Task FreshGuardRejectsOriginalAndNewCrossKindContradictions(string name, string publisher, bool alreadyObserved)
    {
        var msi = IndependentInventoryBindingTests.KeePass();
        var joined = Assert.Single(InventoryReader.Merge([msi, IndependentInventoryBindingTests.KeePassRegistration(name, publisher)]));
        var guard = new NativeProductIdentityGuard((_, _) => Task.FromResult(joined.IdentityEvidence));
        await Assert.ThrowsAsync<InvalidOperationException>(() => guard.ValidateAsync(alreadyObserved ? joined : msi, "KeePassXCTeam.KeePassXC", default));
    }
    [Fact] public async Task FreshGuardAcceptsCoherentNewRegistryJoinForReviewedMsi()
    {
        var msi = IndependentInventoryBindingTests.KeePass();
        var joined = Assert.Single(InventoryReader.Merge([msi, IndependentInventoryBindingTests.KeePassRegistration()]));
        var guard = new NativeProductIdentityGuard((_, _) => Task.FromResult(joined.IdentityEvidence));
        await guard.ValidateAsync(msi, "KeePassXCTeam.KeePassXC", default);
        await guard.ValidateAsync(joined, "KeePassXCTeam.KeePassXC", default);
    }
    [Fact] public async Task RepeatedUncooperativeMsiReadsRetainOneActualWorker()
    {
        using var release = new ManualResetEventSlim(); var api = new StallingMsi(release);
        var source = new MsiFamilyInventorySource(api, TimeSpan.FromMilliseconds(40));
        try
        {
            var first = source.ReadAsync(default); await api.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.NotEmpty((await first).CoverageWarnings);
            for (var i = 0; i < 3; i++) Assert.NotEmpty((await source.ReadAsync(default)).CoverageWarnings);
            Assert.Equal(1, api.Calls);
        }
        finally { release.Set(); await api.Exited.Task.WaitAsync(TimeSpan.FromSeconds(3)); }
    }
    private sealed class StallingMsi(ManualResetEventSlim release) : IMsiFamilyApi
    {
        public int Calls;
        public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously), Exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? RelatedProduct(uint index) { Interlocked.Increment(ref Calls); Started.TrySetResult(); try { release.Wait(); return null; } finally { Exited.TrySetResult(); } }
        public string? ProductProperty(string code, string property) => throw new InvalidOperationException("Unexpected query");
    }
    [Fact] public async Task PreparationAndApplyBothEnterFreshGuardBeforeNativeApis()
    {
        var app = IndependentInventoryBindingTests.Notepad() with { ProductCode = "Notepad++", Channel = "", Architecture = "x64", InstallerType = "exe", IdentityEvidence = [] };
        var result = new CatalogResult(MatchConfidence.High, CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId, "Notepad++.Notepad++", "9.0", "", "x64", "exe", null), VersionRelation.Greater, DateTimeOffset.UtcNow, "synthetic");
        var row = NativeScanFixture.Available(new AppRow(app, result, AppStatus.UpdateAvailable, false));
        var guard = new RejectingGuard(); var backend = new WinGetAppUpdateBackend(guard, attempts: new UpdateAttemptCoordinator(new FileUpdateAttemptJournal(Path.Combine(Path.GetTempPath(),"Upracadabra-identity-guard-"+Guid.NewGuid().ToString("N")))));
        var prepareError = await Assert.ThrowsAsync<AppUpdatePreparationException>(() => backend.PrepareAsync(row, null, default));
        var applyError = await Assert.ThrowsAsync<AppUpdatePreparationException>(() => backend.ApplyAsync(new(row, "fixture", [], [], false, DateTimeOffset.UtcNow), new Progress<AppUpdateProgress>(), default));
        foreach (var error in new[] { prepareError, applyError })
        {
            Assert.IsType<FixtureRejection>(error.InnerException);
            Assert.Equal(AppUpdatePreparationStage.InstalledIdentity, error.Failure.Stage);
            Assert.DoesNotContain(error.Failure.Steps, step => step.Stage == AppUpdatePreparationStage.SourceConnection);
        }
        Assert.Equal(2, guard.Calls);
    }
    private sealed class FixtureRejection : Exception;
    private sealed class RejectingGuard : INativeProductIdentityGuard
    {
        public int Calls;
        public Task ValidateAsync(InstalledApp app, string packageId, CancellationToken token) { Calls++; throw new FixtureRejection(); }
    }
    [Fact] public async Task ReadOnlyMsiCollectionRequiresInstalledMachineContextAndExactFields()
    {
        var api = new FixtureMsi(); var result = await new MsiFamilyInventorySource(api).ReadAsync(default);
        var app = Assert.Single(result.Apps);
        Assert.Equal("machine", app.Scope); Assert.Null(app.Architecture); Assert.Null(app.Channel);
        Assert.Equal("KeePassXCTeam.KeePassXC", IndependentIdentityRules.Resolve(app).Proof?.NativePackageId);
        Assert.DoesNotContain("LocalPackage", api.Queries);
        api.State = "1"; Assert.Empty((await new MsiFamilyInventorySource(api).ReadAsync(default)).Apps);
        api.State = "5"; api.Publisher = "other"; Assert.Empty((await new MsiFamilyInventorySource(api).ReadAsync(default)).Apps);
    }
    [Fact] public async Task ReadOnlyMsiCollectionCapsFamilyEnumerationAndReportsPartialCoverage()
    {
        var api = new FixtureMsi { NeverEnds = true };
        var result = await new MsiFamilyInventorySource(api).ReadAsync(default);
        Assert.NotEmpty(result.CoverageWarnings); Assert.InRange(api.Enumerations, 1, 257);
    }
    [Fact] public async Task FreshNativeGuardRejectsNewContradictoryProofEvenWhenScanHadNone()
    {
        var app = IndependentInventoryBindingTests.Notepad() with { ProductCode = "Notepad++", IdentityEvidence = [] };
        var witnesses = IndependentInventoryBindingTests.Notepad().IdentityEvidence;
        var guard = new NativeProductIdentityGuard((_, _) => Task.FromResult(witnesses));
        await Assert.ThrowsAsync<InvalidOperationException>(() => guard.ValidateAsync(app, "Mozilla.Firefox", default));
        await guard.ValidateAsync(app, "Notepad++.Notepad++", default);
    }
    [Fact] public async Task FreshNativeGuardRejectsChangedOrMissingWitnessAndReadFailure()
    {
        var app = IndependentInventoryBindingTests.Notepad();
        foreach (var witnesses in new IReadOnlyList<InstalledIdentityEvidence>[] { [], [app.IdentityEvidence[0] with { Publisher = "other" }], [app.IdentityEvidence[0] with { Version = "8.8.0" }] })
        {
            var guard = new NativeProductIdentityGuard((_, _) => Task.FromResult(witnesses));
            await Assert.ThrowsAsync<InvalidOperationException>(() => guard.ValidateAsync(app, "Notepad++.Notepad++", default));
        }
        await Assert.ThrowsAsync<IOException>(() => new NativeProductIdentityGuard((_, _) => throw new IOException("fixture")).ValidateAsync(app, "Notepad++.Notepad++", default));
    }
    [Fact] public async Task FreshGuardRejectsChangedLocalArpKeyOrOwnerRoot()
    {
        var native = RegistryInventoryParser.Parse(new("Microsoft Copilot", "Copilot", "155.0.4283.45", "Microsoft Corporation",
            "machine", "32", false, @"C:\Copilot"))!;
        var local = new InstalledApp("product:microsoft copilot:machine", "Copilot", "Microsoft Corporation", "155.0.4283.45",
            null, "machine", "", ["WinGet"])
        { ProductCode = "microsoft copilot", IdentityEvidence = [new("winget-arp", "ARP\\Machine\\X86\\Microsoft Copilot",
            "Copilot", "Microsoft Corporation", "155.0.4283.45", "machine")] };
        var app = Assert.Single(InventoryReader.Merge([local, native]));
        var evidence = app.IdentityEvidence.ToArray();
        await new NativeProductIdentityGuard((_, _) => Task.FromResult<IReadOnlyList<InstalledIdentityEvidence>>(evidence))
            .ValidateAsync(app, "Microsoft.Copilot", default);
        foreach (var changed in new[] { evidence[0] with { Key = "ARP\\Machine\\X64\\Microsoft Copilot" },
                     evidence[1] with { PayloadRoot = @"C:\OtherCopilot" } })
        {
            var witnesses = (InstalledIdentityEvidence[])evidence.Clone();
            witnesses[changed.Kind == "winget-arp" ? 0 : 1] = changed;
            await Assert.ThrowsAsync<InvalidOperationException>(() => new NativeProductIdentityGuard((_, _) =>
                Task.FromResult<IReadOnlyList<InstalledIdentityEvidence>>(witnesses)).ValidateAsync(app, "Microsoft.Copilot", default));
        }
    }
    private sealed class FixtureMsi : IMsiFamilyApi
    {
        public string State = "5", Publisher = "KeePassXC Team"; public bool NeverEnds; public int Enumerations;
        public List<string> Queries = [];
        public string? RelatedProduct(uint index) { Enumerations++; return index == 0 || NeverEnds ? "{11111111-2222-3333-4444-555555555555}" : null; }
        public string? ProductProperty(string code, string property)
        { Queries.Add(property); return property switch { "State" => State, "InstalledProductName" => "KeePassXC", "Publisher" => Publisher, "VersionString" => "2.7.10", _ => throw new InvalidOperationException("Unreviewed query") }; }
    }
    [Fact] public void EvidenceCollectionMustBeImmutableAndBounded()
    {
        var app = IndependentInventoryBindingTests.Notepad(); var original = app.IdentityEvidence[0];
        var values = new[] { original }; var copy = app with { IdentityEvidence = values }; values[0] = original with { Publisher = "other" };
        Assert.Equal(original, copy.IdentityEvidence[0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => app with { IdentityEvidence = Enumerable.Repeat(original, 33).ToArray() });
    }

    [Fact] public void MsiProofMustBelongToExactProductCodeAndRawVersion()
    {
        var app = IndependentInventoryBindingTests.KeePass();
        Assert.Null(IndependentIdentityRules.Resolve(app with { ProductCode = Guid.Empty.ToString("B") }).Proof);
        Assert.True(IndependentIdentityRules.Resolve(app with { InstalledVersion = "2.7.11" }).Ambiguous);
    }

    [Fact] public void ModifiedStrongPublisherWitnessCannotBeHiddenByValidFirstWitness()
    {
        var app = IndependentInventoryBindingTests.Notepad();
        var bad = app.IdentityEvidence[0] with { Publisher = "other publisher" };
        Assert.True(IndependentIdentityRules.Resolve(app with { IdentityEvidence = [app.IdentityEvidence[0], bad] }).Ambiguous);
    }
}
