using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class DependencyWorkerCancellationTests
{
    // These worker-entry cases require an affirmative installed-aware scan so they
    // reach the injected identity guard. Unknown native fixtures remain negative.
    private static AppUpdateReview AffirmativeReview()
    {var review=DependencyUpdateFlowTests.Review();return review with{Row=NativeScanFixture.Available(review.Row)};}

    private sealed class Guard(CancellationTokenSource source,bool cancel):INativeProductIdentityGuard
    {
        public int Calls;
        public Task ValidateAsync(InstalledApp app,string package,CancellationToken ct)
        {Calls++;if(cancel){source.Cancel();ct.ThrowIfCancellationRequested();}throw new InvalidOperationException("Inert identity rejection before native COM");}
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task Cancellation_before_or_during_revalidation_is_cancelled_without_mutation(bool during)
    {
        using var source=new CancellationTokenSource();var guard=new Guard(source,true);var stages=new List<AppUpdatePreparationStep>();
        var backend=new WinGetAppUpdateBackend(identityGuard:guard,diagnostic:stages.Add);if(!during)source.Cancel();
        var result=await backend.ApplyFromDependencyWorkerAsync(AffirmativeReview(),new Progress<AppUpdateProgress>(),source.Token);
        Assert.Equal(during?1:0,guard.Calls);Assert.DoesNotContain(stages,s=>s.Stage==AppUpdatePreparationStage.SourceConnection);
        Assert.Equal("Cancelled",result.Status);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.False(result.VerifiedUpdated);
    }
    [Fact]public async Task Noncancellation_identity_failure_remains_not_started()
    {
        using var source=new CancellationTokenSource();var guard=new Guard(source,false);var stages=new List<AppUpdatePreparationStep>();
        var result=await new WinGetAppUpdateBackend(identityGuard:guard,diagnostic:stages.Add).ApplyFromDependencyWorkerAsync(AffirmativeReview(),new Progress<AppUpdateProgress>(),source.Token);
        Assert.Equal(1,guard.Calls);Assert.DoesNotContain(stages,s=>s.Stage==AppUpdatePreparationStage.SourceConnection);
        Assert.Equal("NotStarted",result.Status);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);
    }
}
