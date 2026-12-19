using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class TerminalRetryIntegrationTests:IDisposable
{
 readonly string root=Path.Combine(Path.GetTempPath(),"Upracadabra-terminal-retry-"+Guid.NewGuid().ToString("N"));
 sealed record Capture(DateTimeOffset CapturedAt,AppRow Row);
 static Capture Load()=>JsonSerializer.Deserialize<Capture>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","windows-terminal-prepared.json")),new JsonSerializerOptions{Converters={new JsonStringEnumConverter()}})!;
 sealed class Clock(DateTimeOffset at):TimeProvider{public override DateTimeOffset GetUtcNow()=>at;}
 sealed class Progress:IProgress<AppUpdateProgress>{public void Report(AppUpdateProgress value){}}
 static readonly Progress Ignore=new();
 static AppUpdateReview Review(AppRow row,DateTimeOffset at)=>new(row,row.Installed.Publisher,[],[],false,at){SelectionMode=NativeSelectionMode.NativeInstalledAwareV1};
 [Fact]public async Task SyntheticTerminalShapeCrossesNativeCancelDurableRestartAndRetry()
 {
  var capture=Load();Assert.Equal("",capture.Row.Installed.Publisher);Assert.Contains(capture.Row.Installed.IdentityEvidence,w=>w.Kind=="msix"&&w.Publisher=="Microsoft Corporation");
  var clock=new Clock(capture.CapturedAt.AddMilliseconds(1));var journal=new FileUpdateAttemptJournal(root,clock);var record=WinGetAppUpdateBackend.CreateAttemptRecord(Review(capture.Row,capture.CapturedAt));
  var primary=new TaskCompletionSource<NativeInstallOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);var observer=new TaskCompletionSource<NativeInstallOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);using var ct=new CancellationTokenSource();var nativeStarts=0;
  var running=new UpdateAttemptCoordinator(journal).ExecuteAsync(record.Request,record.Target,()=>NativeUpdateOperationRunner.RunAsync(report=>{nativeStarts++;report(new(AppUpdatePhase.Downloading,20));entered.SetResult();return new(primary.Task,()=>observer.Task,()=>primary.TrySetCanceled());},_=>throw new InvalidOperationException("No real installer target is claimed"),Ignore,ct.Token),ct.Token);
  await Task.WhenAny(entered.Task,running);if(running.IsCompleted)await running;
  Assert.True(entered.Task.IsCompleted);ct.Cancel();Assert.False(running.IsCompleted);Assert.False(UpdateAttemptScopePolicy.Assess(await journal.ReadAsync(default)).CanStart);
  observer.SetResult(new("DownloadError",unchecked((int)0x800704C7)));var cancelled=await running;Assert.Equal(UpdateCompletionEvidence.NoMutation,cancelled.CompletionEvidence);Assert.False(cancelled.ReconciliationRequired);
  journal=new FileUpdateAttemptJournal(root,clock);Assert.Equal(UpdateJournalState.Clear,(await journal.ReadAsync(default)).State);
  var saved=File.ReadAllText(Directory.GetFiles(root,"completed-*.jsonl").Single());Assert.Contains("Microsoft.WindowsTerminal",saved);Assert.Contains("Microsoft Corporation",saved);
  var retry=await new UpdateAttemptCoordinator(journal).ExecuteAsync(record.Request,record.Target,()=>{nativeStarts++;return Task.FromResult(new AppUpdateResult(false,"Controlled retry reached handoff; stopped before installer","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation});},default);
  Assert.Equal(2,nativeStarts);Assert.Equal(UpdateCompletionEvidence.NoMutation,retry.CompletionEvidence);Assert.Equal(UpdateJournalState.Clear,(await new FileUpdateAttemptJournal(root,clock).ReadAsync(default)).State);Assert.Equal(2,Directory.GetFiles(root,"completed-*.jsonl").Length);
 }
 [Theory][InlineData("missing-local")][InlineData("publisher-identity")][InlineData("full-name")][InlineData("scope")][InlineData("version")][InlineData("architecture")][InlineData("family")]
 public async Task MissingPublisherCannotBorrowIncompleteOrConflictingMsixIdentity(string change)
 {
  var x=Load();var app=x.Row.Installed;var witnesses=app.IdentityEvidence.ToArray();var index=Array.FindIndex(witnesses,w=>w.Kind=="msix");
  if(change=="missing-local")witnesses=witnesses.Where(w=>w.Kind!="msix").ToArray();
  else witnesses[index]=change switch{"publisher-identity"=>witnesses[index] with{PublisherIdentity=null},"full-name"=>witnesses[index] with{FullName="Other_1.0_x64__other"},"scope"=>witnesses[index] with{Scope="machine"},"version"=>witnesses[index] with{Version="1.0"},"architecture"=>witnesses[index] with{Architecture="arm64"},_=>witnesses[index] with{Key="Other_family"}};
  app=app with{IdentityEvidence=witnesses};var row=x.Row with{Installed=app};var record=WinGetAppUpdateBackend.CreateAttemptRecord(Review(row,x.CapturedAt));var journal=new FileUpdateAttemptJournal(root,new Clock(x.CapturedAt.AddMilliseconds(1)));
  Assert.False((await journal.BeginAsync(record.Request,record.Target,default)).Recorded);Assert.False(File.Exists(Path.Combine(root,FileUpdateAttemptJournal.FileName)));
 }
 [Theory][InlineData("fresh")][InlineData("stale")][InlineData("source")][InlineData("package")][InlineData("adapter")][InlineData("scope")][InlineData("architecture")][InlineData("receipt")][InlineData("receipt-missing-time")][InlineData("receipt-default-time")][InlineData("receipt-stale-time")][InlineData("receipt-future-time")][InlineData("receipt-missing-evidence")][InlineData("receipt-evidence")][InlineData("receipt-duplicate")][InlineData("receipt-other-target")]public async Task KnownEndedInstallerNeedsFreshNativePreparationBeforeRetry(string proof)
 {
  var capture=Load();var at=capture.CapturedAt.AddMilliseconds(1);var clock=new Clock(at);var journal=new FileUpdateAttemptJournal(root,clock);var record=WinGetAppUpdateBackend.CreateAttemptRecord(Review(capture.Row,capture.CapturedAt));
  var primary=new TaskCompletionSource<NativeInstallOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);using var ct=new CancellationTokenSource();var nativeCancels=0;
  var running=new UpdateAttemptCoordinator(journal).ExecuteAsync(record.Request,record.Target,()=>NativeUpdateOperationRunner.RunAsync(report=>{report(new(AppUpdatePhase.Installing));entered.SetResult();return new(primary.Task,()=>null,()=>nativeCancels++);},outcome=>Task.FromResult(new AppUpdateResult(false,"Controlled same-copy target remains unverified",outcome.Status)),Ignore,ct.Token),ct.Token);
  await entered.Task;ct.Cancel();Assert.Equal(0,nativeCancels);Assert.False(running.IsCompleted);Assert.True(UpdateAttemptScopePolicy.Assess(await journal.ReadAsync(default)).GlobalUncertainty);primary.SetResult(new("InstallError",unchecked((int)0x80070642),1602));var stopped=await running;Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted,stopped.CompletionEvidence);Assert.True(stopped.ReconciliationRequired);
  var held=Directory.GetFiles(root,"held-*.jsonl").Single();var bytes=File.ReadAllBytes(held);journal=new FileUpdateAttemptJournal(root,new Clock(at.AddSeconds(2)));var coordinator=new UpdateAttemptCoordinator(journal);var prepared=0;
  Assert.Equal(7,await coordinator.PrepareAsync(capture.Row.Installed,()=>{prepared++;return Task.FromResult(7);},default));Assert.Equal(1,prepared);var target=record.Target with{CheckedAt=proof!="stale"?at.AddSeconds(1):record.Target.CheckedAt};target=proof switch{"source"=>target with{SourceId="unrelated-source"},"package"=>target with{PackageId="Other.Package"},"adapter"=>target with{AdapterId="scoop"},"scope"=>target with{Scope="machine"},"architecture"=>target with{Architecture="arm64"},_=>target};
  if(proof=="receipt"){var id=(await journal.ReadAsync(default)).Attempts.Single().Id;File.WriteAllText(Path.Combine(root,$"retry-{id:N}.json"),"{}");}
  var request=record.Request;
  if(proof.StartsWith("receipt-",StringComparison.Ordinal))
  {
   Assert.True((await journal.ArchiveForFreshNativeRetryAsync(request,target,default)).Recorded);var receipt=Directory.GetFiles(root,"retry-*.json").Single();File.Move(Directory.GetFiles(root,"completed-*.jsonl").Single(),held);
   var data=JsonNode.Parse(File.ReadAllText(receipt))!.AsObject();
   switch(proof)
   {
    case "receipt-missing-time":data.Remove("PreparedAt");break;
    case "receipt-default-time":data["PreparedAt"]=DateTimeOffset.MinValue.ToString("O");break;
    case "receipt-stale-time":data["PreparedAt"]=at.AddSeconds(-1).ToString("O");break;
    case "receipt-future-time":data["PreparedAt"]=at.AddHours(1).ToString("O");break;
    case "receipt-missing-evidence":data.Remove("Evidence");break;
    case "receipt-evidence":data["Evidence"]="Owner acknowledgment only";break;
    case "receipt-other-target":var goal=request.Goal with{Version="9.0"};request=new(capture.Row.Installed,goal,new(UpdateOwnershipState.Unknown,UpdatePlanningRequest.Fingerprint(capture.Row.Installed),target.CheckedAt));target=target with{Goal=goal,PackageVersion="9.0"};break;
   }
   var json=data.ToJsonString();if(proof=="receipt-duplicate")json=json[..^1]+",\"Schema\":1}";File.WriteAllText(receipt,json);
  }
  var calls=0;
  Task<AppUpdateResult> Retry()=>coordinator.ExecuteAsync(request,target,()=>{calls++;return Task.FromResult(new AppUpdateResult(false,"Controlled fresh retry stopped before launch","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation});},default);
  if(proof!="fresh"){await Assert.ThrowsAsync<AppUpdatePreparationException>(Retry);Assert.Equal(0,calls);Assert.Equal(bytes,File.ReadAllBytes(held));}
  else{var result=await Retry();Assert.Equal(1,calls);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.Equal(UpdateJournalState.Clear,(await journal.ReadAsync(default)).State);Assert.Contains(Directory.GetFiles(root,"completed-*.jsonl"),p=>File.ReadAllBytes(p).SequenceEqual(bytes));Assert.Single(Directory.GetFiles(root,"retry-*.json"));}
 }
 [Fact]public async Task FreshTerminalProofCannotReleaseUnknownNativeCompletion()
 {
  var capture=Load();var at=capture.CapturedAt.AddMilliseconds(1);var journal=new FileUpdateAttemptJournal(root,new Clock(at));var record=WinGetAppUpdateBackend.CreateAttemptRecord(Review(capture.Row,capture.CapturedAt));var begin=await journal.BeginAsync(record.Request,record.Target,default);Assert.True(begin.Recorded);await journal.RecordTerminalObservationAsync(begin.AttemptId!.Value,default);var file=Path.Combine(root,FileUpdateAttemptJournal.FileName);var bytes=File.ReadAllBytes(file);
  journal=new FileUpdateAttemptJournal(root,new Clock(at.AddSeconds(2)));var coordinator=new UpdateAttemptCoordinator(journal);var calls=0;await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>coordinator.PrepareAsync(capture.Row.Installed,()=>{calls++;return Task.FromResult(7);},default));await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>coordinator.ExecuteAsync(record.Request,record.Target with{CheckedAt=at.AddSeconds(1)},()=>{calls++;return Task.FromResult(new AppUpdateResult(true,"Forbidden","Ok"));},default));Assert.Equal(0,calls);Assert.Equal(bytes,File.ReadAllBytes(file));Assert.Empty(Directory.GetFiles(root,"retry-*.json"));
 }
 sealed class PausedRetryJournal(FileUpdateAttemptJournal inner):ICompletedUpdateAttemptJournal,IFreshNativeRetryJournal
 {
  internal readonly TaskCompletionSource Archived=new(TaskCreationOptions.RunContinuationsAsynchronously),Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
  public Task<UpdateJournalReadResult> ReadAsync(CancellationToken ct)=>inner.ReadAsync(ct);
  public Task<UpdateJournalWriteResult> BeginAsync(UpdatePlanningRequest r,UpdatePlanCandidate t,CancellationToken ct)=>inner.BeginAsync(r,t,ct);
  public Task<UpdateJournalWriteResult> RecordTerminalObservationAsync(Guid id,CancellationToken ct)=>inner.RecordTerminalObservationAsync(id,ct);
  public Task<UpdateJournalWriteResult> ArchiveVerifiedAsync(Guid id,CancellationToken ct)=>inner.ArchiveVerifiedAsync(id,ct);
  public Task<UpdateJournalWriteResult> RecordCompletionAsync(Guid id,UpdateCompletionEvidence evidence,CancellationToken ct)=>inner.RecordCompletionAsync(id,evidence,ct);
  public Task<UpdateJournalWriteResult> PreserveCompletedAsync(Guid id,CancellationToken ct)=>inner.PreserveCompletedAsync(id,ct);
  public async Task<UpdateJournalWriteResult> ArchiveForFreshNativeRetryAsync(UpdatePlanningRequest r,UpdatePlanCandidate t,CancellationToken ct){var result=await inner.ArchiveForFreshNativeRetryAsync(r,t,ct);Archived.SetResult();await Release.Task;return result;}
 }
 [Fact]public async Task AnotherAdmissionBetweenFreshRetryArchiveAndBeginStillExcludesConcurrentHandoff()
 {
  var capture=Load();var at=capture.CapturedAt.AddMilliseconds(1);var record=WinGetAppUpdateBackend.CreateAttemptRecord(Review(capture.Row,capture.CapturedAt));var journal=new FileUpdateAttemptJournal(root,new Clock(at));
  await new UpdateAttemptCoordinator(journal).ExecuteAsync(record.Request,record.Target,()=>Task.FromResult(new AppUpdateResult(false,"Known ended fixture","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted}),default);
  journal=new FileUpdateAttemptJournal(root,new Clock(at.AddSeconds(2)));var paused=new PausedRetryJournal(journal);var target=record.Target with{CheckedAt=at.AddSeconds(1)};var calls=0;
  var delayed=new UpdateAttemptCoordinator(paused).ExecuteAsync(record.Request,target,()=>{calls++;return Task.FromResult(new AppUpdateResult(true,"Forbidden concurrent handoff","Ok"));},default);await paused.Archived.Task.WaitAsync(TimeSpan.FromSeconds(3));
  var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var terminal=new TaskCompletionSource<AppUpdateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
  var running=new UpdateAttemptCoordinator(journal).ExecuteAsync(record.Request,target,()=>{calls++;entered.SetResult();return terminal.Task;},default);await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));paused.Release.SetResult();await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>delayed);Assert.Equal(1,calls);Assert.True(UpdateAttemptScopePolicy.Assess(await journal.ReadAsync(default)).GlobalUncertainty);
  terminal.SetResult(new(false,"Controlled operation stopped before installer","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation});await running;Assert.Equal(UpdateJournalState.Clear,(await new FileUpdateAttemptJournal(root,new Clock(at.AddSeconds(2))).ReadAsync(default)).State);Assert.Single(Directory.GetFiles(root,"retry-*.json"));Assert.Equal(2,Directory.GetFiles(root,"completed-*.jsonl").Length);
 }
 public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}
