using System.Windows.Controls;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Store;
using Upracadabra.Platform.Windows.Store;
using Xunit;

namespace Upracadabra.Tests;

public sealed class DesktopStoreChecksTests
{
    private const string Code = "{AAAAAAAA-BBBB-CCCC-DDDD-111111111111}";
    private const string Version = "0.102.3101.0";
    private static InstalledApp App => RegistryInventoryParser.Parse(new(Code, "PowerToys (Preview) x64",
        Version, "Microsoft Corporation", "user", "32", false, ""))!;
    private static Task<bool> Yes(DesktopStoreTerms? terms) => Task.FromResult(true);
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
        "Fixtures", $"store-cli-22608-{name}.txt"));
    private const string Offer = "Checking updates…\nChecking updates for Microsoft PowerToys…\n" +
        "🔄 Update available for 'Microsoft PowerToys'\nWould you like to apply the update? [y/n] (y):\n" +
        "Failed to read input in non-interactive mode.";

    private sealed class Fake : IDesktopCatalog, IDesktopApproval, IStoreCliRunner, IInventoryReader, ICatalogResolver
    {
        public DesktopStoreTerms Terms { get; set; } = new("StoreEdgeFD", true, true, 1, "Terms of Transaction",
            "https://aka.ms/microsoft-store-terms-of-transaction", "");
        public StoreDesktopRegistration? Match = new(PowerToysStore.Sku, Code, Version, "user", PowerToysStore.StoreName, "StoreEdgeFD");
        public bool Closed = true, BadHelp, Throw;
        public int InventoryReads, RegistryReads, InvalidAt, References, Grants, Searches;
        public string Output = Fixture("current-powertoys");
        public readonly List<StoreCliRequest> Requests = [];
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Cleared = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? Pause;
        public string? SlowQuery;
        public Guid[] Codes = [];
        public StoreDesktopRegistration[] Extra = [];
        public byte[]? Saved;
        public bool FailSave, FailClear, Corrupt;
        Task<byte[]?> IDesktopApproval.ReadAsync(CancellationToken token) => Corrupt ? throw new InvalidDataException() : Task.FromResult(Saved);
        public Task SaveAsync(byte[] fingerprint, CancellationToken token)
        {
            if (FailSave) throw new IOException();
            Saved = fingerprint;
            return Task.CompletedTask;
        }
        public void Clear()
        {
            if (FailClear) throw new IOException();
            Saved = null;
        }
        public bool Accepted
        {
            get;
            set
            {
                field = value;
                if (value) Grants++;
                else Cleared.TrySetResult();
            }
        }
        public DesktopStoreChecks Check(TimeSpan? budget = null) => new(this,
            () => { References++; return this; }, this,
            (app, _) => Task.FromResult(app.ProductCode != Code || ++RegistryReads != InvalidAt), budget);
        public async Task<IReadOnlyList<StoreDesktopRegistration>> FindAsync(IReadOnlyList<Guid> codes, CancellationToken token)
        {
            Searches++;
            Codes = codes.ToArray();
            Assert.Equal(Terms.Count > 0, Accepted);
            Started.TrySetResult();
            if (Pause is not null) await Pause.Task;
            if (Throw) throw new UnauthorizedAccessException();
            return Match is null ? Extra : [Match, .. Extra];
        }
        public Task<StoreCliResult> RunAsync(StoreCliRequest request, CancellationToken token)
        {
            lock(Requests) Requests.Add(request);
            if (SlowQuery is not null && request.Identity == SlowQuery)
                return Task.Delay(Timeout.Infinite, token).ContinueWith<StoreCliResult>(_ =>
                    throw new OperationCanceledException(token), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            var response = request.Operation switch
            {
                StoreCliOperation.Help => Fixture("help").Replace("22608.1401.7.0", "22611.1401.10.0"),
                StoreCliOperation.ScopedHelp => BadHelp ? "Unknown" : Fixture("scoped-help"),
                _ when request.Identity == Machine.ProductId => Offer.Replace("Microsoft PowerToys", Machine.DisplayName),
                _ => Output
            };
            return Task.FromResult(new StoreCliResult(0, response) { InputClosed = Closed });
        }
        public Task<InventorySnapshot> ReadAsync(CancellationToken token)
        {
            InventoryReads++;
            var others = Enumerable.Range(1, 55).Select(i => RegistryInventoryParser.Parse(new(
                $"{{11111111-2222-3333-4444-{i:D12}}}", $"Other {i}", "1", "Fixture", "machine", "64", false))!);
            return Task.FromResult(new InventorySnapshot([App, .. others], ["Another source warning"], DateTimeOffset.UtcNow));
        }
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken token) =>
            Task.FromResult(new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched, null,
                VersionRelation.Unknown, DateTimeOffset.UtcNow, "Fixture"));
        public RefreshCoordinator Coordinator(IDesktopStoreChecks? service = null, ScanPreferences? prefs = null)
        {
            var source = new WindowsStoreRegistrationSource();
            return new(this, new StoreSupplementingResolver(this, new StoreUpdateProvider(this, new WindowsStoreIdentityReader(source))),
                desktopStore: service, preferences: prefs);
        }
    }

    [Fact]
    public void RecheckAllowsGuidLetterCasingOnly()
    {
        var saved = App.IdentityEvidence.Single();
        var live = saved with { Key = Guid.Parse(Code).ToString("B") };
        Assert.NotEqual(saved.Key, live.Key);
        Assert.True(WindowsStoreRegistrationSource.SameRegistryWitness(saved, live));
        foreach (var change in new[] { live with { Key = Guid.NewGuid().ToString("B") }, live with { View = "64" },
            live with { Name = live.Name.ToLowerInvariant() }, live with { Version = "0.101.0.0" },
            live with { Scope = "machine" }, live with { PayloadRoot = "another" } })
            Assert.False(WindowsStoreRegistrationSource.SameRegistryWitness(saved, change));
    }

    private static readonly StoreDesktopRegistration Machine = new("XP89DCGQ3K6VLA",
        "{11111111-2222-3333-4444-000000000001}", "1", "machine", "Machine app", "StoreEdgeFD");

    [Fact]
    public async Task DeclineDoesNotSaveOrConnectAndAutomaticScansStayOff()
    {
        var fake = new Fake();
        var checks = fake.Check();
        Assert.False(await checks.PrepareAsync(_ => Task.FromResult(false), default));
        Assert.Null(fake.Saved);
        Assert.False(checks.Enabled);
        var scan = await fake.Coordinator(checks).RefreshAsync(default);
        Assert.Equal(56, DesktopStorePolicy.Candidates(scan, DateTimeOffset.UtcNow).Length);
        Assert.Contains(scan.CoverageWarnings, warning => warning.Contains("56 desktop apps"));
        Assert.Equal(0, fake.Grants);
        Assert.DoesNotContain(fake.Requests, r => r.Operation == StoreCliOperation.Query);
    }

    [Fact]
    public async Task ChangedTermsDuringReviewCannotBeSaved()
    {
        var fake = new Fake();
        var checks = fake.Check();
        await Assert.ThrowsAsync<InvalidDataException>(() => checks.PrepareAsync(terms =>
        {
            fake.Terms = fake.Terms with { Text = "A change" };
            return Yes(terms);
        }, default));
        Assert.Null(fake.Saved);
        Assert.True(checks.ReviewRequired);
        Assert.Equal(0, fake.Grants);
    }

    [Fact]
    public async Task EveryAgreementFieldMustStillMatchAfterRestart()
    {
        var terms = new Fake().Terms;
        foreach (var changed in new[]
        {
            terms with { Source = "winget" }, terms with { Predefined = false }, terms with { NoAuthentication = false },
            terms with { Count = 0 }, terms with { Count = 2 }, terms with { Label = "Different" },
            terms with { Url = terms.Url + "?other" }, terms with { Text = "new" }
        })
        {
            var fake = new Fake();
            Assert.True(await fake.Check().PrepareAsync(Yes, default));
            fake.Terms = changed;
            var next = fake.Check();
            var result = await fake.Coordinator(next).RefreshAsync(default);
            Assert.True(next.ReviewRequired);
            Assert.False(next.Enabled);
            Assert.Null(fake.Saved);
            Assert.Equal(0, fake.Grants);
            Assert.Equal(0, fake.Searches);
            Assert.Contains(result.CoverageWarnings, w => w.Contains("terms"));
            Assert.DoesNotContain(fake.Requests, r => r.Operation == StoreCliOperation.Query);
            if (!changed.Reviewable)
                await Assert.ThrowsAsync<InvalidDataException>(() => next.PrepareAsync(_ => throw new Exception("unsupported prompt"), default));
        }
    }

    [Fact]
    public async Task FirstScanDeclinePrecedesInventoryAndDisablesAllStoreTraffic()
    {
        var fake = new Fake();
        var service = fake.Check();
        var vm = new MainWindowViewModel(fake.Coordinator(service), desktopStore: service);
        var review = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var prompt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.ReviewStoreTerms = (terms, _) =>
        {
            Assert.Equal(fake.Terms, terms);
            prompt.SetResult();
            return review.Task;
        };
        var scan = vm.InitializeAsync();
        await prompt.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.Options.CheckStore);
        Assert.True(vm.RefreshOperationActive);
        Assert.Equal(0, fake.InventoryReads);
        Assert.Empty(fake.Requests);
        review.SetResult(false);
        await scan;
        Assert.False(vm.Options.CheckStore);
        Assert.Equal(1, fake.InventoryReads);
        Assert.Equal(56, vm.TotalCount);
        Assert.Empty(vm.CoverageSummary);
        Assert.Empty(vm.StoreLimits);
        Assert.Equal("Another source warning", Assert.Single(vm.MainWarnings));
        await vm.RefreshAsync();
        Assert.Equal(2, fake.InventoryReads);
        Assert.Empty(fake.Requests);
        Assert.Equal(0, fake.Grants);
    }

    [Fact]
    public async Task VerifiedCatalogWithoutAgreementsUsesNoPromptOrAcceptanceFlag()
    {
        var fake = new Fake { Terms = new("StoreEdgeFD", true, true, 0, null, null, null) };
        var service = fake.Check();
        var vm = new MainWindowViewModel(fake.Coordinator(service), desktopStore: service);
        vm.ReviewStoreTerms = (_, _) => throw new Exception("Unnecessary prompt");
        await vm.InitializeAsync();
        Assert.True(vm.Options.CheckStore);
        Assert.True(vm.DesktopStoreEnabled);
        Assert.Null(fake.Saved);
        Assert.Equal(0, fake.Grants);
        Assert.Equal(1, fake.Searches);
        Assert.Contains("1 of 56", vm.CoverageSummary);
    }

    [Fact]
    public async Task UnrecognizedAgreementStopsStoreOnlyAndCanRecoverWithoutChangingThePreference()
    {
        var fake = new Fake();
        var original = fake.Terms;
        fake.Terms = original with { Url = "https://example.org/" };
        var service = fake.Check();
        var vm = new MainWindowViewModel(fake.Coordinator(service), desktopStore: service);
        var prompts = 0;
        vm.ReviewStoreTerms = (terms, _) => { prompts++; return Yes(terms); };
        await vm.InitializeAsync();
        Assert.Empty(fake.Requests);
        Assert.Equal(0, fake.Searches);
        Assert.True(vm.Options.CheckStore);
        Assert.Equal(56, vm.TotalCount);
        Assert.Contains("couldn’t", vm.StoreLimits, StringComparison.OrdinalIgnoreCase);
        fake.Terms = original;
        await vm.RefreshAsync();
        Assert.Equal(1, prompts);
        Assert.Equal(1, fake.Grants);
        Assert.DoesNotContain("couldn’t", vm.StoreLimits, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CachedResultsDoNotRepeatAnOldStoreInvitationOrHideOtherSources(bool previousFormat)
    {
        var fake = new Fake();
        var checks = fake.Check();
        var coordinator = fake.Coordinator(checks);
        var folder = Directory.CreateTempSubdirectory("upr-cache-");
        try
        {
            var cache = new SnapshotCache(folder.FullName);
            var scan = await coordinator.RefreshAsync(default);
            if (previousFormat)
                scan = scan with { CoverageWarnings = ["Another source warning",
                    "Desktop Store checks are off for 56 desktop apps. Review Microsoft’s terms to enable them."] };
            await cache.SaveAsync(scan, default);
            var vm = new MainWindowViewModel(coordinator, desktopStore: checks);
            vm.SetSnapshot((await cache.LoadAsync(default))!);
            Assert.Equal(0, fake.Grants);
            Assert.False(vm.DesktopStoreEnabled);
            Assert.Empty(vm.StoreLimits);
            Assert.Equal("Another source warning", Assert.Single(vm.MainWarnings));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task ApprovalDeclineAndOffSurviveRestartAndChangedTermsNeedNewApproval()
    {
        var folder = Directory.CreateTempSubdirectory("upr-settings-");
        try
        {
            var fake = new Fake();
            var prompts = 0;
            MainWindowViewModel Start(bool accept)
            {
                var service = fake.Check();
                var model = new MainWindowViewModel(fake.Coordinator(service, new ScanPreferences(folder.FullName)), desktopStore: service);
                model.ReviewStoreTerms = (terms, _) => { prompts++; return Task.FromResult(accept); };
                return model;
            }
            var vm = Start(false);
            await vm.InitializeAsync();
            Assert.False(vm.Options.CheckStore);
            var next = Start(true);
            await next.InitializeAsync();
            Assert.False(next.Options.CheckStore);
            Assert.Equal(1, prompts);
            Assert.Empty(fake.Requests);
            Assert.True(next.TrySaveOptions(next.Options with { CheckStore = true }));
            await next.RefreshAsync();
            Assert.True(next.DesktopStoreEnabled);
            Assert.Equal(2, prompts);
            var approved = Start(false);
            await approved.InitializeAsync();
            Assert.Equal(2, prompts);
            Assert.Equal(2, fake.Searches);
            fake.Terms = fake.Terms with { Text = "New agreement" };
            fake.Requests.Clear();
            await approved.RefreshAsync();
            Assert.Equal(3, prompts);
            Assert.Equal(2, fake.Searches);
            Assert.Empty(fake.Requests);
            Assert.False(approved.Options.CheckStore);
            Assert.False(Start(true).Options.CheckStore);
            Assert.Null(fake.Saved);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task OneReviewCoversUserMachineAndLaterScansUntilTurnedOff()
    {
        var fake = new Fake { Extra = [Machine] };
        var checks = fake.Check();
        var coordinator = fake.Coordinator(checks);
        var vm = new MainWindowViewModel(coordinator, desktopStore: checks) { AllApps = true };
        var reviews = 0;
        vm.ReviewStoreTerms = (terms, _) =>
        {
            Assert.True(vm.RefreshOperationActive);
            Assert.False(vm.AreUpdateActionsEnabled);
            Assert.Equal(fake.Terms, terms);
            reviews++;
            return Yes(terms);
        };
        await vm.InitializeAsync();
        Assert.True(checks.Enabled);
        Assert.Equal(1, reviews);
        Assert.Equal(1, fake.Grants);
        Assert.Equal(1, fake.Searches);
        Assert.False(fake.Accepted);
        Assert.Equal(56, fake.Codes.Distinct().Count());
        Assert.Equal(3, fake.RegistryReads);
        Assert.Equal(fake.Terms.Fingerprint(), fake.Saved);
        Assert.Contains("2 of 56", vm.CoverageSummary);
        Assert.Contains("Another source warning", vm.CoverageWarnings);
        Assert.DoesNotContain(vm.CoverageWarnings, w => w.Contains("terms"));
        Assert.Equal(54, vm.UnresolvedCount);
        Assert.Equal(1, vm.UpdateCount);
        var current = Assert.Single(vm.VisibleApps, r => r.Installed.ProductCode == Code);
        Assert.Equal(AppStatus.NoNewerCatalogVersion, current.Status);
        var pending = Assert.Single(vm.VisibleApps, r => r.Installed.ProductCode == Machine.ProductCode);
        Assert.True(vm.CanOpenStoreOffer(pending));
        Assert.False(vm.CanApplyUpdate(pending));
        Assert.Empty(vm.AutomaticUpdateQueue);
        var queries = fake.Requests.Where(r => r.Operation == StoreCliOperation.Query).ToArray();
        Assert.Equal(2, queries.Length);
        Assert.All(queries, q => Assert.Equal(new[] { "update", q.Identity!, "--apply", "false" }, q.Arguments()));
        var restarted = fake.Check();
        var refresh = fake.Coordinator(restarted);
        var later = new MainWindowViewModel(refresh, desktopStore: restarted) { AllApps = true };
        later.SetSnapshot(await refresh.RefreshAsync(default));
        Assert.True(later.DesktopStoreEnabled);
        Assert.Equal(2, fake.Grants);
        Assert.Equal(1, later.UpdateCount);
        Assert.True(later.TrySaveOptions(later.Options with { CheckStore = false }));
        Assert.False(later.DesktopStoreEnabled);
        Assert.False(later.Options.CheckStore);
        Assert.Null(fake.Saved);
        Assert.Equal(0, later.UpdateCount);
        Assert.Equal(56, later.UnresolvedCount);
        Assert.False(later.CanOpenStoreOffer(pending));
        await fake.Coordinator(fake.Check()).RefreshAsync(default);
        Assert.Equal(2, fake.Grants);
    }

    [Fact]
    public async Task StorageFailuresDoNotGrantOrSilentlyClaimRevocation()
    {
        var fake = new Fake { FailSave = true };
        var service = fake.Check();
        await Assert.ThrowsAsync<IOException>(() => service.PrepareAsync(Yes, default));
        Assert.False(service.Enabled);
        fake.FailSave = false;
        await service.PrepareAsync(Yes, default);
        fake.FailClear = true;
        Assert.Throws<IOException>(service.Disable);
        Assert.True(service.Enabled);
        fake.Corrupt = true;
        var fresh = fake.Check();
        await fake.Coordinator(fresh).RefreshAsync(default);
        Assert.False(fresh.Enabled);
        Assert.True(fresh.ReviewRequired);
        Assert.Equal(0, fake.Grants);
    }

    [Fact]
    public async Task ExcludeDuplicatesStaleRowsAndCachedResultsBeforeMatching()
    {
        var fake = new Fake();
        var scan = await fake.Coordinator().RefreshAsync(default);
        var row = Assert.Single(scan.Rows, r => r.Installed.ProductCode == Code);
        var now = DateTimeOffset.UtcNow;
        var proof = row.Catalog.Store!;
        Assert.Empty(DesktopStorePolicy.Candidates(scan with { Rows = [row, row] }, now));
        Assert.Empty(DesktopStorePolicy.Candidates(scan with { Rows = [row with { IsStale = true }] }, now));
        Assert.Empty(DesktopStorePolicy.Candidates(scan, now.AddMinutes(31)));
        foreach (var invalid in new[] { proof with { IsCached = true }, proof with { InstalledFingerprint = "other" } })
            Assert.Empty(DesktopStorePolicy.Candidates(scan with { Rows = [row with { Catalog = row.Catalog with { Store = invalid } }] }, now));
        Assert.False(DesktopStorePolicy.IsEligible(App with { IdentityEvidenceIncomplete = true }));
        Assert.False(DesktopStorePolicy.IsEligible(App with { Scope = "machine" }));
        Assert.False(DesktopStorePolicy.IsEligible(App with { ConflictingVersions = true }));
        Assert.False(DesktopStorePolicy.IsEligible(App with { PackageFamilyName = "Microsoft.PowerToys.SparseApp_8wekyb3d8bbwe" }));
        var witness = App.IdentityEvidence.Single();
        Assert.True(DesktopStorePolicy.IsEligible(App with { IdentityEvidence = [witness with { Key = Guid.Parse(Code).ToString("D") }] }));
        Assert.True(DesktopStorePolicy.IsEligible(App with { Name = "ProductTM", IdentityEvidence = [witness with { Name = "Product™" }] }));
    }

    [Theory]
    [InlineData("help", 0, 0)]
    [InlineData("duplicateSku", 1, 0)]
    [InlineData("duplicateCode", 1, 0)]
    [InlineData("before", 1, 0)]
    [InlineData("changed", 1, 0)]
    [InlineData("after", 1, 1)]
    [InlineData("exception", 1, 0)]
    [InlineData("none", 1, 0)]
    [InlineData("sku", 1, 0)]
    [InlineData("source", 1, 0)]
    [InlineData("code", 1, 0)]
    [InlineData("scope", 1, 0)]
    [InlineData("version", 1, 0)]
    [InlineData("unknown", 1, 1)]
    public async Task FailClosedWithoutReusingApproval(string fault, int grants, int queries)
    {
        var fake = new Fake { BadHelp = fault == "help", Throw = fault == "exception",
            InvalidAt = fault switch { "before" => 1, "changed" => 2, "after" => 3, _ => 0 } };
        if (fault == "unknown") fake.Output = "No updates found.";
        var match = fake.Match!;
        fake.Match = fault switch
        {
            "none" => null, "sku" => match with { ProductId = "XP89DCGQ3K6VLA" },
            "source" => match with { SourceId = "winget" }, "code" => match with { ProductCode = Guid.NewGuid().ToString("B") },
            "scope" => match with { Scope = "machine" }, "version" => match with { Version = "0.100.0.0" }, _ => match
        };
        if (fault == "duplicateSku") fake.Extra = [Machine with { ProductId = PowerToysStore.Sku }];
        if (fault == "duplicateCode") fake.Extra = [Machine with { ProductCode = Code }];
        var checks = fake.Check();
        await checks.PrepareAsync(Yes, default);
        var scan = await fake.Coordinator(checks).RefreshAsync(default);
        var result = Assert.Single(scan.Rows, r => r.Installed.ProductCode == Code).Catalog.Store;
        Assert.True(result!.Outcome is StoreCheckOutcome.Unknown or StoreCheckOutcome.Failed or StoreCheckOutcome.Unsupported);
        Assert.False(fake.Accepted);
        Assert.Equal(grants, fake.Grants);
        Assert.Equal(grants, fake.Searches);
        if (fault == "before")
        {
            Assert.DoesNotContain(Guid.Parse(Code), fake.Codes);
            Assert.Equal(55, fake.Codes.Length);
        }
        Assert.Equal(queries, fake.Requests.Count(r => r.Operation == StoreCliOperation.Query));
    }

    [Fact]
    public async Task CancelAfterApprovalPreservesPreferenceWithoutAnOffWarning()
    {
        var fake = new Fake { Pause = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var checks = fake.Check();
        var coordinator = fake.Coordinator(checks);
        var vm = new MainWindowViewModel(coordinator, desktopStore: checks);
        vm.ReviewStoreTerms = (terms, _) => Yes(terms);
        var pending = vm.InitializeAsync();
        await fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.CancelRefresh();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        fake.Pause.SetResult();
        await fake.Cleared.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.DesktopStoreEnabled);
        Assert.DoesNotContain(vm.CoverageWarnings, warning => warning.Contains("terms"));
        Assert.False(vm.HasUpdateCommand);
        Assert.NotNull(fake.Saved);
    }

    [Fact]
    public async Task CanTurnOffAtStartupWithoutRunningAnotherScan()
    {
        var fake = new Fake();
        Assert.True(await fake.Check().PrepareAsync(Yes, default));
        var restarted = fake.Check();
        await restarted.InitializeAsync(default);
        Assert.True(restarted.Enabled);
        var vm = new MainWindowViewModel(fake.Coordinator(restarted), desktopStore: restarted);
        Assert.True(vm.DesktopStoreEnabled);
        Assert.True(vm.TrySaveOptions(vm.Options with { CheckStore = false }));
        Assert.False(vm.DesktopStoreEnabled);
        Assert.Null(fake.Saved);
        Assert.Equal(0, fake.Grants);
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task SlowProductDoesNotEraseACompletedResult()
    {
        var fake = new Fake { Extra = [Machine], SlowQuery = PowerToysStore.Sku };
        var checks = fake.Check(TimeSpan.FromSeconds(1));
        await checks.PrepareAsync(Yes, default);
        var scan = await fake.Coordinator(checks).RefreshAsync(default);
        Assert.Equal(AppStatus.UpdateAvailable, Assert.Single(scan.Rows, r => r.Installed.ProductCode == Machine.ProductCode).Status);
        Assert.Equal(DesktopCatalogIssue.Search, Assert.Single(scan.Rows, r => r.Installed.ProductCode == Code).Catalog.Store!.DesktopIssue);
        Assert.True(checks.Enabled);
        Assert.False(fake.Accepted);
    }

    [Fact]
    public async Task TermsChangePausesThenExplicitNewReviewRestoresChecks()
    {
        var fake = new Fake();
        var checks = fake.Check();
        await checks.PrepareAsync(Yes, default);
        fake.Terms = fake.Terms with { Text = "Revised terms" };
        var coordinator = fake.Coordinator(checks);
        await coordinator.RefreshAsync(default);
        Assert.True(checks.ReviewRequired);
        Assert.Equal(0, fake.Grants);
        await checks.PrepareAsync(terms =>
        {
            Assert.Equal("Revised terms", terms!.Text);
            return Yes(terms);
        }, default);
        var checkedScan = await coordinator.RefreshAsync(default);
        Assert.False(checks.ReviewRequired);
        Assert.Equal(1, fake.Grants);
        Assert.Equal(AppStatus.NoNewerCatalogVersion, Assert.Single(checkedScan.Rows, r => r.Installed.ProductCode == Code).Status);
    }

    [Fact]
    public async Task ProtectedLocalChoiceRoundTripsAndClearsOnlyItsOwnFile()
    {
        var directory = Directory.CreateTempSubdirectory("upr-store-fixture-");
        try
        {
            var choice = new LocalDesktopApproval(directory.FullName);
            var digest = new Fake().Terms.Fingerprint();
            Assert.Null(await choice.ReadAsync(default));
            await choice.SaveAsync(digest, default);
            var stored = Assert.Single(directory.GetFiles());
            Assert.NotEqual(digest, await File.ReadAllBytesAsync(stored.FullName));
            var reopened = new LocalDesktopApproval(directory.FullName);
            Assert.Equal(digest, await reopened.ReadAsync(default));
            await File.WriteAllBytesAsync(stored.FullName, new byte[17000]);
            await Assert.ThrowsAsync<InvalidDataException>(() => reopened.ReadAsync(default));
            reopened.Clear();
            Assert.Null(await choice.ReadAsync(default));
        }
        finally
        {
            File.Delete(Path.Combine(directory.FullName, "desktop-store.approval"));
            directory.Delete();
        }
    }

    [Fact]
    public async Task CancelDrainsNativeCallAndPreventsFurtherQueries()
    {
        var fake = new Fake { Pause = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var check = fake.Check();
        await check.PrepareAsync(Yes, default);
        using var cancellation = new CancellationTokenSource();
        var pending = fake.Coordinator(check).RefreshAsync(cancellation.Token);
        await fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        check.Disable();
        Assert.Null(fake.Saved);
        fake.Pause.SetResult();
        await fake.Cleared.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(fake.Accepted);
        Assert.Equal(1, fake.Grants);
        Assert.DoesNotContain(fake.Requests, r => r.Operation == StoreCliOperation.Query);
    }

    [Fact]
    public async Task PowerToysOfferRemainsManualAndOneUnknownResultDoesNotBlockOthers()
    {
        var fake = new Fake { Output = Offer, Extra = [Machine with { Version = "wrong" }] };
        var checks = fake.Check();
        await checks.PrepareAsync(Yes, default);
        var scan = await fake.Coordinator(checks).RefreshAsync(default);
        var row = Assert.Single(scan.Rows, r => r.Status == AppStatus.UpdateAvailable);
        Assert.Equal(Code, row.Installed.ProductCode);
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        Assert.True(RowPresentation.OpensStore(row, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void DesktopOfferRequiresExactSkuNamePromptAndClosedInput()
    {
        var response = new StoreCliResult(0, Offer) { InputClosed = true };
        Assert.Equal(StoreCheckOutcome.Unknown, StoreCliProtocol.ParseScoped(PowerToysStore.Sku,
            PowerToysStore.StoreName, response with { InputClosed = false }).Outcome);
        Assert.Equal(StoreCheckOutcome.Unknown, StoreCliProtocol.ParseScoped("XP89DCGQ3K6VLA", PowerToysStore.StoreName, response).Outcome);
        Assert.Equal(StoreCheckOutcome.Unknown, StoreCliProtocol.ParseScoped(PowerToysStore.Sku,
            "Another app", response with { Output = Offer.Replace("Microsoft PowerToys", "Another app") }).Outcome);
        Assert.Equal(StoreCheckOutcome.Unknown, StoreCliProtocol.ParseScoped(PowerToysStore.Sku,
            PowerToysStore.StoreName, response with { Output = Offer + "\nUnexpected" }).Outcome);
    }

    [Fact]
    public void ReviewDefaultsToCancelOpensOnlyPinnedTermsAndRequiresExplicitAcceptance()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Uri? opened = null;
                var content = ModalContent.DesktopStoreReview(new Fake().Terms, uri => opened = uri);
                Assert.True(content.CancelButton.IsDefault);
                Assert.False(content.ConfirmButton.IsEnabled);
                var checkbox = Assert.Single(content.Body.Children.OfType<CheckBox>());
                Assert.False(checkbox.IsChecked);
                var link = Assert.Single(content.Body.Children.OfType<Button>());
                Assert.Equal("Microsoft Terms", Assert.IsType<TextBlock>(link.Content).Text);
                Assert.Null(opened);
                link.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("https://aka.ms/microsoft-store-terms-of-transaction", opened!.AbsoluteUri);
                Assert.True(OfficialPagePolicy.IsPageUri(opened));
                Assert.False(content.ConfirmButton.IsEnabled);
                checkbox.IsChecked = true;
                Assert.True(content.ConfirmButton.IsEnabled);
                checkbox.IsChecked = false;
                Assert.False(content.ConfirmButton.IsEnabled);
                Assert.DoesNotContain(content.Body.Children.OfType<TextBlock>(), t => t.Text.Contains("56"));
                Assert.Equal("Decline", content.CancelButton.Content);
                Assert.False(content.DismissOnBackdrop);
                Assert.DoesNotContain("Scan details", checkbox.ToolTip?.ToString() ?? "");
                Assert.Contains(content.Body.Children.OfType<TextBlock>(), t => t.Text.Contains("region"));
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
