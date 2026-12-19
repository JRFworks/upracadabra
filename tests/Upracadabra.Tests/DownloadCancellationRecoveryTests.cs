using System.Text.Json;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class DownloadCancellationRecoveryTests:IDisposable
{
 readonly string root=Path.Combine(Path.GetTempPath(),"Upracadabra-cancel-recovery-"+Guid.NewGuid().ToString("N"));
 sealed class Environment(bool safe=true):IDownloadCancellationEnvironment
 {public Action? OnRead;public int Reads;public Task<bool> IsQuiescentAndUnchangedAsync(UpdateJournalAttempt a,CancellationToken ct){Reads++;OnRead?.Invoke();return Task.FromResult(safe);}}
 async Task<(FileUpdateAttemptJournal Journal,UpdateJournalAttempt Attempt,byte[] Bytes,string Logs)> Legacy(string change="")
 {
  var at=DateTimeOffset.UtcNow.AddSeconds(-10);var app=new InstalledApp("product:copy:machine","Fixture","Publisher","1.0",null,"machine","",["fixture"]){ProductCode="copy",InstallerType="exe",IdentityEvidence=[new("registry","copy","Fixture","Publisher","1.0","machine","64")]};
  var request=new UpdatePlanningRequest(app,new("Fixture.Package","2.0","",ReleaseAuthority.CommunityCatalog){VersionKind=UpdateVersionKind.NativePackage},new(UpdateOwnershipState.Unknown,UpdatePlanningRequest.Fingerprint(app),at));var target=new UpdatePlanCandidate("winget",request.SnapshotFingerprint,request.Goal,ManifestResolver.PublicSourceId,"Fixture.Package","2.0","1.0","machine",null,VersionRelation.Greater,UpdateExecutionAuthority.NativeInstalledBinding,at);
  var journal=new FileUpdateAttemptJournal(Path.Combine(root,"journal"));var begin=await journal.BeginAsync(request,target,default);Assert.True(begin.Recorded);await journal.RecordTerminalObservationAsync(begin.AttemptId!.Value,default);var attempt=(await journal.ReadAsync(default)).Attempts.Single();var bytes=File.ReadAllBytes(Path.Combine(root,"journal",FileUpdateAttemptJournal.FileName));
  var logs=Path.Combine(root,"logs");Directory.CreateDirectory(logs);var time=attempt.StartedAt.ToLocalTime();string Line(string text)=>time.ToString("yyyy-MM-dd HH:mm:ss.fff")+" <I> [CLI ] "+text+"\n";
  var text=Line("IsCOMCall:1; Caller: Upracadabra.exe")+Line("Executing command: download")+Line(@"Generated temp download path: C:\Temp\WinGet\Fixture.Package.2.0\payload")+Line("Terminating context: 0x80004004 at source:0");
  text=change switch{"package"=>text.Replace("Fixture.Package.2.0","Other.Package.2.0"),"version"=>text.Replace("Fixture.Package.2.0","Fixture.Package.3.0"),"caller"=>text.Replace("Upracadabra.exe","other.exe"),"completed"=>text.Replace("Terminating context: 0x80004004","Download completed"),"installer"=>text+Line("Executing command: install"),"partial"=>text.TrimEnd(),"caller-suffix"=>text.Replace("Upracadabra.exe","Upracadabra.exe.other"),"no-timestamps"=>System.Text.RegularExpressions.Regex.Replace(text,@"\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}","invalid timestamp-------"),"terminal-timestamp"=>text.Replace(Line("Terminating context: 0x80004004 at source:0"),"malformed <I> [CLI ] Terminating context: 0x80004004 at source:0\n"),"caller-timestamp"=>text.Replace(Line("IsCOMCall:1; Caller: Upracadabra.exe"),"IsCOMCall:1; Caller: Upracadabra.exe\n"),"continuation"=>text.Replace("Executing command: download\n","Executing command: download\nunsupported proof continuation\n"),_=>text};
  File.WriteAllText(Path.Combine(logs,"WinGetCOM-"+time.ToString("yyyy-MM-dd-HH-mm-ss.fff")+".log"),text);return(journal,attempt,bytes,logs);
 }
 [Fact]public async Task ExactAbortedDownloadRecoveryPreservesOriginalBytesAndAllowsSameDifferentAndRestartRetry()
 {var x=await Legacy();var env=new Environment();Assert.True(await new WinGetDownloadCancellationRecovery(x.Journal,x.Logs,env).TryRecoverAsync(await x.Journal.ReadAsync(default),default));Assert.True(env.Reads>=2);Assert.Equal(UpdateJournalState.Clear,(await new FileUpdateAttemptJournal(Path.Combine(root,"journal")).ReadAsync(default)).State);var archive=Directory.GetFiles(Path.Combine(root,"journal"),"completed-*.jsonl").Single();Assert.Equal(x.Bytes,File.ReadAllBytes(archive));Assert.Single(Directory.GetFiles(Path.Combine(root,"journal"),"recovery-*.json"));await new UpdateAttemptCoordinator(x.Journal).EnsureClearAsync(x.Attempt.Original,default);await new UpdateAttemptCoordinator(x.Journal).EnsureClearAsync(x.Attempt.Original with{Identity="other",ProductCode="other"},default);}
 [Theory][InlineData("package")][InlineData("version")][InlineData("caller")][InlineData("completed")][InlineData("installer")][InlineData("partial")][InlineData("caller-suffix")][InlineData("no-timestamps")][InlineData("terminal-timestamp")][InlineData("caller-timestamp")][InlineData("continuation")]
 public async Task UnsupportedOrIncompleteNativeEvidenceNeverReleasesTheBlock(string variant)
 {var x=await Legacy(variant);Assert.False(await new WinGetDownloadCancellationRecovery(x.Journal,x.Logs,new Environment()).TryRecoverAsync(await x.Journal.ReadAsync(default),default));Assert.Equal(x.Bytes,File.ReadAllBytes(Path.Combine(root,"journal",FileUpdateAttemptJournal.FileName)));Assert.False(UpdateAttemptScopePolicy.Assess(await x.Journal.ReadAsync(default)).CanStart);Assert.Empty(Directory.GetFiles(Path.Combine(root,"journal"),"completed-*.jsonl"));Assert.Empty(Directory.GetFiles(Path.Combine(root,"journal"),"recovery-*.json"));}
 [Fact]public async Task ActiveOperationOrChangedRegistrationNeverReleasesTheBlock()
 {var x=await Legacy();Assert.False(await new WinGetDownloadCancellationRecovery(x.Journal,x.Logs,new Environment(false)).TryRecoverAsync(await x.Journal.ReadAsync(default),default));Assert.Equal(x.Bytes,File.ReadAllBytes(Path.Combine(root,"journal",FileUpdateAttemptJournal.FileName)));}
 [Fact]public async Task ChangedRecordDuringObservationCannotBeArchived()
 {var x=await Legacy();var file=Path.Combine(root,"journal",FileUpdateAttemptJournal.FileName);var env=new Environment();env.OnRead=()=>{if(env.Reads==2)File.AppendAllText(file," ");};Assert.False(await new WinGetDownloadCancellationRecovery(x.Journal,x.Logs,env).TryRecoverAsync(await x.Journal.ReadAsync(default),default));Assert.True(File.Exists(file));Assert.Empty(Directory.GetFiles(Path.Combine(root,"journal"),"completed-*.jsonl"));}
 [Theory][InlineData(false)][InlineData(true)]
 public async Task AConflictingOrIncompleteCompanionLogNeverReleasesTheBlock(bool incomplete)
 {
  var x=await Legacy();var time=x.Attempt.StartedAt.ToLocalTime().AddMilliseconds(1);var text=incomplete?"partial":"native companion indicates installer execution\n";
  File.WriteAllText(Path.Combine(x.Logs,"WinGetCOM-"+time.ToString("yyyy-MM-dd-HH-mm-ss.fff")+".log"),text);
  Assert.False(await new WinGetDownloadCancellationRecovery(x.Journal,x.Logs,new Environment()).TryRecoverAsync(await x.Journal.ReadAsync(default),default));
  Assert.Equal(x.Bytes,File.ReadAllBytes(Path.Combine(root,"journal",FileUpdateAttemptJournal.FileName)));Assert.Empty(Directory.GetFiles(Path.Combine(root,"journal"),"completed-*.jsonl"));Assert.Empty(Directory.GetFiles(Path.Combine(root,"journal"),"recovery-*.json"));
 }
 [Fact]public async Task RecognizedNativeJsonErrorContinuationAndCrLfRemainValid()
 {
  var x=await Legacy();var log=Directory.GetFiles(x.Logs).Single();var time=x.Attempt.StartedAt.ToLocalTime();
  var prefix=time.ToString("yyyy-MM-dd HH:mm:ss.fff")+" <E> [CORE] Passed in Correlation Vector Json is invalid: ; Error: * Line 1, Column 1\n  Syntax error: value, object or array expected.\n\n";
  File.WriteAllText(log,(prefix+File.ReadAllText(log)).Replace("\n","\r\n"));
  Assert.True(await new WinGetDownloadCancellationRecovery(x.Journal,x.Logs,new Environment()).TryRecoverAsync(await x.Journal.ReadAsync(default),default));
 }
 public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}
