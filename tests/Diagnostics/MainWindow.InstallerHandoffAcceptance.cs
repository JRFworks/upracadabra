using System.IO;
using System.Text.Json;
using System.Windows;
using Upracadabra.App.Updates;
using Upracadabra.Core.Updates;
namespace Upracadabra.App;
public partial class MainWindow
{
 private static HandoffFixtureBackend? handoffFixture;
 internal static OwnUpdateController CreateHandoffFixtureController()
 {
  var current=typeof(App).Assembly.GetName().Version!.ToString(3);var version=Version.Parse(current);var next=new Version(version.Major,version.Minor,version.Build+1).ToString(3);
  handoffFixture=new(new(Guid.NewGuid(),App.PackageId,next,App.Channel,"x64",OwnReleaseSources.PublicRepository){ReleaseNotes="Isolated own-update handoff fixture; no network, installer or installed data."});
  var policy=new SelfUpdatePolicy(App.PackageId,App.Channel,"x64",current,OwnReleaseSources.PublicRepository);
  return new(new(handoffFixture,policy,()=>true));
 }
 private async Task RunOwnHandoffDiagnosticAsync()
 {
  var directory=smokeDirectory!;Directory.CreateDirectory(directory);var checks=new List<string>();AboutContent? about=null;Task<bool>? aboutTask=null;
  void Require(bool value,string text){checks.Add((value?"PASS: ":"FAIL: ")+text);if(!value)throw new InvalidOperationException(text);}
  async Task Idle()=>await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
  try
  {
   viewModel.SetSnapshot(new(MockupRows(),[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));await Idle();
   Require(!((App)Application.Current).HasExclusiveInstance,"Fixture cannot authorize production own updates");
   await ownUpdates.CheckAsync();await Idle();aboutTask=ShowAboutAsync();about=hostedAbout!;await Idle();
   Require(OwnUpdateBanner.Visibility==Visibility.Visible&&about.InstallButton.IsEnabled,"Shared main/About checked offer");
   Require(about.InstallButton.Content.ToString()!.Contains("Install update"),"Installer action label");
   ownUpdates.Later();Require(!ownUpdates.OfferVisible&&handoffFixture!.Downloads==0,"Later downloads nothing");
   CompleteModal(false);await aboutTask;handoffFixture!.HoldDownload=true;
   OnOwnInstall(OwnUpdateInstall,new RoutedEventArgs());await Idle();about=hostedAbout!;aboutTask=modalCompletion!.Task;
   Require(ModalActive&&ownUpdates.IsBusy&&handoffFixture.Downloads==1&&!about.InstallButton.IsEnabled&&about.CancelButton.IsVisible,"Production own-Install starts immediately while shared About remains open");
   SaveWindowScreenshot(this,Path.Combine(directory,"handoff-immediate-open-about.png"));
   ownUpdates.Cancel();for(var i=0;i<100&&ownUpdates.IsBusy;i++)await Task.Delay(25);await Idle();Require(!ownUpdates.IsBusy&&!ownUpdates.InstallerHandoffStarted&&handoffFixture.Launches==0&&IsVisible,"Preparation cancellation keeps app open without launch");
   CompleteModal(false);await aboutTask;await Idle();
   var dismissalFailures=new List<string>();
   void RecordDismissal(bool value,string text){checks.Add((value?"PASS: ":"FAIL: ")+text);if(!value)dismissalFailures.Add(text);}
   foreach(var downloading in new[]{false,true})
   foreach(var viaEscape in new[]{false,true})
   {
    handoffFixture.HoldDownload=false;handoffFixture.HoldCheck=false;
    if(downloading)await ownUpdates.CheckAsync();
    aboutTask=ShowAboutAsync();await Idle();handoffFixture.HoldDownload=downloading;handoffFixture.HoldCheck=!downloading;
    var pending=downloading?ownUpdates.InstallAsync():ownUpdates.CheckAsync();await Idle();
    var kind=downloading?"download":"check";var dismissal=viaEscape?"Escape":"Close";
    Require(ownUpdates.IsBusy&&!pending.IsCompleted,"Held fake "+kind+" is active before "+dismissal);
    if(viaEscape)OnKeyDown(this,new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,System.Windows.PresentationSource.FromVisual(this)!,0,System.Windows.Input.Key.Escape){RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent});
    else currentModal!.CancelButton.RaiseEvent(new(System.Windows.Controls.Button.ClickEvent));
    await aboutTask;await Idle();await Task.Delay(30);
    var persisted=ownUpdates.IsBusy&&!pending.IsCompleted;
    RecordDismissal(persisted,"About "+dismissal+" only unsubscribes while held "+kind+" continues");
    aboutTask=ShowAboutAsync();await Idle();about=hostedAbout!;var cancelledBefore=handoffFixture.Cancellations;
    about.CancelButton.RaiseEvent(new(System.Windows.Controls.Button.ClickEvent));await pending.WaitAsync(TimeSpan.FromSeconds(5));await Idle();
    RecordDismissal(persisted&&!ownUpdates.IsBusy&&handoffFixture.Cancellations==cancelledBefore+1&&handoffFixture.Launches==0&&IsVisible,"Explicit About Cancel stops the retained "+kind+" after "+dismissal);
    CompleteModal(false);await aboutTask;handoffFixture.HoldCheck=false;handoffFixture.HoldDownload=false;await Idle();
   }
   if(dismissalFailures.Count>0)throw new InvalidOperationException(string.Join("; ",dismissalFailures));
   aboutTask=ShowAboutAsync();await Idle();about=hostedAbout!;
   handoffFixture.HoldDownload=false;handoffFixture.Result=InstallerHandoffResult.Cancelled;await ownUpdates.CheckAsync();await ownUpdates.InstallAsync();await Idle();
   Require(!ownUpdates.InstallerHandoffStarted&&ownUpdates.Offer is not null&&about.InstallButton.IsEnabled&&IsVisible,"Unaccepted wizard retains retry and app");
   SaveWindowScreenshot(this,Path.Combine(directory,"handoff-cancelled-about.png"));
   handoffFixture.Result=InstallerHandoffResult.Started;await ownUpdates.InstallAsync();await Idle();
   Require(ownUpdates.InstallerHandoffStarted&&ownUpdates.Offer is null&&!about.InstallButton.IsEnabled,"Accepted fake wizard consumes offer");
   Require(ownUpdates.Message.Contains("Complete its wizard")&&!ownUpdates.Message.Contains("Restarting"),"No false installation or restart success");
   Require(IsVisible&&!ownShutdownQueued,"Fixture prevents actual application shutdown handoff");
   SaveWindowScreenshot(this,Path.Combine(directory,"handoff-started-about.png"));
   File.WriteAllText(Path.Combine(directory,"result.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,FakeDownloads=handoffFixture.Downloads,FakeLaunches=handoffFixture.Launches,FakeCancellations=handoffFixture.Cancellations,RealNetworkRequests=0,RealInstallerLaunches=0,InstalledDataUsed=false,ActualUacOrInstallTested=false},new JsonSerializerOptions{WriteIndented=true}));CompleteModal(false);await aboutTask;await Idle();Close();
  }
  catch(Exception error){File.WriteAllText(Path.Combine(directory,"result.json"),JsonSerializer.Serialize(new{Passed=false,Checks=checks,Error=error.Message},new JsonSerializerOptions{WriteIndented=true}));CompleteModal(false);((App)Application.Current).Shutdown(1);}
 }
 private sealed class HandoffFixtureBackend(SelfUpdateOffer offer):ISelfUpdateBackend
 {
  public int Downloads,Launches,Cancellations;public bool HoldDownload,HoldCheck;public InstallerHandoffResult Result;
  public async Task<SelfUpdateOffer?> CheckAsync(CancellationToken ct){try{if(HoldCheck)await Task.Delay(Timeout.Infinite,ct);ct.ThrowIfCancellationRequested();return offer;}catch(OperationCanceledException){Cancellations++;throw;}}
  public async Task DownloadAndValidateAsync(SelfUpdateOffer selected,IProgress<int>? progress,CancellationToken ct){Downloads++;progress?.Report(60);try{if(HoldDownload)await Task.Delay(Timeout.Infinite,ct);ct.ThrowIfCancellationRequested();}catch(OperationCanceledException){Cancellations++;throw;}}
  public Task<InstallerHandoffResult> LaunchInstallerAsync(SelfUpdateOffer selected,CancellationToken ct){ct.ThrowIfCancellationRequested();Launches++;return Task.FromResult(Result);}
 }
}
