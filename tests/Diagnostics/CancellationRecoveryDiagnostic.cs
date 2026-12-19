using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using Upracadabra.App.Updates;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Platform.Windows.AppUpdates;
namespace Upracadabra.App;
internal static class CancellationRecoveryDiagnostic
{
 internal static void Run(string output,Guid? expectedId=null,string? expectedHash=null,bool copyOnly=false)
 {
  Directory.CreateDirectory(output);using var lease=new OwnInstanceLease(App.LocalDataDirectory());using var mutex=new Mutex(false,@"Local\JRF.Upracadabra.Instance");bool acquired;
  try{acquired=mutex.WaitOne(0);}catch(AbandonedMutexException){acquired=true;}
  if(!acquired){File.WriteAllText(Path.Combine(output,"cancel-recovery.json"),"{\"Recovered\":false,\"BlockedByOpenMonitor\":true}");return;}
  try{RunAsync(output,expectedId,expectedHash,copyOnly).GetAwaiter().GetResult();}finally{mutex.ReleaseMutex();}
 }
 private static async Task RunAsync(string output,Guid? expectedId,string? expectedHash,bool copyOnly)
 {
  var ownerRoot=Path.Combine(App.LocalDataDirectory(),"update-attempts");var activeRoot=copyOnly?Path.Combine(output,"private-copy"):ownerRoot;
  if(copyOnly)
  {
   Directory.CreateDirectory(activeRoot);
   if(expectedId is { } snapshotId)
   {
    // Revalidate a completed original in isolation; never restore it to the owner active slot.
    using var sourceRoot=JournalFileAccess.AcquireRoot(ownerRoot,false);
    await using var source=JournalFileAccess.OpenCompletedSnapshot(sourceRoot,snapshotId);
    if(source.Length is <=0 or >2097152)throw new IOException("Unsupported snapshot size.");
    var bytes=new byte[(int)source.Length];await source.ReadExactlyAsync(bytes);
    if(Convert.ToHexString(SHA256.HashData(bytes))!=expectedHash)throw new IOException("Snapshot hash changed.");
    await using var destination=new FileStream(Path.Combine(activeRoot,FileUpdateAttemptJournal.FileName),FileMode.CreateNew,FileAccess.Write,FileShare.None);
    await destination.WriteAsync(bytes);
   }
   else File.Copy(Path.Combine(ownerRoot,FileUpdateAttemptJournal.FileName),Path.Combine(activeRoot,FileUpdateAttemptJournal.FileName),false);
  }
  var journal=new FileUpdateAttemptJournal(activeRoot);var before=await journal.ReadAsync(default);var environment=new NativeDownloadCancellationEnvironment();var recovery=new WinGetDownloadCancellationRecovery(journal,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Packages","Microsoft.DesktopAppInstaller_8wekyb3d8bbwe","LocalState","DiagOutputDir"),environment);var proof=await recovery.InspectAsync(before,default);var recovered=false;
  if(proof is not null&&(copyOnly||expectedId is not null&&proof.AttemptId==expectedId&&proof.OriginalHash==expectedHash))
   recovered=(await journal.ArchiveProvenDownloadCancellationAsync(proof,default)).Recorded;
  var after=await journal.ReadAsync(default);
  File.WriteAllText(Path.Combine(output,"cancel-recovery.json"),JsonSerializer.Serialize(new{InitialState=before.State.ToString(),Attempts=before.Attempts.Count,AttemptId=proof?.AttemptId,ProofValidated=proof is not null,RecoveryReason=recovery.LastReason,EnvironmentReason=environment.LastReason,OriginalHash=proof?.OriginalHash,LogHash=proof?.LogHash,Recovered=recovered,CopyOnly=copyOnly,FinalState=after.State.ToString(),UpgradeCalls=0,InstallerDownloads=0,ProcessesTerminated=0,OwnerJournalChanged=recovered&&!copyOnly},new JsonSerializerOptions{WriteIndented=true}));
 }
}
