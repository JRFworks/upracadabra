using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;
namespace Upracadabra.Tests;
public sealed class BatchUpdateTests
{
    private static AppRow Row(string id)=>NativeScanFixture.Available(new(new(id,id,"Publisher","1.0","x64","user","",["Fixture"]){ProductCode=id,InstallerType="msi"},
        new(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,id,"2.0","","x64","msi",null){Scope="user",IsApplicable=true},VersionRelation.Greater,DateTimeOffset.UtcNow,"Fixture"),AppStatus.UpdateAvailable,false));
    [Fact]public async Task Dependency_is_last_in_the_prepared_confirmable_queue()
    {
        var dependency=Row("Microsoft.AppInstaller");dependency=dependency with{Installed=dependency.Installed with{PackageFamilyName=UpdaterDependencyPolicy.Family}};
        var coordinator=new BatchUpdateCoordinator(new Backend());var prepared=await coordinator.PrepareAsync([dependency,Row("Alpha"),Row("Beta")],default);
        Assert.Equal(new[]{"Alpha","Beta","Microsoft.AppInstaller"},prepared.Items.Select(x=>x.Row.Installed.Identity));
    }
    private sealed class Clock:TimeProvider{public DateTimeOffset Now=DateTimeOffset.UtcNow;public override DateTimeOffset GetUtcNow()=>Now;}
    private sealed class Backend:IAppUpdateBackend
    {
        public List<string> Applied=[];public string? ChangedTarget;public bool ChangedTerms,RequiresSource;public TaskCompletionSource<AppUpdateResult>? Held;
        public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? accepted,CancellationToken ct)=>Task.FromResult(new AppUpdateReview(
            ChangedTarget==row.Installed.Identity?row with{Catalog=row.Catalog with{Latest=row.Catalog.Latest! with{Version="3.0"}}}:row,"Publisher",
            RequiresSource?[new("Source","Exact source terms","https://example.test/source")]:[],
            [new("Package",ChangedTerms?"Changed package terms":"Exact package terms","https://example.test/package")],RequiresSource&&accepted is null,DateTimeOffset.UtcNow));
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
        {Applied.Add(review.Row.Installed.Identity);progress.Report(new(AppUpdatePhase.Installing));return Held?.Task??Task.FromResult(new AppUpdateResult(true,"Version verified; restart may be required","Ok"));}
    }
    private sealed class Progress:IProgress<BatchUpdateProgress>{public void Report(BatchUpdateProgress value){}}
    private static Dictionary<string,string> Consent(BatchUpdatePreparation prep)=>prep.Items.Where(x=>x.Ready).ToDictionary(x=>x.Key,x=>x.Review!.Fingerprint);
    [Fact]public async Task EveryDetectedItemIsReviewedOrExplicitlyBlocked()
    {var backend=new Backend();var c=new BatchUpdateCoordinator(backend);var p=await c.PrepareAsync([Row("A"),Row("B") with{IsStale=true}],CancellationToken.None);
        Assert.Equal(2,p.DetectedCount);Assert.Equal(1,p.ReadyCount);Assert.NotNull(p.Items[1].BlockedReason);Assert.Empty(backend.Applied);
        var result=await c.ConfirmAsync(p,Consent(p),new Progress(),CancellationToken.None);Assert.Equal(2,result.Items.Count);Assert.Equal(BatchItemDisposition.Blocked,result.Items[1].Disposition);Assert.Single(backend.Applied);}
    [Fact]public async Task MissingPerItemConsentCannotApplyAnything()
    {var b=new Backend();var c=new BatchUpdateCoordinator(b);var p=await c.PrepareAsync([Row("A"),Row("B")],CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(p,new Dictionary<string,string>{{p.Items[0].Key,p.Items[0].Review!.Fingerprint}},new Progress(),CancellationToken.None));Assert.Empty(b.Applied);}
    [Fact]public async Task ChangedTargetCannotBorrowEarlierBatchConsent()
    {var b=new Backend();var c=new BatchUpdateCoordinator(b);var p=await c.PrepareAsync([Row("A"),Row("B")],CancellationToken.None);b.ChangedTarget="A";
        var r=await c.ConfirmAsync(p,Consent(p),new Progress(),CancellationToken.None);Assert.Equal(BatchItemDisposition.NeedsReview,r.Items[0].Disposition);Assert.Equal(new[]{"B"},b.Applied);}
    [Fact]public async Task ChangedTermsApplyNoInstaller()
    {var b=new Backend();var c=new BatchUpdateCoordinator(b);var p=await c.PrepareAsync([Row("A")],CancellationToken.None);b.ChangedTerms=true;
        var r=await c.ConfirmAsync(p,Consent(p),new Progress(),CancellationToken.None);Assert.Equal(BatchItemDisposition.NeedsReview,r.Items[0].Disposition);Assert.Empty(b.Applied);}
    [Fact]public async Task QueueAuthorizationExpiresBeforeStarting()
    {var b=new Backend();var clock=new Clock();var c=new BatchUpdateCoordinator(b,clock);var p=await c.PrepareAsync([Row("A")],CancellationToken.None);clock.Now+=TimeSpan.FromMinutes(6);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(p,Consent(p),new Progress(),CancellationToken.None));Assert.Empty(b.Applied);}
    [Fact]public async Task CancellationWaitsForActiveInstallerAndReportsRemainingItems()
    {var b=new Backend{Held=new(TaskCreationOptions.RunContinuationsAsynchronously)};var c=new BatchUpdateCoordinator(b);var p=await c.PrepareAsync([Row("A"),Row("B")],CancellationToken.None);using var ct=new CancellationTokenSource();
        var pending=c.ConfirmAsync(p,Consent(p),new Progress(),ct.Token);ct.Cancel();Assert.True(c.IsBusy);Assert.False(pending.IsCompleted);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>c.PrepareAsync([Row("C")],CancellationToken.None));b.Held.SetResult(new(false,"Installer finished; version unverified","Ok"));var r=await pending;
        Assert.Single(b.Applied);Assert.Equal(BatchItemDisposition.FinishedUnverified,r.Items[0].Disposition);Assert.Equal(BatchItemDisposition.Cancelled,r.Items[1].Disposition);Assert.False(c.IsBusy);}
    [Fact]public async Task SourceTermsMustBeExplicitAndExact()
    {var b=new Backend{RequiresSource=true};var c=new BatchUpdateCoordinator(b);var p=await c.PrepareAsync([Row("A")],CancellationToken.None);Assert.True(p.NeedsSourceConsent);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(p,new Dictionary<string,string>(),new Progress(),CancellationToken.None));
        p=await c.AcceptSourcesAsync(p,p.Items.ToDictionary(x=>x.Key,x=>x.Review!.Fingerprint),CancellationToken.None);Assert.False(p.NeedsSourceConsent);
        await c.ConfirmAsync(p,Consent(p),new Progress(),CancellationToken.None);Assert.Single(b.Applied);}
    [Fact]public async Task LongActiveQueueStillRevalidatesOriginalExactTargets()
    {var b=new Backend{Held=new(TaskCreationOptions.RunContinuationsAsynchronously)};var clock=new Clock();var c=new BatchUpdateCoordinator(b,clock);var p=await c.PrepareAsync([Row("A"),Row("B")],CancellationToken.None);
        var run=c.ConfirmAsync(p,Consent(p),new Progress(),CancellationToken.None);clock.Now+=TimeSpan.FromMinutes(15);b.Held.SetResult(new(true,"Verified","Ok"));await run;
        Assert.Equal(new[]{"A","B"},b.Applied);}
    [Fact]public async Task CompletedBatchReceiptCannotBeReplayed()
    {var b=new Backend();var c=new BatchUpdateCoordinator(b);var p=await c.PrepareAsync([Row("A")],CancellationToken.None);await c.ConfirmAsync(p,Consent(p),new Progress(),CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(p,Consent(p),new Progress(),CancellationToken.None));Assert.Single(b.Applied);}
    [Fact]public async Task DuplicateIdentityAndCancelledPreparationNeverApply()
    {var b=new Backend();var c=new BatchUpdateCoordinator(b);await Assert.ThrowsAsync<InvalidOperationException>(()=>c.PrepareAsync([Row("A"),Row("A")],CancellationToken.None));using var ct=new CancellationTokenSource();ct.Cancel();var p=await c.PrepareAsync([Row("A")],ct.Token);
        Assert.True(p.Cancelled);await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(p,Consent(p),new Progress(),CancellationToken.None));Assert.Empty(b.Applied);}

    private sealed class PreparationProgress : IProgress<BatchUpdateProgress>
    {
        public List<BatchUpdateProgress> Values=[];
        public Action<BatchUpdateProgress>? OnReport;
        public void Report(BatchUpdateProgress value){Values.Add(value);OnReport?.Invoke(value);}
    }
    [Fact] public async Task BatchPreparationReportsEveryOriginalPositionWithoutStartingUpdates()
    {
        var backend=new Backend();var coordinator=new BatchUpdateCoordinator(backend);
        AppRow[] rows=[Row("A"),Row("B") with{IsStale=true},Row("C")];
        var progress=new PreparationProgress();
        var preparation=await coordinator.PrepareAsync(rows,CancellationToken.None,(IProgress<BatchUpdateProgress>)progress);
        Assert.Equal(new[]{1,2,3},progress.Values.Select(x=>x.Position));
        Assert.All(progress.Values,x=>{Assert.Equal(3,x.TotalCount);Assert.Equal(AppUpdatePhase.Preparing,x.Progress.Phase);Assert.Null(x.Progress.Percent);});
        Assert.Equal(rows.Select(x=>x.Installed.Identity),progress.Values.Select(x=>x.Row.Installed.Identity));
        Assert.Equal(3,preparation.Items.Count);Assert.Equal(2,preparation.ReadyCount);Assert.Empty(backend.Applied);
    }
    [Fact] public async Task BatchPreparationCancellationRetainsFullCountAndStartsNoUpdate()
    {
        var backend=new Backend();var coordinator=new BatchUpdateCoordinator(backend);using var cancellation=new CancellationTokenSource();
        AppRow[] rows=[Row("A"),Row("B"),Row("C")];
        var progress=new PreparationProgress{OnReport=state=>{if(state.Position==1)cancellation.Cancel();}};
        var preparation=await coordinator.PrepareAsync(rows,cancellation.Token,(IProgress<BatchUpdateProgress>)progress);
        Assert.True(preparation.Cancelled);Assert.Equal(3,preparation.Items.Count);
        Assert.Equal(new[]{1,2,3},progress.Values.Select(x=>x.Position));Assert.All(progress.Values,x=>Assert.Equal(3,x.TotalCount));
        Assert.Empty(backend.Applied);
    }
    [Fact] public async Task BatchSourcePreparationProgressUsesOriginalPositionsAndNoInstallerConsent()
    {
        var backend=new Backend{RequiresSource=true};var coordinator=new BatchUpdateCoordinator(backend);
        AppRow[] rows=[Row("A"),Row("B") with{IsStale=true},Row("C")];
        var preparation=await coordinator.PrepareAsync(rows,CancellationToken.None);
        var accepted=preparation.Items.Where(x=>x.Review?.SourceConsentRequired==true).ToDictionary(x=>x.Key,x=>x.Review!.Fingerprint);
        var progress=new PreparationProgress();
        var reviewed=await coordinator.AcceptSourcesAsync(preparation,accepted,CancellationToken.None,(IProgress<BatchUpdateProgress>)progress);
        Assert.Equal(new[]{1,3},progress.Values.Select(x=>x.Position));Assert.All(progress.Values,x=>Assert.Equal(3,x.TotalCount));
        Assert.Equal(3,reviewed.Items.Count);Assert.False(reviewed.NeedsSourceConsent);Assert.Empty(backend.Applied);
    }
}
