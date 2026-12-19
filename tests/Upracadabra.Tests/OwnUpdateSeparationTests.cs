using Upracadabra.App.Updates;
using Upracadabra.Core.Updates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class OwnUpdateSeparationTests
{
 private sealed class Backend:ISelfUpdateBackend
 {
  public bool HoldCheck,HoldDownload;public SelfUpdateOffer Offer=new(Guid.NewGuid(),"JRF.Upracadabra","0.1.14","win-x64-stable","x64",OwnReleaseSources.PublicRepository);
  public async Task<SelfUpdateOffer?> CheckAsync(CancellationToken ct){if(HoldCheck)await Task.Delay(Timeout.Infinite,ct);return Offer;}
  public async Task DownloadAndValidateAsync(SelfUpdateOffer offer,IProgress<int>? progress,CancellationToken ct){if(HoldDownload)await Task.Delay(Timeout.Infinite,ct);}
  public Task<InstallerHandoffResult> LaunchInstallerAsync(SelfUpdateOffer offer,CancellationToken ct)=>Task.FromResult(InstallerHandoffResult.Cancelled);
 }
 private static OwnUpdateController Create(Backend backend)=>new(new(backend,new("JRF.Upracadabra","win-x64-stable","x64","0.1.13",OwnReleaseSources.PublicRepository),()=>true));
 [Fact]public async Task MetadataCheckDoesNotBlockOtherAppUpdates(){var backend=new Backend{HoldCheck=true};using var controller=Create(backend);var checking=controller.CheckAsync();Assert.True(controller.IsBusy);try{Assert.False(controller.BlocksOtherUpdates);}finally{controller.Cancel();await checking;}}
 [Fact]public async Task InstallerPreparationStillBlocksOtherAppUpdates(){var backend=new Backend{HoldDownload=true};using var controller=Create(backend);await controller.CheckAsync();var preparing=controller.InstallAsync();Assert.True(controller.BlocksOtherUpdates);controller.Cancel();await preparing;Assert.False(controller.BlocksOtherUpdates);}
 [Fact]public void MissingOwnReleaseMessageIsShortAndIndependent(){var message=SelfUpdateFailureMessages.Explain(new InvalidDataException("The approved release source has no readable current release. Check again later; this does not establish that Upracadabra is up to date."));Assert.Equal("Upracadabra release unavailable. Other apps can still be updated.",message);}
}
