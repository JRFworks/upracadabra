using Upracadabra.App.Updates;
using Upracadabra.Core.Updates;
using Xunit;

namespace Upracadabra.Tests;

public sealed class OwnUpdatePromptTests
{
    private static SelfUpdatePolicy Policy => new("JRF.Upracadabra","win-x64-stable","x64","0.1.7",Path.Combine(Path.GetTempPath(), "Upracadabra-test-releases"));
    [Fact] public async Task AutomaticCheckShowsOfferWithoutDownloadingOrApplying()
    {
        var backend=new Backend(); var model=new OwnUpdateController(new(backend,Policy,()=>true));
        await model.CheckAsync(automatic:true); Assert.True(model.OfferVisible); Assert.Equal("0.1.8",model.Offer!.Version);
        Assert.Equal(0,backend.Downloads); Assert.Equal(0,backend.Applies);
    }
    [Fact]
    public async Task DisablingStartupChecksAlsoSuppressesAutomaticReleaseRequests()
    {
        var backend = new Backend();
        var enabled = false;
        using var model = new OwnUpdateController(new(backend, Policy, () => true),
            automaticChecksEnabled: () => enabled);
        await model.CheckAsync(automatic:true);
        Assert.Equal(0, backend.Checks);
        Assert.False(model.OfferVisible);
        enabled = true;
        await model.CheckAsync(automatic:true);
        Assert.Equal(1, backend.Checks);
        Assert.True(model.OfferVisible);
    }
    [Fact] public async Task LaterDoesNotDownloadOrAuthorizeAutomaticApply()
    {
        var backend=new Backend(); var model=new OwnUpdateController(new(backend,Policy,()=>true));
        await model.CheckAsync(automatic:true); model.Later(); Assert.False(model.OfferVisible); Assert.Equal(0,backend.Downloads); Assert.Equal(0,backend.Applies);
    }
    [Fact] public async Task AutomaticChecksHaveAtLeastOneDayCadenceAndManualRetryIsExplicit()
    {
        var clock=new ManualClock(); var backend=new Backend(); var model=new OwnUpdateController(new(backend,Policy,()=>true),clock);
        await model.CheckAsync(automatic:true); clock.Advance(TimeSpan.FromHours(23)); await model.CheckAsync(automatic:true); Assert.Equal(1,backend.Checks);
        await model.CheckAsync(); Assert.Equal(2,backend.Checks); clock.Advance(TimeSpan.FromHours(25)); await model.CheckAsync(automatic:true); Assert.Equal(3,backend.Checks);
    }
    [Fact] public async Task ExplicitInstallIsRequiredAndUsesTheCheckedOffer()
    {
        var backend=new Backend(); var model=new OwnUpdateController(new(backend,Policy,()=>true)); await model.CheckAsync(automatic:true);
        await model.InstallAsync(); Assert.Equal(1,backend.Downloads); Assert.Equal(1,backend.Applies); Assert.False(model.OfferVisible);
    }
    [Fact] public async Task AutomaticFailureIsVisibleWithoutBreakingInventoryOrApplying()
    {
        var backend=new Backend { Failure=new DirectoryNotFoundException("The release source is unavailable.") }; var model=new OwnUpdateController(new(backend,Policy,()=>true));
        await model.CheckAsync(automatic:true); Assert.False(model.IsBusy); Assert.Contains("unavailable",model.Message); Assert.False(model.OfferVisible); Assert.Equal(0,backend.Applies);
        backend.Failure=null; await model.CheckAsync(); Assert.True(model.OfferVisible);
    }
    private sealed class Backend:ISelfUpdateBackend
    {
        public int Checks,Downloads,Applies; public Exception? Failure;
        public Task<SelfUpdateOffer?> CheckAsync(CancellationToken ct) { Checks++; if(Failure is not null)throw Failure; return Task.FromResult<SelfUpdateOffer?>(new(Guid.NewGuid(),Policy.PackageId,"0.1.8",Policy.Channel,"x64",Policy.FeedDirectory)); }
        public Task DownloadAndValidateAsync(SelfUpdateOffer offer,IProgress<int>? progress,CancellationToken ct){Downloads++;return Task.CompletedTask;}
        public Task<InstallerHandoffResult> LaunchInstallerAsync(SelfUpdateOffer offer,CancellationToken ct){Applies++;return Task.FromResult(InstallerHandoffResult.Started);}
    }
}
