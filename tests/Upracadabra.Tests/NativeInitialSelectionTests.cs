using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Xunit;
namespace Upracadabra.Tests;
public sealed class NativeInitialSelectionTests
{
    private static AppRow Row()
    {
        var sourceTime = DateTimeOffset.UtcNow.AddMinutes(-2);
        var app = new InstalledApp("product:canvascraft_is1:machine", "CanvasCraft", "CanvasCraft Team", "1.8.2", null, "machine", "", ["Fixture"])
        { ProductCode = "canvascraft_is1", InstallerType = "exe" };
        return NativeScanFixture.Available(new(app, new(MatchConfidence.High, CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId, "CanvasCraft.CanvasCraft", "8.2.7.43009", "", "unknown", "unknown", null)
            { SourceUpdatedAt = sourceTime }, VersionRelation.Greater, DateTimeOffset.UtcNow, "Catalog greatest")
        {
            NativeBinding = new("winget", ManifestResolver.PublicSourceId, "CanvasCraft.CanvasCraft", "", app.Identity, app.Scope, null, app.ProductCode, null)
            { InstalledVersion = app.InstalledVersion }
        }, AppStatus.UpdateAvailable, false), "1.8.4");
    }
    private sealed class NativeProducer : IAppUpdateBackend, IInitialNativeTargetIssuer
    {
        private readonly Dictionary<AppUpdateReview, (AppRow Input, string Fingerprint)> issued = new(ReferenceEqualityComparer.Instance);
        public string NativeVersion = "1.8.4", NativePackage = "CanvasCraft.CanvasCraft";
        public bool Available = true, IssueReceipt = true;
        public AppUpdateReview? Replay, LastIssued;
        public DateTimeOffset? RefreshedSource;
        public int Applies, Issuances;
        public Task<AppUpdateReview> PrepareAsync(AppRow row, IReadOnlyList<UpdateAgreement>? agreements, CancellationToken ct)
        {
            if (Replay is not null) return Task.FromResult(Replay);
            var prior = row.Catalog.NativeTargetProof;
            var greatest = prior?.CatalogGreatest ?? row.Catalog.Latest!;
            var selected = new ReleaseMetadata(ManifestResolver.PublicSourceId, NativePackage, NativeVersion, "", "unknown", "unknown", null)
            { Scope = "machine", SourceUpdatedAt = RefreshedSource ?? greatest.SourceUpdatedAt };
            NativeUpdatePolicy.RequirePinAwareTarget(prior is null ? selected : row.Catalog.Latest!, Available, selected);
            var proof = new NativeUpdateTargetProof(greatest, selected, row.Installed.Identity, row.Installed.InstalledVersion!,
                "1.8.2", "machine", Available, VersionRelation.Greater, DateTimeOffset.UtcNow, selected.SourceUpdatedAt!.Value);
            var review = new AppUpdateReview(row with { Catalog = row.Catalog with { Latest = selected, NativeTargetProof = proof } },
                "CanvasCraft Team", [], [], false, DateTimeOffset.UtcNow)
            { SelectionMode = NativeSelectionMode.NativeInstalledAwareV1, InstallerSignature = $"exact manifest {NativeVersion}" };
            if (prior is null && IssueReceipt) { issued.Add(review, (row, review.Fingerprint)); LastIssued = review; Issuances++; }
            return Task.FromResult(review);
        }
        public bool TryConsumeInitialSelection(AppRow original, AppUpdateReview review)
        {
            if (!issued.Remove(review, out var receipt)) return false;
            return ReferenceEquals(receipt.Input, original) && receipt.Fingerprint == review.Fingerprint;
        }
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken ct)
        { Applies++; return Task.FromResult(new AppUpdateResult(true, "Verified inert fixture", "Ok")); }
    }
    private static AppUpdateBackendRouter Router(IAppUpdateBackend backend) => new([new("winget", ManifestResolver.PublicSourceId, backend)]);
    [Theory]
    [InlineData("1.8.4", "1.8.4")]
    [InlineData("1.8.2", "1.8.2")]
    public async Task SameRawOrMappedInstalledVersionCannotAdaptEvenClaimedGreaterEvidence(string raw, string selected)
    {
        var baseline = Row();
        var scan = baseline with { Installed = baseline.Installed with { InstalledVersion = raw },
            Catalog = baseline.Catalog with { NativeBinding = baseline.Catalog.NativeBinding! with { InstalledVersion = raw } } };
        var native = new NativeProducer { NativeVersion = selected };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Router(native).PrepareAsync(scan, null, default));
        Assert.Equal(0, native.Applies);
    }
    [Fact] public async Task CanvasCraftReviewsTheAllowedNewerVersionAndKeepsCatalogGreatestProvenance()
    {
        var native = new NativeProducer(); var router = Router(native); var scan = Row();
        var review = await router.PrepareAsync(scan, null, default);
        Assert.Equal("1.8.4", review.Row.Catalog.Latest!.Version);
        Assert.Equal("8.2.7.43009", review.Row.Catalog.NativeTargetProof!.CatalogGreatest.Version);
        Assert.Equal("8.2.7.43009", scan.Catalog.Latest!.Version); Assert.Equal(1, native.Issuances); Assert.Equal(0, native.Applies);
        var repeated = await router.PrepareAsync(review.Row, [], default);
        Assert.Equal(review.Fingerprint, repeated.Fingerprint); Assert.Equal(1, native.Issuances);
    }
    [Fact] public async Task ChangedNativeDefaultAfterYesCannotApply()
    {
        var native = new NativeProducer(); var c = new AppUpdateCoordinator(Router(native));
        var review = await c.PrepareAsync(Row(), null, default); native.NativeVersion = "3.7.10";
        await Assert.ThrowsAsync<AppUpdatePreparationException>(() => c.ConfirmAsync(review, review.Fingerprint, new Progress<AppUpdateProgress>(), default));
        Assert.Equal(0, native.Applies);
    }
    [Fact] public async Task FalseNativeAvailabilityNeverIssuesAnAction()
    {
        var native = new NativeProducer { Available = false };
        await Assert.ThrowsAsync<AppUpdatePreparationException>(() => Router(native).PrepareAsync(Row(), null, default));
        Assert.Equal(0, native.Issuances); Assert.Equal(0, native.Applies);
    }
    [Fact] public async Task WrongCorrelatedPackageCannotUseAnInitialSelectionReceipt()
    {
        var native = new NativeProducer { NativePackage = "Another.Product" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Router(native).PrepareAsync(Row(), null, default));
        Assert.Equal(0, native.Applies);
    }
    [Fact] public async Task CopiedProofDtoWithoutProducerIssuanceCannotAdaptTheVersion()
    {
        var native = new NativeProducer { IssueReceipt = false };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Router(native).PrepareAsync(Row(), null, default));
        Assert.Equal(0, native.Applies);
    }
    [Fact] public async Task InitialProducerReceiptCannotBeReplayedInAnotherRouter()
    {
        var native = new NativeProducer(); var scan = Row();
        var prepared = await Router(native).PrepareAsync(scan, null, default);
        // The native producer's original issued object, even with the same facts,
        // no longer has unconsumed initial authority.
        native.Replay = native.LastIssued;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Router(native).PrepareAsync(scan, null, default));
        Assert.Equal(0, native.Applies);
    }
    [Fact] public async Task BatchRevalidatesSelectedTargetButKeepsTheOriginalOutcomeRow()
    {
        var native = new NativeProducer(); var c = new BatchUpdateCoordinator(Router(native)); var scan = Row();
        var preparation = await c.PrepareAsync([scan], default);
        var result = await c.ConfirmAsync(preparation, preparation.CreateConfirmation(), new Progress<BatchUpdateProgress>(), default);
        Assert.Equal(1, result.UpdatedCount); Assert.Equal(1, native.Issuances);
        Assert.Equal("8.2.7.43009", result.Items[0].Row.Catalog.Latest!.Version);
        Assert.Equal("1.8.4", result.Items[0].ConfirmedRow!.Catalog.Latest!.Version);
    }

    [Fact] public async Task FreshSourceTimestampAloneDoesNotRequireAnotherConfirmation()
    {
        var native = new NativeProducer(); var c = new AppUpdateCoordinator(Router(native));
        var review = await c.PrepareAsync(Row(), null, default); native.RefreshedSource = DateTimeOffset.UtcNow;
        var result = await c.ConfirmAsync(review, review.Fingerprint, new Progress<AppUpdateProgress>(), default);
        Assert.True(result.VerifiedUpdated); Assert.Equal(1, native.Applies);
    }
    [Fact] public async Task ChangedNativeDefaultAfterFullQueueConsentCannotApplyTheOldTarget()
    {
        var native=new NativeProducer();var coordinator=new BatchUpdateCoordinator(Router(native));
        var preparation=await coordinator.PrepareAsync([Row()],default);var consent=preparation.CreateConfirmation();
        Assert.Equal("1.8.4",preparation.Items.Single().Review!.Row.Catalog.Latest!.Version);
        native.NativeVersion="3.8.0";
        var result=await coordinator.ConfirmAsync(preparation,consent,new Progress<BatchUpdateProgress>(),default);
        Assert.Equal(0,native.Applies);Assert.Equal(0,result.UpdatedCount);
        Assert.Equal(AppUpdatePreparationStage.NativeApplicability,result.Items.Single().PreparationFailure!.Stage);
    }
    [Fact] public async Task StaleProducerProofCannotAdaptTheInitialTarget()
    {
        var native = new NativeProducer { RefreshedSource = DateTimeOffset.UtcNow.AddDays(-2) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Router(native).PrepareAsync(Row(), null, default));
        Assert.Equal(0, native.Applies);
    }

    [Fact] public async Task ChangedNativeDefaultBetweenScanAndPreparationCannotIssueAnExecutableReview()
    {
        var scan=Row();var native=new NativeProducer {NativeVersion="1.8.5"};
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Router(native).PrepareAsync(scan,null,default));
        Assert.Equal(0,native.Applies);
    }
}
