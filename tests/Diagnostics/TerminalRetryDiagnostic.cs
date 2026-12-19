using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows;
using Upracadabra.Platform.Windows.AppUpdates;
namespace Upracadabra.App;
// Live preparation only. Execution is a sealed inert boundary; this type has no native Apply/Upgrade call.
internal static class TerminalRetryDiagnostic
{
 internal static void Run(string output)
 {
  using var mutex=new Mutex(false,@"Local\JRF.Upracadabra.Instance");bool acquired;try{acquired=mutex.WaitOne(0);}catch(AbandonedMutexException){acquired=true;}
  if(!acquired){Directory.CreateDirectory(output);File.WriteAllText(Path.Combine(output,"terminal-retry.json"),"{\"Passed\":false,\"OwnerMonitorOpen\":true}");return;}
  try{RunAsync(output).GetAwaiter().GetResult();}finally{mutex.ReleaseMutex();}
 }
 private static async Task RunAsync(string output)
 {
  Directory.CreateDirectory(output);var checks=new List<string>();var before=OwnerHashes();var preparations=0;var starts=0;var stage="Read-only Terminal inventory";object? failure=null;var cancelled=false;var retry=false;var restart=false;var emptyPublisher=false;var endedInstallerRetry=false;
  try
  {
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(50));var inventory=await App.CreateInventoryReader().ReadAsync(timeout.Token);var app=inventory.Apps.Single(x=>string.Equals(x.PackageFamilyName,"Microsoft.WindowsTerminal_8wekyb3d8bbwe",StringComparison.OrdinalIgnoreCase)&&x.Scope=="user");
    var catalog=await new CatalogResolver(new WinGetClient()).ResolveAsync(app,timeout.Token);var row=AppStatusEvaluator.Evaluate(app,catalog,DateTimeOffset.UtcNow);emptyPublisher=string.IsNullOrEmpty(app.Publisher);
    var production=App.CreateProductionUpdateBackend();var journalRoot=Path.Combine(output,"private-attempts");
    foreach(var afterLaunch in new[]{false,true})for(var attempt=0;attempt<2;attempt++)
    {
     stage=attempt==0?"Cancel with real preparation and private durable Begin":"Fresh preparation/retry after private journal restart";
     var journal=new FileUpdateAttemptJournal(journalRoot);var backend=new FixtureBackend(production,journal,()=>preparations++,()=>starts++){Installing=afterLaunch&&attempt==0};var coordinator=new AppUpdateCoordinator(backend);var review=await coordinator.PrepareAsync(row,null,timeout.Token);if(review.SourceConsentRequired)throw new InvalidOperationException("Source consent is required; this diagnostic never accepts it.");
     using var cancel=new CancellationTokenSource();var running=coordinator.ConfirmAsync(review,review.Fingerprint,new IgnoreProgress(),cancel.Token);
     await Task.WhenAny(running,backend.Entered.Task).WaitAsync(timeout.Token);if(running.IsCompleted)await running;
     if(!backend.Entered.Task.IsCompleted)throw new InvalidOperationException("Controlled handoff not reached.");
     checks.Add("Private durable Begin existed before controlled native start");if(UpdateAttemptScopePolicy.Assess(await journal.ReadAsync(timeout.Token)).CanStart)throw new InvalidOperationException("Concurrent operation exclusion failed.");
     if(attempt==0)
     {
      cancel.Cancel();if(running.IsCompleted)throw new InvalidOperationException("Cancellation abandoned native completion.");
      if(afterLaunch)backend.Primary.SetResult(new("InstallError",unchecked((int)0x80070642),1602));else backend.Observer.SetResult(new("DownloadError",unchecked((int)0x800704C7)));
     }
     else backend.Primary.SetResult(new("DownloadError",unchecked((int)0x800704C7)));
     var result=await running.WaitAsync(timeout.Token);
     if(afterLaunch&&attempt==0)
     {
      if(result.CompletionEvidence!=UpdateCompletionEvidence.NativeOperationCompleted||!result.ReconciliationRequired)throw new InvalidOperationException("Known-ended installer evidence was lost.");
      var held=await new FileUpdateAttemptJournal(journalRoot).ReadAsync(timeout.Token);if(UpdateAttemptScopePolicy.Assess(held,app).GlobalUncertainty)throw new InvalidOperationException("Known completion poisoned unrelated operations.");checks.Add("Known-ended installer retains original hold until fresh native preparation and confirmation");continue;
     }
     if(result.CompletionEvidence!=UpdateCompletionEvidence.NoMutation||result.ReconciliationRequired)throw new InvalidOperationException("Controlled stopped download was not finalized.");
     if(afterLaunch&&attempt==1)endedInstallerRetry=true;
     if(attempt==0)cancelled=result.Status=="Cancelled";else retry=true;
     restart=(await new FileUpdateAttemptJournal(journalRoot).ReadAsync(timeout.Token)).State==UpdateJournalState.Clear;if(!restart)throw new InvalidOperationException("Restart still blocked.");checks.Add("Independent terminal observed; explicitNoMutation durably archived; restarted journalClear");
    }
  }
  catch(Exception error){failure=new{Type=error.GetType().Name,Stage=(error as AppUpdatePreparationException)?.Failure.Stage.ToString(),Message=error.Message};}
  var unchanged=before.OrderBy(x=>x.Key).SequenceEqual(OwnerHashes().OrderBy(x=>x.Key));
  File.WriteAllText(Path.Combine(output,"terminal-retry.json"),JsonSerializer.Serialize(new{Passed=failure is null&&cancelled&&retry&&restart&&endedInstallerRetry&&unchanged,Stage=stage,Failure=failure,LiveTerminalPublisherEmpty=emptyPublisher,ActualProductionPrepareCalls=preparations,ControlledNativeStarts=starts,DownloadCancellationFinalized=cancelled,FreshRetryReachedControlledHandoff=retry,RestartJournalClear=restart,KnownEndedInstallerFreshRetry=endedInstallerRetry,Checks=checks,RealUpgradeCalls=0,RealInstallerCalls=0,InstallerDownloads=0,OwnerJournalChanged=!unchanged},new JsonSerializerOptions{WriteIndented=true}));
 }
 static Dictionary<string,string> OwnerHashes(){var root=Path.Combine(App.LocalDataDirectory(),"update-attempts");return Directory.Exists(root)?Directory.GetFiles(root).ToDictionary(p=>Path.GetFileName(p)!,p=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))))!:[];}
 sealed class IgnoreProgress:IProgress<AppUpdateProgress>{public void Report(AppUpdateProgress p){}}
 sealed class FixtureBackend(IAppUpdateBackend production,FileUpdateAttemptJournal journal,Action prepared,Action started):IAppUpdateBackend
 {
  internal bool Installing;
  internal readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);internal readonly TaskCompletionSource<NativeInstallOutcome> Primary=new(TaskCreationOptions.RunContinuationsAsynchronously),Observer=new(TaskCreationOptions.RunContinuationsAsynchronously);
  public async Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct){if(terms is {Count:>0})throw new InvalidOperationException("This diagnostic cannot accept source terms.");prepared();return await new UpdateAttemptCoordinator(journal).PrepareAsync(row.Installed,()=>production.PrepareAsync(row,null,ct),ct);}
  public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
  {var record=WinGetAppUpdateBackend.CreateAttemptRecord(review);return new UpdateAttemptCoordinator(journal).ExecuteAsync(record.Request,record.Target,()=>NativeUpdateOperationRunner.RunAsync(report=>{started();report(new(Installing?AppUpdatePhase.Installing:AppUpdatePhase.Downloading,30));Entered.SetResult();return new(Primary.Task,()=>Observer.Task,()=>Primary.TrySetCanceled());},outcome=>Task.FromResult(new AppUpdateResult(false,"Controlled installer ended; no real installed target is claimed",outcome.Status)),progress,ct),ct);}
 }
}
