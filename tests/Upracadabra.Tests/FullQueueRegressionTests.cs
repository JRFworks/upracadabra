using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;
namespace Upracadabra.Tests;
public sealed class FullQueueRegressionTests
{
    private static AppRow Row(int index) => NativeScanFixture.Available(new(new($"app:{index}", $"App {index}", "Publisher", "1.0", "x64", "user", "", ["Fixture"])
        { ProductCode = $"app:{index}", InstallerType = "msi" },
        new(MatchConfidence.High, CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId, $"Package.{index}", "2.0", "", "x64", "msi", null)
            { Scope = "user", IsApplicable = true }, VersionRelation.Greater, DateTimeOffset.UtcNow, "Fixture"), AppStatus.UpdateAvailable, false));
    private sealed class Backend : IAppUpdateBackend
    {
        public HashSet<string> InitiallyBlocked = [];
        public bool Recover, RequiresSource;
        public IReadOnlyList<UpdateAgreement> Agreements = [];
        public string Signature = "exact manifest hash";
        public List<string> Prepared = [], Applied = [];
        public Task<AppUpdateReview> PrepareAsync(AppRow row, IReadOnlyList<UpdateAgreement>? terms, CancellationToken ct)
        {
            Prepared.Add(row.Installed.Identity);
            if (!Recover && InitiallyBlocked.Contains(row.Installed.Identity)) throw new InvalidOperationException("Native availability denied.");
            return Task.FromResult(new AppUpdateReview(row, "Publisher", RequiresSource ? [new("Source", "Exact source terms", "https://example.test/source")] : [],
                Agreements, RequiresSource && terms is null, DateTimeOffset.UtcNow) { InstallerSignature = Signature });
        }
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken ct)
        { Applied.Add(review.Row.Installed.Identity); return Task.FromResult(new AppUpdateResult(true, "Verified", "Ok")); }
    }
    private sealed class Progress : IProgress<BatchUpdateProgress>
    { public List<BatchUpdateProgress> Values = []; public void Report(BatchUpdateProgress value) => Values.Add(value); }
    private static Dictionary<string, string> Exact(BatchUpdatePreparation preparation) => preparation.Items.Where(x => x.Ready)
        .ToDictionary(x => x.Key, x => x.Review!.Fingerprint);
    [Fact] public async Task TwentyTwoSubmittedItemsAreAllReevaluatedAndUseTheFullDenominator()
    {
        var backend = new Backend(); var rows = Enumerable.Range(0, 22).Select(Row).ToArray();
        backend.InitiallyBlocked.UnionWith(rows.Skip(17).Select(x => x.Installed.Identity));
        var coordinator = new BatchUpdateCoordinator(backend);
        var preparation = await coordinator.PrepareAsync(rows, CancellationToken.None);
        Assert.Equal(17, preparation.ReadyCount); backend.Prepared.Clear(); var progress = new Progress();
        var result = await coordinator.ConfirmAsync(preparation, Exact(preparation), progress, CancellationToken.None);
        Assert.Equal(22, backend.Prepared.Count);
        Assert.Equal(Enumerable.Range(1, 22), progress.Values.Where(x => x.Progress.Phase == AppUpdatePhase.Preparing).Select(x => x.Position));
        Assert.All(progress.Values, x => Assert.Equal(22, x.TotalCount));
        Assert.Equal(22, result.Items.Count); Assert.Equal(17, result.UpdatedCount);
    }
    [Fact] public async Task AllBlockedQueueStillReturnsEveryOutcomeAfterConfirmation()
    {
        var backend = new Backend(); backend.InitiallyBlocked.Add("app:0");
        var coordinator = new BatchUpdateCoordinator(backend); var preparation = await coordinator.PrepareAsync([Row(0)], CancellationToken.None);
        backend.Prepared.Clear(); var result = await coordinator.ConfirmAsync(preparation, Exact(preparation), new Progress(), CancellationToken.None);
        Assert.Single(backend.Prepared); Assert.Single(result.Items); Assert.Empty(backend.Applied);
    }
    [Fact] public async Task NewlyResolvedTargetCannotBorrowConsentFromAnInitiallyUnboundItem()
    {
        var backend = new Backend(); backend.InitiallyBlocked.Add("app:0"); var coordinator = new BatchUpdateCoordinator(backend);
        var preparation = await coordinator.PrepareAsync([Row(0), Row(1)], CancellationToken.None); backend.Recover = true;
        var result = await coordinator.ConfirmAsync(preparation, Exact(preparation), new Progress(), CancellationToken.None);
        Assert.Equal(BatchItemDisposition.NeedsReview, result.Items[0].Disposition); Assert.Equal(new[] { "app:1" }, backend.Applied);
    }

    [Fact] public async Task FullReceiptRejectsAChangedQueueAndCannotBeReplayed()
    {
        var backend = new Backend(); var c = new BatchUpdateCoordinator(backend); var p = await c.PrepareAsync([Row(0)], CancellationToken.None);
        var yes = p.CreateConfirmation();
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.ConfirmAsync(p, yes with { QueueFingerprint = "different queue" }, new Progress(), CancellationToken.None));
        Assert.Empty(backend.Applied);
        await c.ConfirmAsync(p, yes, new Progress(), CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.ConfirmAsync(p, yes, new Progress(), CancellationToken.None));
        Assert.Single(backend.Applied);
    }
    [Fact] public async Task DeclinedOrWrongLegalReceiptBlocksOnlyItsOwnItem()
    {
        var backend = new Backend { Agreements = [new("License", "Actual terms", "https://example.test/license")] };
        var c = new BatchUpdateCoordinator(backend); var p = await c.PrepareAsync([Row(0), Row(1)], CancellationToken.None); var count = 0;
        var result = await c.ConfirmAsync(p, p.CreateConfirmation(), new Progress(), CancellationToken.None, (legal, _) =>
            Task.FromResult<BatchLegalAcceptance?>(++count == 1 ? new(legal.QueueFingerprint, "wrong item", legal.ReviewFingerprint)
                : new(legal.QueueFingerprint, legal.ItemKey, legal.ReviewFingerprint)));
        Assert.Equal(BatchItemDisposition.Blocked, result.Items[0].Disposition);
        Assert.Equal(new[] { "app:1" }, backend.Applied); Assert.Equal(2, count);
    }
    [Fact] public async Task ChangedManifestCannotReachLegalAcceptanceOrApply()
    {
        var backend = new Backend { Agreements = [new("License", "Actual terms", "https://example.test/license")] };
        var c = new BatchUpdateCoordinator(backend); var p = await c.PrepareAsync([Row(0)], CancellationToken.None);
        backend.Signature = "different manifest hash"; var legalCalls = 0;
        var result = await c.ConfirmAsync(p, p.CreateConfirmation(), new Progress(), CancellationToken.None, (legal, _) =>
        { legalCalls++; return Task.FromResult<BatchLegalAcceptance?>(new(legal.QueueFingerprint, legal.ItemKey, legal.ReviewFingerprint)); });
        Assert.Equal(BatchItemDisposition.NeedsReview, result.Items[0].Disposition); Assert.Equal(0, legalCalls); Assert.Empty(backend.Applied);
    }
    [Fact] public async Task SourceOnlyReceiptCannotAuthorizeANewlyDiscoveredPackage()
    {
        var backend = new Backend { RequiresSource = true };
        var c = new BatchUpdateCoordinator(backend); var p = await c.PrepareAsync([Row(0)], CancellationToken.None); var legalCalls = 0;
        var result = await c.ConfirmAsync(p, p.CreateConfirmation(), new Progress(), CancellationToken.None, (legal, _) =>
        {
            legalCalls++; Assert.Single(legal.SourceAgreements); Assert.Empty(legal.PackageAgreements);
            return Task.FromResult<BatchLegalAcceptance?>(new(legal.QueueFingerprint, legal.ItemKey, legal.ReviewFingerprint));
        });
        Assert.Equal(1, legalCalls); Assert.Equal(BatchItemDisposition.NeedsReview, result.Items[0].Disposition); Assert.Empty(backend.Applied);
    }
    [Fact] public async Task QueueCopiesMutableCallerEvidenceBeforeTheQuestion()
    {
        var origins = new[] { "Original origin" }; var row = Row(0) with { Installed = Row(0).Installed with { Origins = origins } };
        var c = new BatchUpdateCoordinator(new Backend()); var p = await c.PrepareAsync([row], CancellationToken.None); var fingerprint = p.Fingerprint;
        origins[0] = "Changed";
        Assert.Equal("Original origin", p.Items[0].Row.Installed.Origins[0]); Assert.Equal(fingerprint, p.Fingerprint);
    }


    [Fact] public async Task DistinctExactRegistryViewsDoNotCollideInTheFullQueue()
    {
        const string code = "{11111111-2222-3333-4444-555555555555}";
        AppRow ExactView(string view) => Row(0) with
        {
            Installed = Row(0).Installed with
            {
                Identity = $"product:{code}:machine", ProductCode = code, Scope = "machine", Architecture = null,
                IdentityEvidence = [new("registry", code, "App", "Publisher", "1.0", "machine", view)]
            }
        };
        var backend = new Backend(); backend.InitiallyBlocked.Add($"product:{code}:machine");
        var c = new BatchUpdateCoordinator(backend);
        var preparation = await c.PrepareAsync([ExactView("32"), ExactView("64")], CancellationToken.None);
        Assert.Equal(2, preparation.Items.Select(x => x.Key).Distinct().Count());
        var result = await c.ConfirmAsync(preparation, preparation.CreateConfirmation(), new Progress(), CancellationToken.None);
        Assert.Equal(2, result.Items.Count); Assert.Empty(backend.Applied);
    }

}
