using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Upracadabra.App.Updates;
using Upracadabra.Core.Updates;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
namespace Upracadabra.App;
public partial class MainWindow
{
 private static RefinementOwnBackend? refinementOwn;
 internal static OwnUpdateController CreateRefinementController()
 {
  var current=typeof(App).Assembly.GetName().Version!.ToString(3);var version=Version.Parse(current);var next=new Version(version.Major,version.Minor,version.Build+1).ToString(3);
  refinementOwn=new(new(Guid.NewGuid(),App.PackageId,next,App.Channel,"x64",OwnReleaseSources.PublicRepository){ReleaseNotes="Isolated native fixture; no release or installer used."});
  return new(new(refinementOwn,new(App.PackageId,App.Channel,"x64",current,OwnReleaseSources.PublicRepository),()=>true));
 }
 private Task RunRefinementDiagnosticAsync()=>RunOwnerCorrectionDiagnosticAsync();
 private sealed class RefinementOwnBackend(SelfUpdateOffer offer):ISelfUpdateBackend
 {
  public bool Unavailable=true,HoldCheck,AllowInertInstall,HoldDownload,FailDownload;
  public readonly TaskCompletionSource DownloadEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);
  public async Task<SelfUpdateOffer?> CheckAsync(CancellationToken ct){if(HoldCheck)await Task.Delay(Timeout.Infinite,ct);if(Unavailable)throw new InvalidDataException("The approved release source has no readable current release.");return offer;}
  public async Task DownloadAndValidateAsync(SelfUpdateOffer offer,IProgress<int>? progress,CancellationToken ct){if(!AllowInertInstall)throw new InvalidOperationException("Fixture cannot acquire installer bytes.");DownloadEntered.TrySetResult();progress?.Report(30);if(HoldDownload)await Task.Delay(Timeout.Infinite,ct);if(FailDownload)throw new InvalidDataException("Controlled verification failure; no bytes acquired.");}
  public Task<InstallerHandoffResult> LaunchInstallerAsync(SelfUpdateOffer offer,CancellationToken ct)=>AllowInertInstall?Task.FromResult(InstallerHandoffResult.Cancelled):throw new InvalidOperationException("Fixture cannot launch installers.");
 }
 private sealed class RefinementBatchBackend:IAppUpdateBackend
 {
  public int Applied;
  public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? source,CancellationToken ct)=>Task.FromResult(new AppUpdateReview(row,row.Installed.Publisher!,[],[],false,DateTimeOffset.UtcNow));
  public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct){ct.ThrowIfCancellationRequested();Applied++;progress.Report(new(AppUpdatePhase.Finished));return Task.FromResult(new AppUpdateResult(true,"Fake update verified.","Ok"));}
 }
 private sealed class RefinementCancelledBackend:IAppUpdateBackend
 {
  public int Applied;
  public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? source,CancellationToken ct)=>Task.FromResult(new AppUpdateReview(row,row.Installed.Publisher!,[],[],false,DateTimeOffset.UtcNow));
  public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct){Applied++;progress.Report(new(AppUpdatePhase.Finished));return Task.FromResult(new AppUpdateResult(false,"WinGet reported cancellation. No successful update is claimed.","Cancelled",unchecked((int)0x800704C7)));}
 }
}
