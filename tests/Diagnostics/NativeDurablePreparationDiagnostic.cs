using System.IO;
using System.Text.Json;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Platform.Windows;
using Upracadabra.Platform.Windows.AppUpdates;
namespace Upracadabra.App;
internal static class NativeDurablePreparationDiagnostic
{
 internal static async Task RunAsync(string directory)
 {
  Directory.CreateDirectory(directory);object report;
  try
  {
   var inventory=await App.CreateInventoryReader().ReadAsync(default);var app=inventory.Apps.Single(x=>x.Name.StartsWith("IrfanView",StringComparison.OrdinalIgnoreCase));
   var catalog=await new CatalogResolver(new WinGetClient()).ResolveAsync(app,default);var row=AppStatusEvaluator.Evaluate(app,catalog,DateTimeOffset.UtcNow);
   var review=await new AppUpdateCoordinator(App.CreateProductionUpdateBackend()).PrepareAsync(row,null,default);
   var proof=review.Row.Catalog.NativeTargetProof??throw new InvalidOperationException("Native installed-aware proof is unavailable.");var prepared=review.Row.Installed;var release=review.Row.Catalog.Latest!;
   var recorded=WinGetAppUpdateBackend.CreateAttemptRecord(review);var request=recorded.Request;var target=recorded.Target;
   // The only write is to this explicitly supplied private diagnostic directory. Never Apply or touch owner journal records.
   var journal=new FileUpdateAttemptJournal(Path.Combine(directory,"synthetic-handoff-journal"));var began=await journal.BeginAsync(request,target,default);
   var read=await journal.ReadAsync(default);if(began.Recorded&&began.AttemptId is { } id){await journal.RecordCompletionAsync(id,UpdateCompletionEvidence.NoMutation,default);await journal.PreserveCompletedAsync(id,default);}
   report=new{Prepared=true,review.SelectionMode,prepared.Architecture,prepared.Scope,prepared.InstallerType,RegistryWitnesses=prepared.IdentityEvidence.Count(x=>x.Kind=="registry"),NativeWitnesses=prepared.IdentityEvidence.Count(x=>x.Kind=="winget-arp"),Package=release.PackageId,Installed=prepared.InstalledVersion,Target=release.Version,TemporaryBeginRecorded=began.Recorded,TemporaryStateBeforeNoMutation=read.State.ToString(),TemporaryStateAfter=(await journal.ReadAsync(default)).State.ToString(),UpgradeCalls=0,InstallerDownloads=0,SourceAgreementAcceptance=false,OwnerJournalChanged=false};
  }
  catch(Exception error){report=new{Prepared=false,Stage=(error as AppUpdatePreparationException)?.Failure.Stage.ToString(),ErrorType=error.GetType().Name,ErrorCode=error.HResult,UpgradeCalls=0,InstallerDownloads=0,OwnerJournalChanged=false};}
  File.WriteAllText(Path.Combine(directory,"native-durable-preparation.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
 }
}
