using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;

namespace Upracadabra.Tests;

public sealed class AppUpdateCoordinatorTests
{
    [Theory]
    [InlineData(AppUpdatePhase.Downloading,0.54,54)]
    [InlineData(AppUpdatePhase.Downloading,1.0,100)]
    public void NativeFractionsBecomeHonestPercentages(AppUpdatePhase phase,double fraction,double expected)
        =>Assert.Equal(expected,AppUpdateProgress.FromFraction(phase,fraction).Percent);
    [Theory]
    [InlineData(AppUpdatePhase.Installing,0)]
    [InlineData(AppUpdatePhase.Downloading,1.54)]
    [InlineData(AppUpdatePhase.Queued,0.5)]
    public void MissingOrInvalidNativeProgressIsIndeterminate(AppUpdatePhase phase,double fraction)
        =>Assert.Null(AppUpdateProgress.FromFraction(phase,fraction).Percent);
    private static AppRow Row => NativeScanFixture.Available(new(new("product:fixture:user", "Fixture app", "Publisher", "1.0", "x64", "user", "", ["fixture"])
        {ProductCode="{01234567-89AB-CDEF-0123-456789ABCDEF}",InstallerType="msi",CatalogPackageId="Fixture.App"},
        new(MatchConfidence.High, CheckOutcome.Success, new(ManifestResolver.PublicSourceId,"Fixture.App","2.0","","x64","msi",null)
            {Scope="user",IsApplicable=true},VersionRelation.Greater,DateTimeOffset.UtcNow,"fixture"),AppStatus.UpdateAvailable,false));
    private sealed class Backend : IAppUpdateBackend
    {
        public int Applies; public bool ChangeTerms; public bool ChangeSelection; public bool SourceConsent; public TaskCompletionSource<AppUpdateResult>? Completion;
        public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? source,CancellationToken ct)
            => Task.FromResult(new AppUpdateReview(row,"Publisher",[],[new("License",ChangeTerms?"Changed terms":"Original terms","https://example.test/license")],SourceConsent,DateTimeOffset.UtcNow) { InstallerSignature=ChangeSelection?"different native selection policy":"native installed-aware selection" });
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
        { Applies++; progress.Report(new(AppUpdatePhase.Installing)); return Completion?.Task ?? Task.FromResult(new AppUpdateResult(true,"Updated","Ok")); }
    }
    private sealed class InlineProgress(Action<AppUpdateProgress> action) : IProgress<AppUpdateProgress>
    { public void Report(AppUpdateProgress value)=>action(value); }
    private static IProgress<AppUpdateProgress> Ignore => new InlineProgress(_=>{});
    private sealed class Clock:TimeProvider{public DateTimeOffset Now=DateTimeOffset.UtcNow;public override DateTimeOffset GetUtcNow()=>Now;}
    [Fact] public async Task ReviewExpiresBeforeAnInstallerCanBeInvoked()
    {var b=new Backend();var row=Row;var clock=new Clock{Now=row.Catalog.CheckedAt};var c=new AppUpdateCoordinator(b,clock);var r=await c.PrepareAsync(row,null,CancellationToken.None);
        clock.Now+=TimeSpan.FromMinutes(6);await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(r,r.Fingerprint,Ignore,CancellationToken.None));Assert.Equal(0,b.Applies);}
    [Fact] public async Task PreparationNeverAppliesAnUpdate()
    {var b=new Backend();var c=new AppUpdateCoordinator(b);await c.PrepareAsync(Row,null,CancellationToken.None);Assert.Equal(0,b.Applies);}
    [Fact] public async Task ExactReviewIsRequiredAndCanBeUsedOnlyOnce()
    {var b=new Backend();var c=new AppUpdateCoordinator(b);var r=await c.PrepareAsync(Row,null,CancellationToken.None);
        Assert.True((await c.ConfirmAsync(r,r.Fingerprint,Ignore,CancellationToken.None)).VerifiedUpdated);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(r,r.Fingerprint,Ignore,CancellationToken.None));Assert.Equal(1,b.Applies);}
    [Fact] public async Task ChangedTermsInvalidateConfirmation()
    {var b=new Backend();var c=new AppUpdateCoordinator(b);var r=await c.PrepareAsync(Row,null,CancellationToken.None);b.ChangeTerms=true;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(r,r.Fingerprint,Ignore,CancellationToken.None));Assert.Equal(0,b.Applies);}
    [Fact] public async Task ChangedNativeSelectionReceiptInvalidatesConfirmation()
    {var b=new Backend();var c=new AppUpdateCoordinator(b);var r=await c.PrepareAsync(Row,null,CancellationToken.None);b.ChangeSelection=true;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(r,r.Fingerprint,Ignore,CancellationToken.None));Assert.Equal(0,b.Applies);}
    [Fact] public async Task ArbitraryOrAlteredReviewCannotBeApplied()
    {var b=new Backend();var c=new AppUpdateCoordinator(b);var r=await c.PrepareAsync(Row,null,CancellationToken.None);
        var changed=r with{Publisher="Someone else"};await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(changed,changed.Fingerprint,Ignore,CancellationToken.None));Assert.Equal(0,b.Applies);}
    [Fact] public async Task UnacceptedSourceTermsCannotInvokeInstaller()
    {var b=new Backend{SourceConsent=true};var c=new AppUpdateCoordinator(b);var r=await c.PrepareAsync(Row,null,CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(r,r.Fingerprint,Ignore,CancellationToken.None));Assert.Equal(0,b.Applies);}
    [Fact] public async Task EarlierReviewCannotBorrowAReissuedConfirmation()
    {var b=new Backend();var c=new AppUpdateCoordinator(b);var row=Row;var old=await c.PrepareAsync(row,null,CancellationToken.None);
        await c.PrepareAsync(row,null,CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(old,old.Fingerprint,Ignore,CancellationToken.None));Assert.Equal(0,b.Applies);}
    [Fact] public async Task InstallerCompletionOwnsBusyGateDespiteCancellation()
    {var b=new Backend{Completion=new(TaskCreationOptions.RunContinuationsAsynchronously)};var c=new AppUpdateCoordinator(b);
        var r=await c.PrepareAsync(Row,null,CancellationToken.None);using var cancel=new CancellationTokenSource();
        var apply=c.ConfirmAsync(r,r.Fingerprint,Ignore,cancel.Token);cancel.Cancel();Assert.True(c.IsBusy);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>c.PrepareAsync(Row,null,CancellationToken.None));
        b.Completion.SetResult(new(false,"Restart may be required","Ok"));await apply;Assert.False(c.IsBusy);}
    private sealed class CancelPreparation:IAppUpdateBackend
    {
        public int Prepares,Applies;public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct)
        {if(++Prepares>1)throw new OperationCanceledException(ct);return Task.FromResult(new AppUpdateReview(row,"Publisher",[],[],false,DateTimeOffset.UtcNow));}
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct){Applies++;throw new InvalidOperationException();}
    }
    [Fact]public async Task CancellationDuringConfirmationPreparationReturnsTrustedNoStart()
    {var backend=new CancelPreparation();var coordinator=new AppUpdateCoordinator(backend);var review=await coordinator.PrepareAsync(Row,null,default);var result=await coordinator.ConfirmAsync(review,review.Fingerprint,Ignore,default);Assert.Equal("Cancelled",result.Status);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.False(result.ReconciliationRequired);Assert.Equal(0,backend.Applies);}

}
